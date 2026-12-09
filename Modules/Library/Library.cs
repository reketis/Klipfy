// =====================================================================================
// Library.cs  —  O "CÉREBRO" DA BIBLIOTECA
// =====================================================================================
// Junta tudo: banco, discos, varredura das pastas, miniaturas e vigias de pasta.
//
// COMO A VARREDURA DECIDE O QUE FAZER COM CADA ARQUIVO:
//   1. Já tem ficha com este caminho e nada mudou?        -> só marca como "visto"
//   2. A impressão digital bate com uma ficha cujo arquivo
//      sumiu (ou está num disco desconectado)?             -> o arquivo foi MOVIDO: atualiza o caminho
//   3. Bate com uma ficha cujo arquivo ainda existe?       -> é uma CÓPIA: ignora (sem repetidos)
//   4. Nada disso?                                         -> arquivo NOVO: cria a ficha
// No fim, fichas que não foram vistas E cujo arquivo não existe mais = arquivo EXCLUÍDO: some da lista.
// Fichas de discos desconectados ficam guardadas (aparecem como "offline").
//
// Tudo isso roda em segundo plano (Task.Run). A tela é avisada pelo evento Changed.
// =====================================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Klipfy;

static class Library
{
    // ------------------------------------------------------------------ onde ficam as coisas
    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy");
    public static string DbFile => Path.Combine(Dir, "biblioteca.db");
    public static string ThumbDir => Path.Combine(Dir, "miniaturas");
    public static string ThumbFile(string id) => Path.Combine(ThumbDir, id + ".jpg");

    static LibraryDb? _db;
    public static LibraryDb Db => _db ?? throw new InvalidOperationException("Biblioteca não iniciada.");
    public static bool IsStarted => _db != null;

    /// <summary>A lista mudou (chega fora da thread da tela: use Dispatcher).</summary>
    public static event Action? Changed;
    /// <summary>O texto de status mudou ("Procurando vídeos… 120 encontrados").</summary>
    public static event Action? StatusChanged;

    public static string Status { get; private set; } = "";
    public static bool IsScanning { get; private set; }

    static readonly SemaphoreSlim _scanLock = new(1, 1);
    static readonly CancellationTokenSource _cts = new();
    static Timer? _driveTimer, _changedTimer, _watchTimer;
    static string _driveKey = "";
    static readonly List<FileSystemWatcher> _watchers = new();
    static readonly ConcurrentDictionary<long, byte> _dirtyFolders = new();
    static int _probing;   // 1 = o trabalhador de miniaturas está rodando

    // Arquivos pequenos demais costumam ser sons de sistema/jogo, não vídeos e músicas de verdade.
    const long MinVideoBytes = 300 * 1024;
    const long MinAudioBytes = 700 * 1024;

    // ================================================================== ligar / desligar
    public static void Start()
    {
        if (_db != null) return;
        try
        {
            Directory.CreateDirectory(Dir);
            _db = new LibraryDb(DbFile);
        }
        catch (Exception ex)
        {
            SetStatus("Não consegui abrir a biblioteca: " + ex.Message, false);
            return;
        }
        SyncVolumes();
        if (Db.Folders().Count == 0) AddDefaultFolders();
        RebuildWatchers();
        _driveTimer = new Timer(_ => CheckDrives(), null, 4000, 4000);
        _ = Task.Run(() => ScanAsync(null));
    }

    public static void Stop()
    {
        try { _cts.Cancel(); } catch { }
        _driveTimer?.Dispose();
        _watchTimer?.Dispose();
        _changedTimer?.Dispose();
        lock (_watchers) { foreach (var w in _watchers) w.Dispose(); _watchers.Clear(); }
        try { _db?.Dispose(); } catch { }
        _db = null;
    }

    // ================================================================== avisos para a tela
    static void SetStatus(string text, bool scanning)
    {
        Status = text;
        IsScanning = scanning;
        try { StatusChanged?.Invoke(); } catch { }
    }

    /// <summary>Junta vários avisos seguidos em um só (a tela não precisa redesenhar 500 vezes).</summary>
    static void RaiseChanged()
    {
        lock (_dirtyFolders)
        {
            if (_changedTimer != null) return;
            _changedTimer = new Timer(_ =>
            {
                lock (_dirtyFolders) { _changedTimer?.Dispose(); _changedTimer = null; }
                try { Changed?.Invoke(); } catch { }
            }, null, 400, Timeout.Infinite);
        }
    }

