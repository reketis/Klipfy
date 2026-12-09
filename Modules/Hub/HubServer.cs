// =====================================================================================
// HubServer.cs  —  O "SERVIDOR" DO HUB (streaming na rede de casa)
// =====================================================================================
// O Klipfy do PC vira um mini-site na rede de casa (Wi-Fi). Qualquer aparelho com navegador
// abre http://IP-DO-PC:8090 e vê a Biblioteca como uma "Netflix": coleções, temporadas,
// continuar assistindo. Nada vai para a internet: tudo fica dentro da sua casa.
//
// Por baixo é o Kestrel, o servidor web do próprio .NET (o mesmo de sites ASP.NET).
//
// O que ele responde:
//   /                       -> o app do Hub (HTML/CSS/JS embutidos no Klipfy.exe, pasta Modules/Hub/web)
//   /api/hello              -> nome do PC e se precisa de código de acesso
//   /api/login?code=1234    -> confere o código e guarda um cookie no aparelho
//   /api/library            -> a biblioteca inteira, já organizada em coleções e pastas
//   /api/thumb/{id}         -> miniatura
//   /api/stream/{id}        -> o arquivo em si (com "Range": dá para pular para qualquer ponto)
//   /api/transcode/{id}     -> converte AO VIVO para MP4 (H.264/AAC) quando o navegador não abre o
//                              formato original (MKV, AVI, WMV, HEVC...). ?start=segundos para pular.
//   /api/progress/{id}      -> salva onde parou (o mesmo "continuar assistindo" do PC)
//   /api/watched/{id}       -> marca/desmarca como assistido
//
// Este é o mesmo servidor que o futuro app Android do Hub vai usar.
// =====================================================================================

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Klipfy;

static class HubServer
{
    static WebApplication? _app;
    static readonly SemaphoreSlim _lock = new(1, 1);
    // Quem está assistindo: IP do aparelho -> última vez que mandou o progresso.
    static readonly ConcurrentDictionary<string, DateTime> _viewers = new();

    public static bool IsRunning => _app != null;
    public static int Port { get; private set; }
    public static string? LastError { get; private set; }

    /// <summary>Ligou, desligou ou mudou o número de pessoas assistindo (chega fora da thread da tela).</summary>
    public static event Action? StateChanged;
    static void Raise() { try { StateChanged?.Invoke(); } catch { } }

    /// <summary>Aparelhos que mandaram progresso nos últimos 30 segundos.</summary>
    public static int Watching => _viewers.Count(v => (DateTime.UtcNow - v.Value).TotalSeconds < 30);

