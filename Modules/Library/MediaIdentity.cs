// =====================================================================================
// MediaIdentity.cs  —  O "RG" DE CADA VÍDEO
// =====================================================================================
// Cada arquivo da biblioteca ganha um ID que NÃO muda se você renomear ou mover o arquivo:
//
//   Baixado pelo Klipfy  ->  plataforma + ID do vídeo na plataforma
//                            ex.: youtube-dQw4w9WgXcQ, tiktok-7711450944206081298
//                            (o Klipfy salva o ID no nome: "Título [dQw4w9WgXcQ].mp4"
//                             e o link dentro do arquivo, no campo "comment")
//   Já estava no PC       ->  "local-" + impressão digital do conteúdo
//                            ex.: local-9f2c4a1b7e0d3c55
//
// Impressão digital (fingerprint) = um resumo do começo e do fim do arquivo + o tamanho.
// Ler o arquivo inteiro seria lento (vídeos de vários GB); 128 KB bastam para diferenciar.
// Se o arquivo for movido ou renomeado, a impressão digital continua a mesma.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Klipfy;

static class MediaIdentity
{
    public static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".wmv", ".flv", ".ts", ".mpg", ".mpeg", ".3gp" };
    public static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".m4a", ".opus", ".flac", ".wav", ".ogg", ".aac", ".wma" };

    /// <summary>Nomes das subpastas que o Klipfy cria (uma por plataforma).</summary>
    public static readonly HashSet<string> PlatformFolders = new(StringComparer.OrdinalIgnoreCase)
        { "YouTube", "TikTok", "Instagram", "X", "Facebook", "Twitch", "Kwai", "Vimeo", "Outros" };

    public static bool IsMedia(string path) => KindOf(path) != null;

    /// <summary>"video", "audio" ou null (não é mídia).</summary>
    public static string? KindOf(string path)
    {
        var ext = Path.GetExtension(path);
        if (VideoExt.Contains(ext)) return "video";
        if (AudioExt.Contains(ext)) return "audio";
        return null;
    }

    // ------------------------------------------------------------------ impressão digital
    const int Chunk = 64 * 1024;

    public static string Fingerprint(string path, long size)
    {
        using var sha = SHA1.Create();
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk);
        var buf = new byte[Chunk];
        var sizeBytes = BitConverter.GetBytes(size);
        sha.TransformBlock(sizeBytes, 0, sizeBytes.Length, null, 0);
        int n = ReadFull(f, buf);
        sha.TransformBlock(buf, 0, n, null, 0);
        if (size > Chunk * 2)
        {
            f.Seek(-Chunk, SeekOrigin.End);
            n = ReadFull(f, buf);
            sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).Substring(0, 16).ToLowerInvariant();
    }

    static int ReadFull(Stream s, byte[] buf)
    {
        int total = 0, n;
        while (total < buf.Length && (n = s.Read(buf, total, buf.Length - total)) > 0) total += n;
        return total;
    }

    // ------------------------------------------------------------------ IDs
    static string Slug(string platform) => platform.ToLowerInvariant() switch
    {
        "outros" => "web",
        var p => p
    };

    /// <summary>ID de um arquivo baixado pelo Klipfy. O áudio ganha "-audio" para não brigar com o vídeo do mesmo link.</summary>
    public static string KlipfyId(string platform, string remoteId, string kind) =>
        $"{Slug(platform)}-{remoteId}" + (kind == "audio" ? "-audio" : "");

    public static string LocalId(string fingerprint) => "local-" + fingerprint;

    // "Título [dQw4w9WgXcQ]" -> dQw4w9WgXcQ   (o padrão de nome que o Klipfy usa)
    static readonly Regex NameIdRx = new(@"\[([A-Za-z0-9_-]{5,40})\]\s*$", RegexOptions.Compiled);

    /// <summary>Tenta reconhecer um arquivo do Klipfy pelo nome + a pasta da plataforma.</summary>
    public static (string platform, string remoteId)? FromFileName(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var m = NameIdRx.Match(name);
        if (!m.Success) return null;
        var parent = Path.GetFileName(Path.GetDirectoryName(path) ?? "") ?? "";
        if (!PlatformFolders.Contains(parent)) return null;   // "[1080p]" num vídeo qualquer não conta
        var plat = PlatformFolders.First(p => p.Equals(parent, StringComparison.OrdinalIgnoreCase));
        return (plat, m.Groups[1].Value);
    }

    /// <summary>Plataforma + ID a partir do link (ex.: o link gravado dentro do arquivo).</summary>
    public static (string platform, string remoteId)? FromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
        var plat = DownloadEngine.Platform(url);
        string? id = plat switch
        {
            "YouTube" => Group(url, @"(?:v=|youtu\.be/|shorts/|live/|embed/)([A-Za-z0-9_-]{11})"),
            "TikTok" => Group(url, @"/(?:video|photo)/(\d+)"),
            "Instagram" => Group(url, @"/(?:p|reel|reels|tv)/([A-Za-z0-9_-]+)"),
            "X" => Group(url, @"/status/(\d+)"),
            "Facebook" => Group(url, @"(?:videos/|v=|reel/)(\d+)"),
            "Twitch" => Group(url, @"/(?:videos|clip)/([A-Za-z0-9_-]+)"),
            "Vimeo" => Group(url, @"vimeo\.com/(?:.*/)?(\d+)"),
            _ => null
        };
        // Site sem regra conhecida: usa um resumo do próprio link como ID.
        id ??= Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url.Trim()))).Substring(0, 12).ToLowerInvariant();
        return (plat, id);
    }

    static string? Group(string s, string pattern)
    {
        var m = Regex.Match(s, pattern);
        return m.Success ? m.Groups[1].Value : null;
    }

    // ------------------------------------------------------------------ título bonito
    // "001 - Música Tal [dQw4w9WgXcQ]"  ->  "Música Tal"
    static readonly Regex PrefixRx = new(@"^\d{1,4}\s*-\s*", RegexOptions.Compiled);

    public static string CleanTitle(string path, bool fromKlipfy)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        if (fromKlipfy)
        {
            name = NameIdRx.Replace(name, "").Trim();
            name = PrefixRx.Replace(name, "").Trim();
        }
        name = name.Replace('_', ' ').Trim();
        return name.Length == 0 ? Path.GetFileName(path) : name;
    }
}