    // ================================================================== discos
    /// <summary>Atualiza a tabela de discos com o que está conectado agora. Devolve serial -> id.</summary>
    static Dictionary<string, long> SyncVolumes()
    {
        var map = new Dictionary<string, long>();
        foreach (var v in Volumes.Live())
            if (!map.ContainsKey(v.Serial))
                map[v.Serial] = Db.UpsertVolume(v.Serial, v.Label, v.Root, true);
        Db.SetOfflineExcept(map.Values.ToList());
        _driveKey = string.Join("|", Volumes.Live().Select(v => v.Serial + v.Root).OrderBy(x => x));
        return map;
    }

    /// <summary>De 4 em 4 segundos: algum disco foi conectado ou desconectado?</summary>
    static void CheckDrives()
    {
        if (_db == null) return;
        try
        {
            var key = string.Join("|", Volumes.Live().Select(v => v.Serial + v.Root).OrderBy(x => x));
            if (key == _driveKey) return;
            var before = Db.Volumes().Where(v => v.Online).Select(v => v.Id).ToHashSet();
            SyncVolumes();
            var nowOnline = Db.Volumes().Where(v => v.Online).Select(v => v.Id).ToHashSet();
            RebuildWatchers();
            RaiseChanged();
            // Disco que acabou de voltar: relê as pastas dele (o que foi apagado enquanto ele estava fora some da lista).
            var back = nowOnline.Except(before).ToHashSet();
            if (back.Count > 0)
            {
                var folders = Db.Folders().Where(f => back.Contains(f.VolumeId)).ToList();
                if (folders.Count > 0) _ = Task.Run(() => ScanAsync(folders));
            }
        }
        catch { }
    }

    /// <summary>Id do disco onde fica este caminho (cadastra o disco se for novo). null = disco não encontrado.</summary>
    static long? VolumeIdFor(string fullPath)
    {
        var (root, _) = Volumes.Split(fullPath);
        var live = Volumes.Live().FirstOrDefault(v => v.Root.Equals(root, StringComparison.OrdinalIgnoreCase));
        if (live == null) return null;
        return Db.UpsertVolume(live.Serial, live.Label, live.Root, true);
    }