    // ================================================================== ligar / desligar
    public static async Task<bool> StartAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_app != null) return true;
            LastError = null;
            var first = Settings.HubPort;
            // Se a porta estiver ocupada por outro programa, tenta as próximas.
            for (int port = first; port < first + 6; port++)
            {
                try
                {
                    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
                    builder.Logging.ClearProviders();
                    // ListenAnyIP = aceita conexões de qualquer aparelho da rede (não só deste PC).
                    builder.WebHost.ConfigureKestrel(o => o.ListenAnyIP(port));
                    var app = builder.Build();
                    Map(app);
                    await app.StartAsync();
                    _app = app;
                    Port = port;
                    Raise();
                    return true;
                }
                catch (Exception ex) when (IsPortInUse(ex))
                {
                    continue;
                }
            }
            LastError = $"As portas {first} a {first + 5} estão ocupadas por outro programa.";
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally { _lock.Release(); Raise(); }
        return false;
    }

    static bool IsPortInUse(Exception ex) =>
        ex is IOException || ex.InnerException is SocketException || ex is SocketException ||
        ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase);

    public static async Task StopAsync()
    {
        await _lock.WaitAsync();
        try
        {
            var app = _app;
            _app = null;
            if (app != null)
            {
                try { using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)); await app.StopAsync(cts.Token); } catch { }
                try { await app.DisposeAsync(); } catch { }
            }
            _viewers.Clear();
        }
        finally { _lock.Release(); Raise(); }
    }

    /// <summary>Endereços deste PC na rede de casa (ex.: http://192.168.0.10:8090).</summary>
    public static List<string> Addresses()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                // Placas virtuais (máquinas virtuais, WSL, VPN) não servem para o celular.
                var desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("vethernet") || desc.Contains("vmware") || desc.Contains("hyper-v") ||
                    desc.Contains("wsl") || desc.Contains("loopback") || desc.Contains("bluetooth")) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.") || ip.StartsWith("127.")) continue;
                    list.Add($"http://{ip}:{Port}");
                }
            }
        }
        catch { }
        // Endereços de casa (192.168.x.x) primeiro.
        return list.Distinct().OrderBy(a => a.Contains("//192.168.") ? 0 : a.Contains("//10.") ? 1 : 2).ToList();
    }

    // ================================================================== rotas
    static readonly Dictionary<string, string> Mime = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8",
        [".svg"] = "image/svg+xml", [".webmanifest"] = "application/manifest+json", [".png"] = "image/png", [".jpg"] = "image/jpeg",
        [".mp4"] = "video/mp4", [".m4v"] = "video/mp4", [".webm"] = "video/webm", [".mkv"] = "video/x-matroska", [".mov"] = "video/quicktime",
        [".mp3"] = "audio/mpeg", [".m4a"] = "audio/mp4", [".aac"] = "audio/aac", [".opus"] = "audio/ogg", [".ogg"] = "audio/ogg",
        [".wav"] = "audio/wav", [".flac"] = "audio/flac"
    };

    // Formatos que os navegadores (Chrome, Safari, Edge) tocam direto. O resto passa pelo ffmpeg.
    static readonly HashSet<string> BrowserFriendly = new(StringComparer.OrdinalIgnoreCase)
        { "mp4", "m4v", "webm", "mp3", "m4a", "aac", "ogg", "opus", "wav", "flac" };

    static void Map(WebApplication app)
    {
        // ---------- código de acesso (se estiver ligado) ----------
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            if (path.StartsWith("/api/") && path != "/api/hello" && path != "/api/login" && !Authorized(ctx))
            {
                ctx.Response.StatusCode = 401;
                return;
            }
            await next(ctx);
        });

        // ---------- o app do Hub (arquivos embutidos) ----------
        app.MapGet("/", () => Embedded("index.html"));
        app.MapGet("/{file}", (string file) => Embedded(file));

        // ---------- API ----------
        app.MapGet("/api/hello", (HttpContext ctx) => Results.Json(new
        {
            name = Environment.MachineName,
            version = AppInfo.Version,
            needsCode = Settings.HubCode != "",
            authorized = Authorized(ctx)
        }));

        app.MapGet("/api/login", (HttpContext ctx, string? code) =>
        {
            if (Settings.HubCode == "" || code == Settings.HubCode)
            {
                ctx.Response.Cookies.Append("kcode", code ?? "", new CookieOptions { MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax });
                return Results.Ok();
            }
            return Results.StatusCode(401);
        });

        app.MapGet("/api/library", () => Results.Content(LibraryJson(), "application/json; charset=utf-8"));

        app.MapGet("/api/thumb/{id}", (string id) =>
        {
            var f = Library.ThumbFile(id);
            if (id.Contains("..") || !File.Exists(f)) return Results.NotFound();
            return Results.File(f, "image/jpeg");
        });

        app.MapGet("/api/stream/{id}", (string id) =>
        {
            var m = Find(id);
            if (m == null) return Results.NotFound();
            var mime = Mime.TryGetValue(Path.GetExtension(m.FullPath), out var t) ? t : "application/octet-stream";
            // enableRangeProcessing = o navegador pode pedir "do byte X ao Y": é isso que deixa pular no vídeo.
            return Results.File(m.FullPath, mime, enableRangeProcessing: true);
        });

        app.MapGet("/api/transcode/{id}", Transcode);
        app.MapGet("/api/seekpoint/{id}", SeekPoint);

        app.MapPost("/api/progress/{id}", (HttpContext ctx, string id, double pos, double dur) =>
        {
            Library.SavePosition(id, pos, dur);
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
            bool isNew = !_viewers.ContainsKey(ip) || (DateTime.UtcNow - _viewers[ip]).TotalSeconds >= 30;
            _viewers[ip] = DateTime.UtcNow;
            if (isNew) Raise();
            return Results.Ok();
        });

        app.MapPost("/api/watched/{id}", (string id, bool value) =>
        {
            Library.SetWatched(id, value);
            return Results.Ok();
        });
    }

    static bool Authorized(HttpContext ctx)
    {
        var code = Settings.HubCode;
        if (code == "") return true;
        // O navegador manda o código num cookie; o app Android manda no endereço (?k=1234) ou no cabeçalho.
        if (ctx.Request.Cookies.TryGetValue("kcode", out var c) && c == code) return true;
        if (ctx.Request.Query.TryGetValue("k", out var q) && q.ToString() == code) return true;
        return ctx.Request.Headers.TryGetValue("X-Klipfy-Code", out var h) && h.ToString() == code;
    }

    static IResult Embedded(string file)
    {
        if (file.Contains("..") || file.Contains('/')) return Results.NotFound();
        var asm = Assembly.GetExecutingAssembly();
        var stream = asm.GetManifestResourceStream("hub/" + file);
        if (stream == null) return Results.NotFound();
        var mime = Mime.TryGetValue(Path.GetExtension(file), out var t) ? t : "application/octet-stream";
        return Results.Stream(stream, mime);
    }

    static MediaItem? Find(string id)
    {
        if (!Library.IsStarted) return null;
        var m = Library.Db.ById(id);
        return m != null && m.Online && File.Exists(m.FullPath) ? m : null;
    }

    // ================================================================== a biblioteca em JSON
    /// <summary>Monta a resposta do /api/library: os itens + a árvore de coleções/pastas (a mesma do PC).</summary>
    public static string LibraryJson()
    {
        var all = Library.Items();
        var folders = Library.IsStarted ? Library.Db.Folders() : new List<FolderRow>();
        var roots = LibraryTree.Build(all, folders);

        var items = new Dictionary<string, object>();
        foreach (var m in all)
        {
            items[m.Id] = new
            {
                id = m.Id,
                title = m.Title,
                kind = m.Kind,
                platform = m.Platform,
                ext = m.Ext,
                duration = Math.Round(m.Duration, 1),
                position = Math.Round(m.Position, 1),
                watched = m.Watched,
                online = m.Online,
                size = m.Size,
                height = m.Height,
                thumb = File.Exists(m.ThumbPath),
                folder = LibraryTree.FolderOf(m),
                direct = BrowserFriendly.Contains(m.Ext),
                url = m.Url,
                added = m.AddedAt.ToString("o", CultureInfo.InvariantCulture),
                played = m.LastPlayed?.ToString("o", CultureInfo.InvariantCulture)
            };
        }

        object Node(LibNode n) => new
        {
            key = n.Key,
            name = n.Name,
            offline = n.Offline,
            videos = n.Videos,
            audios = n.Audios,
            info = n.CountText(),
            cover = n.AllItems().OrderBy(x => Path.GetFileName(x.RelPath), NaturalComparer.Instance)
                     .Take(40).FirstOrDefault(x => File.Exists(x.ThumbPath))?.Id,
            files = n.Files.OrderBy(x => Path.GetFileName(x.RelPath), NaturalComparer.Instance).Select(x => x.Id).ToList(),
            children = n.Children.Values.Where(c => c.Total > 0).OrderBy(c => c.Name, NaturalComparer.Instance).Select(Node).ToList()
        };

        var resume = all.Where(m => m.Online && !m.Watched && m.Position > 5 && m.Duration > 0)
                        .OrderByDescending(m => m.LastPlayed ?? DateTime.MinValue).Take(20).Select(m => m.Id).ToList();
        var recent = all.OrderByDescending(m => m.AddedAt).Take(20).Select(m => m.Id).ToList();

        return JsonSerializer.Serialize(new
        {
            pc = Environment.MachineName,
            items,
            roots = roots.Select(Node).ToList(),
            resume,
            recent
        });
    }

    // ================================================================== conversão ao vivo
    /// <summary>
    /// Para formatos que o navegador não abre: o ffmpeg converte enquanto você assiste e manda
    /// um MP4 "fragmentado" (que pode começar a tocar antes de terminar).
    /// Vídeo que já é H.264 só troca de "caixa" (-c:v copy): quase não gasta o PC.
    /// </summary>
    static async Task Transcode(HttpContext ctx, string id, double? start, int? enc)
    {
        var m = Find(id);
        var ffmpeg = Tools.Find("ffmpeg");
        if (m == null || ffmpeg == null) { ctx.Response.StatusCode = 404; return; }

        var (vcodec, acodec) = await Codecs(m.FullPath, ctx.RequestAborted);
        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        if (start is > 0) args.AddRange(new[] { "-ss", start.Value.ToString("0.###", CultureInfo.InvariantCulture) });
        args.AddRange(new[] { "-i", m.FullPath });
        if (m.IsAudio)
        {
            args.AddRange(new[] { "-vn", "-c:a", "aac", "-b:a", "192k" });
        }
        else
        {
            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0?" });
            if (vcodec == "h264" && enc != 1) args.AddRange(new[] { "-c:v", "copy" });
            else args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
                                       "-vf", "scale='min(1920,iw)':-2" });
            if (acodec == "aac") args.AddRange(new[] { "-c:a", "copy" });
            else args.AddRange(new[] { "-c:a", "aac", "-b:a", "160k", "-ac", "2" });
        }
        args.AddRange(new[] { "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", "pipe:1" });

        var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        try { p.Start(); } catch { ctx.Response.StatusCode = 500; return; }
        _ = p.StandardError.ReadToEndAsync();   // esvazia o canal de erros (senão o ffmpeg pode travar)

        ctx.Response.ContentType = m.IsAudio ? "audio/mp4" : "video/mp4";
        ctx.Response.Headers["Cache-Control"] = "no-store";
        try
        {
            await p.StandardOutput.BaseStream.CopyToAsync(ctx.Response.Body, 64 * 1024, ctx.RequestAborted);
        }
        catch { }   // o aparelho fechou o vídeo ou pulou para outro ponto: normal
        finally
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
        }
    }

    /// <summary>
    /// Onde o vídeo REALMENTE vai começar se pedir para pular para "t".
    /// Quando o vídeo só troca de caixa (-c:v copy), ele só consegue começar num "quadro-chave"
    /// (keyframe), que pode ser uns segundos antes de t. O app precisa saber o ponto exato para a
    /// barra de tempo não ficar errada. Sem quadro-chave por perto: avisa para converter de verdade (enc=1).
    /// </summary>
    static async Task<IResult> SeekPoint(string id, double t, HttpContext ctx)
    {
        var m = Find(id);
        if (m == null) return Results.NotFound();
        if (t <= 0.5 || m.IsAudio) return Results.Json(new { t = Math.Max(0, t), enc = 0 });
        var (vcodec, _) = await Codecs(m.FullPath, ctx.RequestAborted);
        if (vcodec != "h264") return Results.Json(new { t, enc = 0 });   // vai converter: começa no ponto exato

        var ffprobe = Tools.Find("ffprobe");
        if (ffprobe != null)
        {
            var from = Math.Max(0, t - 20).ToString("0.###", CultureInfo.InvariantCulture);
            var to = (t + 0.3).ToString("0.###", CultureInfo.InvariantCulture);
            var (code, outp, _) = await Jobs.RunCapture(ffprobe, new[]
            {
                "-v", "error", "-select_streams", "v:0", "-skip_frame", "nokey", "-show_entries", "frame=pts_time",
                "-read_intervals", $"{from}%{to}", "-of", "csv=p=0", m.FullPath
            }, ctx.RequestAborted);
            if (code == 0)
            {
                var keys = outp.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => double.TryParse(l.Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : -1)
                    .Where(v => v >= 0 && v <= t + 0.05).ToList();
                if (keys.Count > 0) return Results.Json(new { t = keys.Max(), enc = 0 });
            }
        }
        return Results.Json(new { t, enc = 1 });
    }

    // Lê quais codecs o arquivo usa (ex.: "h264", "hevc", "aac", "opus").
    static async Task<(string v, string a)> Codecs(string file, CancellationToken ct)
    {
        var ffprobe = Tools.Find("ffprobe");
        if (ffprobe == null) return ("", "");
        try
        {
            var (code, json, _) = await Jobs.RunCapture(ffprobe,
                new[] { "-v", "error", "-show_entries", "stream=codec_type,codec_name", "-print_format", "json", file }, ct);
            if (code != 0) return ("", "");
            using var doc = JsonDocument.Parse(json);
            string v = "", a = "";
            foreach (var s in doc.RootElement.GetProperty("streams").EnumerateArray())
            {
                var type = s.TryGetProperty("codec_type", out var t) ? t.GetString() : "";
                var name = s.TryGetProperty("codec_name", out var n) ? n.GetString() ?? "" : "";
                if (type == "video" && v == "" && name is not ("mjpeg" or "png")) v = name;
                if (type == "audio" && a == "") a = name;
            }
            return (v, a);
        }
        catch { return ("", ""); }
    }
}
