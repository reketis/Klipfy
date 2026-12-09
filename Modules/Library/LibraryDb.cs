// =====================================================================================
// LibraryDb.cs  —  O BANCO DA BIBLIOTECA (SQLite)
// =====================================================================================
// SQLite = um banco de dados inteiro dentro de UM arquivo (biblioteca.db), sem servidor.
// Fica em C:\Users\VOCÊ\AppData\Local\Klipfy\biblioteca.db.
//
// 3 tabelas:
//   volumes = os discos que o Klipfy já viu (pelo número de série)
//   folders = as pastas que você mandou vigiar
//   media   = as fichas dos vídeos/músicas (só os dados, nunca o arquivo)
//
// O Hub (a "Netflix" da rede de casa) vai ler ESTE mesmo banco para saber o que transmitir.
//
// Uma conexão só, protegida por "lock": a varredura (em segundo plano) e a tela (na janela)
// usam o banco ao mesmo tempo, e o lock faz um esperar o outro.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Klipfy;

sealed class LibraryDb : IDisposable
{
    readonly SqliteConnection _db;
    readonly object _lock = new();

    public LibraryDb(string file)
    {
        _db = new SqliteConnection($"Data Source={file}");
        _db.Open();
        // WAL = o arquivo aguenta leitura e escrita ao mesmo tempo (o Hub vai ler enquanto o app escreve).
        Exec("PRAGMA journal_mode=WAL;");
        Exec("PRAGMA foreign_keys=ON;");
        Exec(@"
CREATE TABLE IF NOT EXISTS volumes(
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    serial    TEXT NOT NULL UNIQUE,
    label     TEXT NOT NULL DEFAULT '',
    root      TEXT NOT NULL DEFAULT '',
    online    INTEGER NOT NULL DEFAULT 0,
    last_seen TEXT
);
CREATE TABLE IF NOT EXISTS folders(
    id        INTEGER PRIMARY KEY AUTOINCREMENT,
    volume_id INTEGER NOT NULL REFERENCES volumes(id),
    rel_path  TEXT NOT NULL,
    UNIQUE(volume_id, rel_path)
);
CREATE TABLE IF NOT EXISTS media(
    id          TEXT PRIMARY KEY,
    origin      TEXT NOT NULL,
    platform    TEXT NOT NULL DEFAULT '',
    remote_id   TEXT,
    url         TEXT,
    title       TEXT NOT NULL,
    kind        TEXT NOT NULL,
    ext         TEXT NOT NULL DEFAULT '',
    volume_id   INTEGER NOT NULL REFERENCES volumes(id),
    rel_path    TEXT NOT NULL,
    size        INTEGER NOT NULL DEFAULT 0,
    mtime       INTEGER NOT NULL DEFAULT 0,
    fingerprint TEXT NOT NULL DEFAULT '',
    duration    REAL NOT NULL DEFAULT 0,
    width       INTEGER NOT NULL DEFAULT 0,
    height      INTEGER NOT NULL DEFAULT 0,
    probed      INTEGER NOT NULL DEFAULT 0,
    added_at    TEXT NOT NULL,
    seen_scan   INTEGER NOT NULL DEFAULT 0,
    position    REAL NOT NULL DEFAULT 0,
    watched     INTEGER NOT NULL DEFAULT 0,
    last_played TEXT
);
CREATE INDEX IF NOT EXISTS ix_media_path ON media(volume_id, rel_path);
CREATE INDEX IF NOT EXISTS ix_media_fp   ON media(fingerprint);
");
    }

    public void Dispose() { lock (_lock) _db.Dispose(); }

    // ------------------------------------------------------------------ ajudantes
    // Monta um comando com parâmetros ($nome). Parâmetros evitam erro com aspas no título
    // (e evitam "SQL injection": o texto nunca vira código).
    SqliteCommand Cmd(string sql, params (string name, object? value)[] ps)
    {
        var c = _db.CreateCommand();
        c.CommandText = sql;
        foreach (var (n, v) in ps) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return c;
    }

    void Exec(string sql, params (string, object?)[] ps)
    {
        lock (_lock) { using var c = Cmd(sql, ps); c.ExecuteNonQuery(); }
    }

    static string Now() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
    static DateTime ParseDate(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.UtcNow;

    // ================================================================== DISCOS
    /// <summary>Acha o disco pelo número de série (ou cadastra) e atualiza a letra/nome. Devolve o id.</summary>
    public long UpsertVolume(string serial, string label, string root, bool online)
    {
        lock (_lock)
        {
            using (var c = Cmd(@"INSERT INTO volumes(serial,label,root,online,last_seen) VALUES($s,$l,$r,$o,$t)
                                 ON CONFLICT(serial) DO UPDATE SET label=$l, root=$r, online=$o, last_seen=$t",
                   ("$s", serial), ("$l", label), ("$r", root), ("$o", online ? 1 : 0), ("$t", Now())))
                c.ExecuteNonQuery();
            using var q = Cmd("SELECT id FROM volumes WHERE serial=$s", ("$s", serial));
            return Convert.ToInt64(q.ExecuteScalar());
        }
    }

    /// <summary>Marca todos os discos como desconectados, menos os da lista.</summary>
    public void SetOfflineExcept(IReadOnlyCollection<long> onlineIds)
    {
        lock (_lock)
        {
            using var c = Cmd("UPDATE volumes SET online=0 WHERE id NOT IN (" +
                              (onlineIds.Count == 0 ? "-1" : string.Join(",", onlineIds)) + ")");
            c.ExecuteNonQuery();
        }
    }

    public List<VolumeRow> Volumes()
    {
        var list = new List<VolumeRow>();
        lock (_lock)
        {
            using var c = Cmd("SELECT id,serial,label,root,online FROM volumes");
            using var r = c.ExecuteReader();
            while (r.Read())
                list.Add(new VolumeRow { Id = r.GetInt64(0), Serial = r.GetString(1), Label = r.GetString(2), Root = r.GetString(3), Online = r.GetInt64(4) == 1 });
        }
        return list;
    }

    // ================================================================== PASTAS
    public void AddFolder(long volumeId, string relPath) =>
        Exec("INSERT OR IGNORE INTO folders(volume_id, rel_path) VALUES($v,$p)", ("$v", volumeId), ("$p", relPath));

    public void RemoveFolder(long folderId) => Exec("DELETE FROM folders WHERE id=$id", ("$id", folderId));

    public List<FolderRow> Folders()
    {
        var list = new List<FolderRow>();
        lock (_lock)
        {
            using var c = Cmd(@"SELECT f.id, f.volume_id, f.rel_path, v.label, v.root, v.online
                                FROM folders f JOIN volumes v ON v.id=f.volume_id ORDER BY v.root, f.rel_path");
            using var r = c.ExecuteReader();
            while (r.Read())
                list.Add(new FolderRow
                {
                    Id = r.GetInt64(0), VolumeId = r.GetInt64(1), RelPath = r.GetString(2),
                    VolumeLabel = r.GetString(3), Root = r.GetString(4), Online = r.GetInt64(5) == 1
                });
        }
        return list;
    }

    // ================================================================== MÍDIAS
    const string MediaCols = @"m.id, m.origin, m.platform, m.remote_id, m.url, m.title, m.kind, m.ext, m.volume_id, m.rel_path,
        m.size, m.mtime, m.fingerprint, m.duration, m.width, m.height, m.probed, m.added_at, m.position, m.watched, m.last_played,
        v.root, v.online, v.label";
    const string MediaFrom = " FROM media m JOIN volumes v ON v.id=m.volume_id ";

    static MediaItem ReadMedia(SqliteDataReader r) => new()
    {
        Id = r.GetString(0), Origin = r.GetString(1), Platform = r.GetString(2),
        RemoteId = r.IsDBNull(3) ? null : r.GetString(3), Url = r.IsDBNull(4) ? null : r.GetString(4),
        Title = r.GetString(5), Kind = r.GetString(6), Ext = r.GetString(7),
        VolumeId = r.GetInt64(8), RelPath = r.GetString(9), Size = r.GetInt64(10), MTime = r.GetInt64(11),
        Fingerprint = r.GetString(12), Duration = r.GetDouble(13), Width = (int)r.GetInt64(14), Height = (int)r.GetInt64(15),
        Probed = r.GetInt64(16) == 1, AddedAt = ParseDate(r.GetString(17)), Position = r.GetDouble(18), Watched = r.GetInt64(19) == 1,
        LastPlayed = r.IsDBNull(20) ? null : ParseDate(r.GetString(20)),
        Root = r.GetString(21), Online = r.GetInt64(22) == 1, VolumeLabel = r.GetString(23)
    };

    List<MediaItem> QueryMedia(string where, params (string, object?)[] ps)
    {
        var list = new List<MediaItem>();
        lock (_lock)
        {
            using var c = Cmd("SELECT " + MediaCols + MediaFrom + where, ps);
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(ReadMedia(r));
        }
        return list;
    }

    public List<MediaItem> AllMedia() => QueryMedia("ORDER BY m.added_at DESC");
    public MediaItem? ById(string id) => QueryMedia("WHERE m.id=$id", ("$id", id)).Find(_ => true);
    public MediaItem? ByPath(long volumeId, string relPath) =>
        QueryMedia("WHERE m.volume_id=$v AND m.rel_path=$p COLLATE NOCASE", ("$v", volumeId), ("$p", relPath)).Find(_ => true);
    public List<MediaItem> ByFingerprint(string fp) => QueryMedia("WHERE m.fingerprint=$f", ("$f", fp));
    public List<MediaItem> OnVolume(long volumeId) => QueryMedia("WHERE m.volume_id=$v", ("$v", volumeId));
    public List<MediaItem> Unprobed(int limit) =>
        QueryMedia("WHERE m.probed=0 AND v.online=1 ORDER BY m.added_at DESC LIMIT $n", ("$n", limit));

    public void Insert(MediaItem m, long scanToken)
    {
        Exec(@"INSERT INTO media(id,origin,platform,remote_id,url,title,kind,ext,volume_id,rel_path,size,mtime,fingerprint,added_at,seen_scan)
               VALUES($id,$o,$pl,$rid,$url,$t,$k,$e,$v,$p,$s,$mt,$fp,$a,$sc)",
            ("$id", m.Id), ("$o", m.Origin), ("$pl", m.Platform), ("$rid", m.RemoteId), ("$url", m.Url), ("$t", m.Title),
            ("$k", m.Kind), ("$e", m.Ext), ("$v", m.VolumeId), ("$p", m.RelPath), ("$s", m.Size), ("$mt", m.MTime),
            ("$fp", m.Fingerprint), ("$a", Now()), ("$sc", scanToken));
    }

    /// <summary>O arquivo mudou de lugar (ou foi editado): atualiza onde ele está.</summary>
    /// <param name="title">Novo título (arquivo do PC renomeado), ou null para manter.</param>
    public void UpdateLocation(string id, long volumeId, string relPath, long size, long mtime, string fp, long scanToken, string? title = null) =>
        Exec("UPDATE media SET volume_id=$v, rel_path=$p, size=$s, mtime=$mt, fingerprint=$fp, seen_scan=$sc, title=COALESCE($t,title) WHERE id=$id",
            ("$v", volumeId), ("$p", relPath), ("$s", size), ("$mt", mtime), ("$fp", fp), ("$sc", scanToken), ("$t", title), ("$id", id));

    public void MarkSeen(string id, long scanToken) =>
        Exec("UPDATE media SET seen_scan=$sc WHERE id=$id", ("$sc", scanToken), ("$id", id));

    /// <summary>Descobriu que um "local" na verdade foi baixado pelo Klipfy (pelo link gravado no arquivo).</summary>
    public void Promote(string oldId, string newId, string platform, string? remoteId, string? url)
    {
        lock (_lock)
        {
            using var chk = Cmd("SELECT COUNT(*) FROM media WHERE id=$n", ("$n", newId));
            if (Convert.ToInt64(chk.ExecuteScalar()) > 0) return;   // já existe outra ficha com esse ID
            using var c = Cmd("UPDATE media SET id=$n, origin=$o, platform=$pl, remote_id=$r, url=$u WHERE id=$old",
                ("$n", newId), ("$o", Origin.Klipfy), ("$pl", platform), ("$r", remoteId), ("$u", url), ("$old", oldId));
            c.ExecuteNonQuery();
        }
    }

    public void SaveProbe(string id, double duration, int width, int height, string? url) =>
        Exec("UPDATE media SET duration=$d, width=$w, height=$h, probed=1, url=COALESCE(url,$u) WHERE id=$id",
            ("$d", duration), ("$w", width), ("$h", height), ("$u", url), ("$id", id));

    public void SavePosition(string id, double position, bool watched) =>
        Exec("UPDATE media SET position=$p, watched=$w, last_played=$t WHERE id=$id",
            ("$p", position), ("$w", watched ? 1 : 0), ("$t", Now()), ("$id", id));

    public void SetWatched(string id, bool watched) =>
        Exec("UPDATE media SET watched=$w, position=0 WHERE id=$id", ("$w", watched ? 1 : 0), ("$id", id));

    public void Delete(string id) => Exec("DELETE FROM media WHERE id=$id", ("$id", id));

    public (int total, int videos, int audios, long bytes) Stats()
    {
        lock (_lock)
        {
            using var c = Cmd("SELECT COUNT(*), SUM(kind='video'), SUM(kind='audio'), COALESCE(SUM(size),0) FROM media");
            using var r = c.ExecuteReader();
            if (!r.Read()) return (0, 0, 0, 0);
            return ((int)r.GetInt64(0), r.IsDBNull(1) ? 0 : (int)r.GetInt64(1), r.IsDBNull(2) ? 0 : (int)r.GetInt64(2), r.GetInt64(3));
        }
    }
}