    // ================================================================== pastas
    static void AddDefaultFolders()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<string>
        {
            Path.Combine(user, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        var mine = Settings.DownloadFolder;
        if (!string.IsNullOrWhiteSpace(mine)) list.Add(mine);
        foreach (var f in list) AddFolderCore(f);
    }

    /// <summary>Acrescenta uma pasta (ou um disco inteiro) e já procura vídeos nela.</summary>
    public static string? AddFolder(string path)
    {
        var err = AddFolderCore(path);
        if (err != null) return err;
        RebuildWatchers();
        RaiseChanged();
        var (root, rel) = Volumes.Split(path);
        var f = Db.Folders().FirstOrDefault(x => x.Root.Equals(root, StringComparison.OrdinalIgnoreCase) && IsInside(rel, x.RelPath));
        if (f != null) _ = Task.Run(() => ScanAsync(new List<FolderRow> { f }));
        return null;
    }

    static string? AddFolderCore(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return "Essa pasta não existe.";
        var vid = VolumeIdFor(path);
        if (vid == null) return "Não reconheci o disco dessa pasta (disco de rede não é suportado).";
        var (_, rel) = Volumes.Split(path);
        var existing = Db.Folders().Where(f => f.VolumeId == vid).ToList();
        // Já está dentro de uma pasta vigiada? Não precisa de outra.
        if (existing.Any(f => IsInside(rel, f.RelPath))) return null;
        // É "mãe" de pastas que já estavam? Troca as filhas por ela.
        foreach (var child in existing.Where(f => IsInside(f.RelPath, rel))) Db.RemoveFolder(child.Id);
        Db.AddFolder(vid.Value, rel);
        return null;
    }

    /// <summary>Para de vigiar a pasta. As fichas de dentro dela são apagadas da lista (os arquivos NÃO são apagados).</summary>
    public static void RemoveFolder(FolderRow folder)
    {
        Db.RemoveFolder(folder.Id);
        var remaining = Db.Folders().Where(f => f.VolumeId == folder.VolumeId).ToList();
        foreach (var m in Db.OnVolume(folder.VolumeId))
            if (IsInside(m.RelPath, folder.RelPath) && !remaining.Any(f => IsInside(m.RelPath, f.RelPath)) && m.Origin != Origin.Klipfy)
                Forget(m);
        RebuildWatchers();
        RaiseChanged();
    }

    /// <summary>"child" está dentro de "parent"? (caminhos sem a letra do disco; "" = disco inteiro)</summary>
    static bool IsInside(string child, string parent)
    {
        // Compara com "\" sempre (o caminho pode vir com / ou \).
        child = child.Replace('/', '\\');
        parent = parent.Replace('/', '\\').TrimEnd('\\');
        return parent == "" ||
               child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
               child.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
    }

    // ================================================================== varredura
    public static Task RescanAll() => Task.Run(() => ScanAsync(null));

    static async Task ScanAsync(List<FolderRow>? only)
    {
        if (_db == null) return;
        var ct = _cts.Token;
        try { await _scanLock.WaitAsync(ct); } catch { return; }
        try
        {
            SyncVolumes();
            // Relê do banco para ter a letra e o "online" atualizados.
            var all = Db.Folders();
            var folders = (only == null ? all : all.Where(f => only.Any(o => o.Id == f.Id)).ToList())
                .Where(f => f.Online && Directory.Exists(f.FullPath)).ToList();
            if (folders.Count == 0) { SetStatus("", false); return; }

            var seen = new HashSet<string>();
            int found = 0, added = 0;
            SetStatus("Procurando vídeos e músicas…", true);
            foreach (var folder in folders)
            {
                foreach (var file in Walk(folder.FullPath, wholeDisk: folder.RelPath == "", ct))
                {
                    if (ct.IsCancellationRequested) return;
                    if (IndexFile(file, folder.VolumeId, folder.Root, seen)) added++;
                    found++;
                    if (found % 150 == 0)
                    {
                        SetStatus($"Procurando… {found} arquivos vistos, {added} novos", true);
                        RaiseChanged();
                    }
                }
            }

            // Limpeza: fichas das pastas varridas que não apareceram e cujo arquivo não existe mais.
            int removed = 0;
            foreach (var vol in folders.Select(f => f.VolumeId).Distinct())
                foreach (var m in Db.OnVolume(vol))
                {
                    if (seen.Contains(m.Id)) continue;
                    bool inScanned = folders.Any(f => f.VolumeId == vol && IsInside(m.RelPath, f.RelPath));
                    if (!inScanned && only != null) continue;   // varredura parcial: só mexe nas pastas varridas
                    if (!File.Exists(m.FullPath)) { Forget(m); removed++; }
                }

            var s = Db.Stats();
            SetStatus($"{s.total} itens na biblioteca" + (added > 0 ? $" • {added} novos" : "") + (removed > 0 ? $" • {removed} removidos" : ""), false);
            RaiseChanged();
        }
        catch (Exception ex)
        {
            SetStatus("Erro ao procurar vídeos: " + ex.Message, false);
        }
        finally
        {
            _scanLock.Release();
        }
        _ = Task.Run(ProbeWorker);
    }

    // Pastas que nunca têm vídeos seus (e são enormes): pula para a varredura ficar rápida.
    static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information",
        "AppData", "Recovery", "PerfLogs", "$WinREAgent", "$SysReset", "Config.Msi", "MSOCache",
        "node_modules", ".git", ".vs", ".gradle", ".idea", ".kotlin", "__pycache__", ".venv"
    };
    // No disco inteiro, também pula pastas de jogos (cheias de sons e vídeos internos).
    static readonly HashSet<string> SkipDirsWholeDisk = new(StringComparer.OrdinalIgnoreCase)
    {
        "steamapps", "Steam", "Epic Games", "Riot Games", "XboxGames", "WindowsApps", "Unity", "Android"
    };

