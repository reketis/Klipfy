// =====================================================================================
// FileProbe.cs  —  LÊ AS INFORMAÇÕES DE DENTRO DO ARQUIVO E FAZ A MINIATURA
// =====================================================================================
// ffprobe (vem junto com o FFmpeg) = "raio-x" do arquivo: duração, resolução e as etiquetas
// gravadas dentro dele. O Klipfy grava o LINK de origem na etiqueta "comment" (--embed-metadata),
// então mesmo um vídeo renomeado ainda é reconhecido como baixado pelo Klipfy.
//
// ffmpeg tira UMA imagem do vídeo (um pouco depois do começo, para fugir da tela preta)
// e salva como .jpg em AppData\Local\Klipfy\miniaturas\<ID>.jpg.
// =====================================================================================

using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Klipfy;

record FileProbeResult(double Duration, int Width, int Height, string? Url, bool HasCover);

static class FileProbe
{
    public static async Task<FileProbeResult?> ProbeAsync(string ffprobe, string file, CancellationToken ct)
    {
        var (code, json, _) = await Jobs.RunCapture(ffprobe,
            new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", file }, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            double duration = 0;
            string? url = null;
            if (root.TryGetProperty("format", out var fmt))
            {
                if (fmt.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.String)
                    double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                if (fmt.TryGetProperty("tags", out var tags))
                    foreach (var t in tags.EnumerateObject())
                    {
                        // O nome da etiqueta muda de formato para formato: comment, COMMENT, purl...
                        var key = t.Name.ToLowerInvariant();
                        if (key is "comment" or "purl" or "description" && t.Value.ValueKind == JsonValueKind.String)
                        {
                            var v = t.Value.GetString() ?? "";
                            if (v.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !v.Contains(' ')) { url = v.Trim(); break; }
                        }
                    }
            }
            int w = 0, h = 0;
            bool cover = false;
            if (root.TryGetProperty("streams", out var streams))
                foreach (var s in streams.EnumerateArray())
                {
                    if (!s.TryGetProperty("codec_type", out var ct2) || ct2.GetString() != "video") continue;
                    // "attached_pic" = capa de música (não é vídeo de verdade).
                    bool isCover = s.TryGetProperty("disposition", out var disp) &&
                                   disp.TryGetProperty("attached_pic", out var ap) && ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1;
                    if (isCover) { cover = true; continue; }
                    if (w == 0 && s.TryGetProperty("width", out var ww) && s.TryGetProperty("height", out var hh))
                    {
                        w = ww.GetInt32();
                        h = hh.GetInt32();
                    }
                }
            return new FileProbeResult(duration, w, h, url, cover);
        }
        catch { return null; }
    }

    /// <summary>Gera a miniatura. Para música, usa a capa (se tiver). Devolve true se criou.</summary>
    public static async Task<bool> ThumbnailAsync(string ffmpeg, string file, string outJpg, double duration, bool audio, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outJpg)!);
        var tmp = outJpg + ".tmp.jpg";
        string[] args;
        if (audio)
            args = new[] { "-v", "error", "-y", "-i", file, "-an", "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "4", tmp };
        else
        {
            // 15% do vídeo (no máximo 60 s): passa da abertura preta, sem demorar em vídeos longos.
            // (duration < 0 = segunda tentativa: pega o primeiro quadro.)
            var at = duration < 0 ? 0 : duration > 0 ? Math.Min(duration * 0.15, 60) : 3;
            args = new[] { "-v", "error", "-y", "-ss", at.ToString("0.###", CultureInfo.InvariantCulture), "-i", file,
                           "-frames:v", "1", "-vf", "scale=480:-2", "-q:v", "4", tmp };
        }
        var (code, _, _) = await Jobs.RunCapture(ffmpeg, args, ct);
        try
        {
            if (code == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 0)
            {
                File.Move(tmp, outJpg, overwrite: true);
                return true;
            }
            if (File.Exists(tmp)) File.Delete(tmp);
        }
        catch { }
        // Vídeo curtinho demais para o ponto escolhido: tenta o primeiro quadro.
        if (!audio && duration >= 0) return await ThumbnailAsync(ffmpeg, file, outJpg, -1, false, ct);
        return false;
    }
}