    /// <summary>Lista os arquivos de mídia de uma pasta e subpastas, pulando o que não interessa.</summary>
    static IEnumerable<string> Walk(string start, bool wholeDisk, CancellationToken ct)
    {
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            if (ct.IsCancellationRequested) yield break;
            var dir = stack.Pop();
            string[] files = Array.Empty<string>(), subdirs = Array.Empty<string>();
            try { files = Directory.GetFiles(dir); } catch { }
            try { subdirs = Directory.GetDirectories(dir); } catch { }

            foreach (var f in files)
                if (MediaIdentity.IsMedia(f)) yield return f;

            foreach (var d in subdirs)
            {
                var name = Path.GetFileName(d);
                if (SkipDirs.Contains(name) || (wholeDisk && SkipDirsWholeDisk.Contains(name))) continue;
                if (name.StartsWith('.') || name.StartsWith('$')) continue;
                try
                {
                    var attr = File.GetAttributes(d);
                    // ReparsePoint = atalho de pasta (junction): seguir poderia dar volta infinita.
                    if ((attr & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0) continue;
                    if ((attr & FileAttributes.Hidden) != 0) continue;
                }
                catch { continue; }
                stack.Push(d);
            }
        }
    }

    /// <summary>Cadastra/atualiza UM arquivo. Devolve true se for novo na biblioteca.</summary>
    static bool IndexFile(string path, long volumeId, string root, HashSet<string> seen)
    {
        try
        {
            var name = Path.GetFileName(path);
            // Arquivos temporários do yt-dlp e da conversão do TikTok.
            if (name.Contains(".h264-temp.") || name.Contains(".temp.") || name.Contains(".part")) return false;
            var kind = MediaIdentity.KindOf(path);
            if (kind == null) return false;
            var fi = new FileInfo(path);
            if (!fi.Exists) return false;
            long size = fi.Length, mtime = fi.LastWriteTimeUtc.Ticks;
            if (size < (kind == "video" ? MinVideoBytes : MinAudioBytes)) return false;
            var rel = Path.GetFullPath(path).Substring(root.Length);

            // 1. Mesmo caminho de antes
            var same = Db.ByPath(volumeId, rel);
            if (same != null)
            {
                seen.Add(same.Id);
                if (same.Size != size || same.MTime != mtime)
                    Db.UpdateLocation(same.Id, volumeId, rel, size, mtime, MediaIdentity.Fingerprint(path, size), 0);
                return false;
            }

            var fp = MediaIdentity.Fingerprint(path, size);

            // 2 e 3. Mesmo conteúdo já tem ficha?
            foreach (var other in Db.ByFingerprint(fp))
            {
                if (other.Online && File.Exists(other.FullPath)) return false;   // cópia: ignora
                // Movido (ou renomeado). Arquivo do PC renomeado ganha o título novo; o do Klipfy mantém o título limpo.
                Db.UpdateLocation(other.Id, volumeId, rel, size, mtime, fp, 0,
                    other.Origin == Origin.Local ? MediaIdentity.CleanTitle(path, false) : null);
                seen.Add(other.Id);
                return false;
            }

            // 4. Novo
            var item = NewItem(path, kind, fp, volumeId, rel, size, mtime, url: null);
            var clash = Db.ById(item.Id);
            if (clash != null)
            {
                // Mesmo vídeo do Klipfy em outro arquivo (ex.: baixou em MP4 e depois em MKV).
                if (clash.Online && File.Exists(clash.FullPath)) item.Id += "-" + fp.Substring(0, 6);
                else { Db.UpdateLocation(clash.Id, volumeId, rel, size, mtime, fp, 0); seen.Add(clash.Id); return false; }
            }
            Db.Insert(item, 0);
            seen.Add(item.Id);
            return true;
        }
        catch { return false; }   // arquivo em uso, sem permissão...: tenta na próxima varredura
    }

    static MediaItem NewItem(string path, string kind, string fp, long volumeId, string rel, long size, long mtime, string? url)
    {
        var fromName = MediaIdentity.FromFileName(path);
        var fromUrl = fromName == null ? MediaIdentity.FromUrl(url) : null;
        var who = fromName ?? fromUrl;
        return new MediaItem
        {
            Id = who != null ? MediaIdentity.KlipfyId(who.Value.platform, who.Value.remoteId, kind) : MediaIdentity.LocalId(fp),
            Origin = who != null ? Origin.Klipfy : Origin.Local,
            Platform = who?.platform ?? "Local",
            RemoteId = who?.remoteId,
            Url = url,
            Title = MediaIdentity.CleanTitle(path, fromName != null),
            Kind = kind,
            Ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant(),
            VolumeId = volumeId,
            RelPath = rel,
            Size = size,
            MTime = mtime,
            Fingerprint = fp
        };
    }

    // ================================================================== downloads novos
    /// <summary>O Baixar terminou um arquivo: entra direto na biblioteca, já com o ID e o link.</summary>
    public static void RegisterDownload(string file, string url)
    {
        if (_db == null) return;
        _ = Task.Run(async () =>
        {
            try { await _scanLock.WaitAsync(_cts.Token); } catch { return; }
            try
            {
                var kind = MediaIdentity.KindOf(file);
                if (kind == null || !File.Exists(file)) return;
                var vid = VolumeIdFor(file);
                if (vid == null) return;
                var fi = new FileInfo(file);
                var (root, rel) = Volumes.Split(file);
                var fp = MediaIdentity.Fingerprint(file, fi.Length);
                var item = NewItem(file, kind, fp, vid.Value, rel, fi.Length, fi.LastWriteTimeUtc.Ticks, url);
                if (item.Origin == Origin.Local)
                {
                    // Pasta fora do padrão: usa o link para montar o ID do Klipfy.
                    var who = MediaIdentity.FromUrl(url);
                    if (who != null)
                    {
                        item.Id = MediaIdentity.KlipfyId(who.Value.platform, who.Value.remoteId, kind);
                        item.Origin = Origin.Klipfy;
                        item.Platform = who.Value.platform;
                        item.RemoteId = who.Value.remoteId;
                        item.Title = MediaIdentity.CleanTitle(file, true);
                    }
                }
                var old = Db.ById(item.Id) ?? Db.ByPath(vid.Value, rel);
                if (old != null) Db.UpdateLocation(old.Id, vid.Value, rel, fi.Length, item.MTime, fp, 0);
                else Db.Insert(item, 0);
                RaiseChanged();
            }
            catch { }
            finally { _scanLock.Release(); }
            _ = Task.Run(ProbeWorker);
        });
    }

    // ================================================================== miniaturas e duração
    /// <summary>Em segundo plano: lê duração/resolução e gera as miniaturas dos itens novos.</summary>
    static async Task ProbeWorker()
    {
        if (Interlocked.Exchange(ref _probing, 1) == 1) return;   // já tem um rodando
        try
        {
            var ffprobe = Tools.Find("ffprobe");
            var ffmpeg = Tools.Find("ffmpeg");
            if (ffprobe == null || ffmpeg == null || _db == null) return;
            var ct = _cts.Token;
            int done = 0;
            while (!ct.IsCancellationRequested)
            {
                var batch = Db.Unprobed(16);
                if (batch.Count == 0) break;
                // 3 de cada vez: rápido sem travar o PC.
                await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (m, token) =>
                {
                    var id = m.Id;
                    try
                    {
                        if (!File.Exists(m.FullPath)) { Db.SaveProbe(id, 0, 0, 0, null); return; }
                        var p = await FileProbe.ProbeAsync(ffprobe, m.FullPath, token);
                        Db.SaveProbe(id, p?.Duration ?? 0, p?.Width ?? 0, p?.Height ?? 0, p?.Url);
                        // Era "local", mas o arquivo tem o link do Klipfy gravado dentro: vira "baixado pelo Klipfy".
                        if (m.Origin == Origin.Local && MediaIdentity.FromUrl(p?.Url) is { } who)
                        {
                            var newId = MediaIdentity.KlipfyId(who.platform, who.remoteId, m.Kind);
                            Db.Promote(id, newId, who.platform, who.remoteId, p!.Url);
                            if (Db.ById(newId) != null && Db.ById(id) == null) id = newId;
                        }
                        var thumb = ThumbFile(id);
                        if (!File.Exists(thumb) && (!m.IsAudio || p?.HasCover == true))
                            await FileProbe.ThumbnailAsync(ffmpeg, m.FullPath, thumb, p?.Duration ?? 0, m.IsAudio, token);
                    }
                    catch (OperationCanceledException) { }
                    catch { try { Db.SaveProbe(id, 0, 0, 0, null); } catch { } }
                    Interlocked.Increment(ref done);
                });
                if (!IsScanning) SetStatus($"Preparando miniaturas… {done}", false);
                RaiseChanged();
            }
            if (!IsScanning && done > 0)
            {
                var s = Db.Stats();
                SetStatus($"{s.total} itens na biblioteca", false);
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref _probing, 0); }
    }

    // ================================================================== vigias de pasta
    // FileSystemWatcher = o Windows avisa quando algo é criado/apagado/renomeado na pasta.
    // Assim a biblioteca se atualiza sozinha, sem você clicar em "Atualizar".
    static void RebuildWatchers()
    {
        lock (_watchers)
        {
            foreach (var w in _watchers) w.Dispose();
            _watchers.Clear();
            if (_db == null) return;
            foreach (var f in Db.Folders().Where(f => f.Online))
            {
                try
                {
                    if (!Directory.Exists(f.FullPath)) continue;
                    var w = new FileSystemWatcher(f.FullPath)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        InternalBufferSize = 64 * 1024
                    };
                    var folderId = f.Id;
                    FileSystemEventHandler h = (_, e) => OnFsEvent(folderId, e.FullPath);
                    w.Created += h;
                    w.Deleted += h;
                    w.Renamed += (_, e) => { OnFsEvent(folderId, e.FullPath); OnFsEvent(folderId, e.OldFullPath); };
                    w.Error += (_, _) => MarkDirty(folderId);   // muitos eventos de uma vez: relê a pasta
                    w.EnableRaisingEvents = true;
                    _watchers.Add(w);
                }
                catch { }
            }
        }
    }

    static void OnFsEvent(long folderId, string path)
    {
        // Só interessa mídia (ou uma pasta inteira movida/apagada, que não tem extensão).
        if (MediaIdentity.IsMedia(path) || Path.GetExtension(path) == "") MarkDirty(folderId);
    }

    static void MarkDirty(long folderId)
    {
        _dirtyFolders[folderId] = 1;
        // Espera 3 s sem novidades antes de reler (um download gera vários eventos seguidos).
        lock (_watchers)
        {
            _watchTimer?.Dispose();
            _watchTimer = new Timer(_ =>
            {
                var ids = _dirtyFolders.Keys.ToList();
                foreach (var id in ids) _dirtyFolders.TryRemove(id, out byte _);
                if (_db == null) return;
                var folders = Db.Folders().Where(f => ids.Contains(f.Id)).ToList();
                if (folders.Count > 0) _ = Task.Run(() => ScanAsync(folders));
            }, null, 3000, Timeout.Infinite);
        }
    }

    // ================================================================== ações da tela
    public static List<MediaItem> Items() => _db == null ? new List<MediaItem>() : Db.AllMedia();

    public static void SavePosition(string id, double seconds, double duration)
    {
        if (_db == null) return;
        bool watched = duration > 0 && seconds >= duration * 0.92;
        Db.SavePosition(id, watched ? 0 : seconds, watched);
        RaiseChanged();
    }

    public static void SetWatched(string id, bool watched)
    {
        if (_db == null) return;
        Db.SetWatched(id, watched);
        RaiseChanged();
    }

    /// <summary>Tira a ficha da lista e apaga a miniatura (não mexe no arquivo).</summary>
    static void Forget(MediaItem m)
    {
        Db.Delete(m.Id);
        try { File.Delete(ThumbFile(m.Id)); } catch { }
    }

    /// <summary>Manda o arquivo para a LIXEIRA do Windows e tira da biblioteca.</summary>
    public static bool DeleteFile(MediaItem m)
    {
        if (!RecycleBin.Send(m.FullPath)) return false;
        Forget(m);
        RaiseChanged();
        return true;
    }
}

/// <summary>Lixeira do Windows (dá para desfazer, diferente do File.Delete).</summary>
static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    public static bool Send(string path)
    {
        if (!File.Exists(path)) return true;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = path + "\0\0",   // a lista precisa terminar com dois \0
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI
        };
        return SHFileOperation(ref op) == 0 && !File.Exists(path);
    }
}
