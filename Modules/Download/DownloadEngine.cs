using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Klipfy;

// =====================================================================================
// DownloadEngine.cs  —  MOTOR DO MÓDULO "BAIXAR"
// =====================================================================================
// A fila de downloads: links e playlists -> um vídeo por vez, com pausas anti-bloqueio,
// histórico, repescagem, subpasta por plataforma e conversão do TikTok para H.264.
// Usa o yt-dlp (e o ffmpeg) através dos serviços compartilhados de Jobs.
// =====================================================================================

// Resultado de UM download. "enum" = uma lista fechada de opções com nome.
// Melhor que usar texto ("ok", "bloqueado"...): se errar uma letra, o compilador avisa.
//   Ok          -> baixou
//   Skipped     -> já estava no histórico (pulado)
//   Unavailable -> culpa do VÍDEO (removido, privado, bloqueado no país): esperar não resolve
//   Blocked     -> culpa do SEU IP (o YouTube desconfiou de robô): esperar resolve
//   Failed      -> qualquer outro erro
enum DlStatus { Ok, Skipped, Unavailable, Blocked, Failed }

static class DownloadEngine
{
    // ------------------------------------------------------------------
    // PoliteArgs = argumentos que fazem o yt-dlp se comportar menos como robô.
    // Usado em todo download do YouTube/sites (Web).
    // ------------------------------------------------------------------
    static List<string> PoliteArgs()
    {
        var a = new List<string>
        {
            // Espera 1s entre cada REQUISIÇÃO (pegar página, pegar formatos, legendas...).
            "--sleep-requests", "1",
            // Antes de cada VÍDEO, espera um tempo ALEATÓRIO entre 3 e 8 segundos.
            // Aleatório importa: um robô espera sempre o mesmo tempo, gente não.
            "--sleep-interval", "3",
            "--max-sleep-interval", "8",
            // Se a conexão cair, tenta de novo até 10 vezes (o vídeo inteiro e cada pedaço).
            "--retries", "10",
            "--fragment-retries", "10",
            // Entre as tentativas, espera cada vez mais: 1s, 2s, 4s, 8s... até no máximo 30s.
            // Isso é "backoff exponencial": insistir rápido só piora o bloqueio.
            "--retry-sleep", "exp=1:30",
            // Se falhar ao LER a página do vídeo, tenta de novo 3 vezes.
            "--extractor-retries", "3",
            // Histórico: anota o ID de cada vídeo baixado com sucesso e PULA os que já estão lá.
            "--download-archive", ArchivePath(),
        };

        a.AddRange(JsRuntimeArgs());
        return a;
    }

    // Se o Deno existe, diz ao yt-dlp exatamente onde ele está
    // (assim funciona mesmo que o Deno não esteja no PATH do Windows).
    static string[] JsRuntimeArgs()
    {
        var deno = Tools.Find("deno");
        return deno != null ? new[] { "--js-runtimes", "deno:" + deno } : Array.Empty<string>();
    }

    // Caminho do arquivo de histórico: C:\Users\VOCÊ\AppData\Local\Klipfy\historico-downloads.txt
    // Fica na mesma pasta do crash.log (veja App.xaml.cs).
    static string ArchivePath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "historico-downloads.txt");
    }

    // ==================================================================
    // FILA DE DOWNLOADS
    // ==================================================================
    // Tempos de pausa quando o YouTube bloqueia por suspeita de robô.
    const int PauseMinutes = 5;          // depois de um bloqueio
    const int LongPauseMinutes = 20;     // depois de 3 bloqueios seguidos
    const int BlocksForLongPause = 3;

    // Um item da fila: a posição (para numerar o arquivo) e o link.
    record QueueItem(int Number, string Url);

    // Arquivo com os links que falharam: C:\Users\VOCÊ\AppData\Local\Klipfy\falhas.txt
    // "public" porque a janela também usa (botão "Tentar os que falharam").
    public static string FailedPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy", "falhas.txt");

    // ------------------------------------------------------------------
    // FormatArgs = argumentos de formato do yt-dlp.
    //   -f = seletor de formato. bv* = best video, ba = best audio, "+" junta, "/" = alternativa.
    //   -x = extrair só o áudio.
    // ------------------------------------------------------------------
    //
    // Formatos aceitos (veja Core/Models.cs):
    //   "v:ALTURA:FPS:CONTAINER"  vídeo. ALTURA/FPS = limite máximo (0 = sem limite). CONTAINER = mp4 ou mkv.
    //   "a:FORMATO:KBPS"          só áudio. FORMATO = mp3, m4a, opus, wav, flac. KBPS = 0 -> melhor/original.
    //   "best", "1080", "mp3", "m4a", "mp4"  -> nomes antigos (o Vexa ainda manda esses).
    // ------------------------------------------------------------------
    static string[] FormatArgs(string? format)
    {
        // Nomes antigos viram o formato novo equivalente.
        format = format switch
        {
            "1080" => "v:1080:0:mp4",
            "mp3" => "a:mp3:0",
            "m4a" => "a:m4a:0",
            null or "" or "best" or "mp4" => "v:0:0:mp4",
            _ => format
        };
        var p = format.Split(':');

        if (p[0] == "a")
        {
            var fmt = p.Length > 1 && p[1] is "mp3" or "m4a" or "opus" or "wav" or "flac" ? p[1] : "mp3";
            int kbps = p.Length > 2 && int.TryParse(p[2], out var k) ? k : 0;
            // M4A "original": prefere o áudio que JÁ é m4a (AAC) -> só copia, não perde qualidade.
            var sel = fmt == "m4a" ? "ba[ext=m4a]/ba/b" : fmt == "opus" ? "ba[acodec=opus]/ba/b" : "ba/b";
            // --audio-quality: "320K" = taxa fixa; "0" = a melhor do codificador (VBR).
            var q = kbps > 0 && fmt is "mp3" or "m4a" or "opus" ? kbps + "K" : "0";
            return new[] { "-f", sel, "-x", "--audio-format", fmt, "--audio-quality", q };
        }

        // Vídeo: "bv*[height<=1080][fps<=30]" = o melhor vídeo que respeita os limites.
        int h = p.Length > 1 && int.TryParse(p[1], out var hh) ? hh : 0;
        int f = p.Length > 2 && int.TryParse(p[2], out var ff) ? ff : 0;
        var container = p.Length > 3 && p[3] == "mkv" ? "mkv" : "mp4";
        var filt = (h > 0 ? $"[height<={h}]" : "") + (f > 0 ? $"[fps<={f}]" : "");
        var hOnly = h > 0 ? $"[height<={h}]" : "";
        // Ordem de preferência (o "/" é "senão"): vídeo+áudio m4a -> vídeo+qualquer áudio ->
        // arquivo único com o limite -> qualquer coisa (para o download nunca falhar por causa do filtro).
        var selector = $"bv*{filt}+ba[ext=m4a]/bv*{filt}+ba/b{hOnly}/bv*+ba/b";
        return new[] { "-f", selector, "--merge-output-format", container };
    }

    /// <summary>Separa as flags extras do modo dev respeitando aspas: --sub-langs "pt,en" vira 2 itens.</summary>
    static List<string> SplitFlags(string? extra)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(extra)) return list;
        var cur = new StringBuilder();
        bool quoted = false;
        foreach (var c in extra)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted) { if (cur.Length > 0) { list.Add(cur.ToString()); cur.Clear(); } continue; }
            cur.Append(c);
        }
        if (cur.Length > 0) list.Add(cur.ToString());
        return list;
    }

    // ------------------------------------------------------------------
    // BuildArgs = TODOS os argumentos de um download, num lugar só.
    // Usado pelo DownloadOne (de verdade) e pela prévia do comando no modo dev (PreviewCommand).
    // ------------------------------------------------------------------
    static List<string> BuildArgs(string link, string? format, string dest, string namePrefix, string cookieBrowser, string? extra)
    {
        // "%" no prefixo seria lido como campo do yt-dlp; o prefixo só tem números, mas por garantia:
        var template = Path.Combine(dest, namePrefix.Replace("%", "%%") + "%(title)s [%(id)s].%(ext)s");

        // --no-playlist: cada item da fila é UM vídeo (playlists já foram abertas em ExpandLinks).
        // --encoding utf-8: força o yt-dlp a escrever as mensagens em UTF-8. Sem isso, títulos com
        // acento ou símbolo ("Música", "＞") chegavam embaralhados e o caminho do arquivo não batia.
        var a = new List<string> { "--newline", "--windows-filenames", "--no-overwrites", "--no-playlist", "--encoding", "utf-8" };
        a.AddRange(PoliteArgs());
        // --embed-metadata: grava DENTRO do arquivo o título, a data e o LINK de origem (no campo "comment").
        a.Add("--embed-metadata");
        a.AddRange(FormatArgs(format));
        // Plano B: usa o login do navegador (cookies). Só é usado na repescagem de vídeos bloqueados.
        if (cookieBrowser != "") a.AddRange(new[] { "--cookies-from-browser", cookieBrowser });
        // Flags extras do modo dev entram por último, antes do nome do arquivo (assim podem sobrescrever as nossas).
        a.AddRange(SplitFlags(extra));
        a.AddRange(new[] { "-o", template, "--", link });
        return a;
    }

    /// <summary>Prévia do comando (modo dev): o que seria executado para o PRIMEIRO link.</summary>
    public static string PreviewCommand(string link, string? format, string destFolder, string? extra)
    {
        var url = NormalizeUrl(link) ?? "[LINK]";
        var folder = Path.Combine(destFolder, Platform(url));
        return Jobs.CommandLine("yt-dlp", BuildArgs(url, format, folder, "", "", extra));
    }

    // ------------------------------------------------------------------
    // Classify = olha o código de saída e os erros e decide o que aconteceu.
    // ------------------------------------------------------------------
    static DlStatus Classify(int code, string errors, bool skipped)
    {
        if (skipped) return DlStatus.Skipped;   // já estava no histórico (o yt-dlp devolve 0 nesse caso)
        if (code == 0) return DlStatus.Ok;

        var e = errors.ToLowerInvariant();

        // Culpa do SEU IP: o YouTube desconfiou. Esperar resolve.
        if (e.Contains("not a bot") || e.Contains("sign in to confirm") ||
            e.Contains("http error 429") || e.Contains("too many requests") || e.Contains("rate-limit"))
            return DlStatus.Blocked;

        // Culpa do VÍDEO. Esperar NÃO resolve.
        if (e.Contains("video unavailable") || e.Contains("this video is unavailable") ||
            e.Contains("private video") || e.Contains("has been removed") || e.Contains("been terminated") ||
            e.Contains("not available in your country") || e.Contains("members-only") ||
            e.Contains("unsupported url"))
            return DlStatus.Unavailable;

        return DlStatus.Failed;
    }

    // ------------------------------------------------------------------
    // DownloadOne = baixa UM link e diz o que aconteceu.
    // namePrefix: texto na frente do nome, ex.: "001 - " (a fila numera os arquivos).
    // O padrão [%(id)s] no nome é mantido: a futura biblioteca vai ler o ID por ele.
    // ------------------------------------------------------------------
    static async Task<(DlStatus status, string? file)> DownloadOne(string yt, string link, string? format, string dest,
                                            string namePrefix, Emitter o, CancellationToken ct,
                                            string cookieBrowser = "", string? extra = null)
    {
        var a = BuildArgs(link, format, dest, namePrefix, cookieBrowser, extra);


        var errors = new StringBuilder();
        bool skipped = false;
        bool cookieError = false;
        string? file = null;   // caminho FINAL do arquivo, lido das mensagens do yt-dlp

        // O grampo: espia cada linha procurando erros, o aviso de "já baixado" e o nome do arquivo.
        var spy = o.Tap((kind, text) =>
        {
            lock (errors)   // stdout e stderr chegam ao mesmo tempo
            {
                if (text.StartsWith("ERROR")) errors.AppendLine(text);
                // Erro ao LER os cookies (navegador aberto, criptografia do Chrome...): avisamos depois.
                if (text.StartsWith("ERROR") && text.Contains("cookie", StringComparison.OrdinalIgnoreCase)) cookieError = true;
                if (text.Contains("already been recorded in the archive") ||
                    text.Contains("has already been downloaded"))
                    skipped = true;
                // A ÚLTIMA linha "Destination:/Merging formats into" é o arquivo final
                // (antes dela vêm os pedaços de vídeo e áudio separados).
                var m = FinalPathRx.Match(text);
                if (m.Success) file = m.Groups[1].Value.Trim();
            }
        });

        int code = await Jobs.RunProcess(yt, a, spy, ct);
        if (cookieError)
            await o.Send("WARN", $"Não consegui ler os cookies do {cookieBrowser}. Feche o navegador e tente de novo, " +
                                 "ou escolha o Firefox em Ferramentas (é o que funciona melhor).");
        return (Classify(code, errors.ToString(), skipped), file);
    }

    // Reconhece as linhas do yt-dlp que dizem onde o arquivo foi salvo:
    //   [download] Destination: C:\...\video.mp4
    //   [Merger] Merging formats into "C:\...\video.mp4"
    //   [ExtractAudio] Destination: C:\...\musica.mp3
    static readonly Regex FinalPathRx = new(
        @"^\[(?:download|Merger|ExtractAudio)\] (?:Destination: |Merging formats into "")(.+?)""?$",
        RegexOptions.Compiled);

    // ------------------------------------------------------------------
    // Platform = descobre a plataforma pelo endereço do link. Vira o nome da subpasta.
    // Olha o "host" (a parte youtube.com / tiktok.com do link), não o texto inteiro:
    // assim um link do YouTube com "tiktok" no título não é confundido.
    // ------------------------------------------------------------------
    public static string Platform(string url)
    {
        if (url.StartsWith("ytsearch", StringComparison.OrdinalIgnoreCase)) return "YouTube";
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";
        // Is("tiktok.com") aceita tiktok.com, www.tiktok.com, vm.tiktok.com...
        bool Is(params string[] domains) => domains.Any(d => host == d || host.EndsWith("." + d));

        if (Is("youtube.com", "youtu.be")) return "YouTube";
        if (Is("tiktok.com")) return "TikTok";
        if (Is("instagram.com")) return "Instagram";
        if (Is("x.com", "twitter.com")) return "X";
        if (Is("facebook.com", "fb.watch")) return "Facebook";
        if (Is("twitch.tv")) return "Twitch";
        if (Is("kwai.com")) return "Kwai";
        if (Is("vimeo.com")) return "Vimeo";
        return "Outros";
    }

    // FindById = acha o arquivo baixado pelo "[ID]" que está no nome.
    // O ID (ex.: 7711450944206081298, dQw4w9WgXcQ) só tem letras, números, - e _,
    // então ele nunca embaralha, mesmo quando o título vem cheio de símbolos.
    static string? FindById(string folder, string? printedPath)
    {
        if (printedPath == null) return null;
        var m = Regex.Match(printedPath, @"\[([A-Za-z0-9_-]+)\]\.[A-Za-z0-9]+$");
        if (!m.Success) return null;
        var tag = "[" + m.Groups[1].Value + "]";
        var skip = new[] { ".part", ".ytdl", ".temp", ".tmp" };
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => f.Name.Contains(tag)
                         && !skip.Contains(f.Extension.ToLowerInvariant())
                         && !f.Name.Contains(".h264-temp."))
                .OrderByDescending(f => f.LastWriteTimeUtc)   // o mais recente é o que acabou de baixar
                .Select(f => f.FullName)
                .FirstOrDefault();
        }
        catch { return null; }
    }

    // Formatos que geram VÍDEO (os outros, mp3/m4a, são só áudio).
    static bool IsVideoFormat(string? format) => !(format is "mp3" or "m4a" || (format ?? "").StartsWith("a:"));

    // ------------------------------------------------------------------
    // ConvertToUniversal = reconverte um vídeo para H.264 + AAC (abre em qualquer aparelho/editor).
    // O TikTok costuma mandar HEVC (H.265), que muitos editores e celulares antigos não abrem.
    // Converte para um arquivo temporário e só troca pelo original se der certo:
    // se a conversão falhar, você ainda fica com o vídeo baixado.
    // Devolve o caminho do arquivo final.
    // ------------------------------------------------------------------
    static async Task<string> ConvertToUniversal(string ffmpeg, string file, Emitter o, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(file)!;
        var final = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".mp4");
        var tmp = Path.Combine(dir, Path.GetFileNameWithoutExtension(file) + ".h264-temp.mp4");
        await o.Send("STEP", "Convertendo para H.264 universal...");
        try
        {
            int code = await Jobs.RunProcess(ffmpeg, new[] {
                "-hide_banner", "-y", "-i", file,
                "-c:v", "libx264", "-preset", "fast", "-crf", "22", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", tmp }, o, ct);
            if (code == 0 && File.Exists(tmp))
            {
                if (!string.Equals(file, final, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
                File.Move(tmp, final, overwrite: true);
                return final;
            }
            await o.Send("WARN", "Não consegui converter para H.264; mantive o vídeo original.");
            return file;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }   // nunca deixa lixo para trás
        }
    }

    // ------------------------------------------------------------------
    // LooksLikePlaylist = o link é de uma playlist? (aí precisamos "abrir" ela em vídeos)
    // ------------------------------------------------------------------
    static bool LooksLikePlaylist(string url)
    {
        var u = url.ToLowerInvariant();
        // "ytsearch5:nome" = os 5 primeiros resultados da busca: abre como playlist (um card por vídeo).
        if (Regex.IsMatch(u, @"^ytsearch([2-9]|\d{2}):")) return true;
        return u.Contains("list=") || u.Contains("/playlist");
    }

    // ------------------------------------------------------------------
    // ExpandLinks = transforma cada playlist na lista dos vídeos dela.
    // Assim a FILA controla vídeo por vídeo (pausa, repescagem, falhas),
    // em vez de entregar a playlist inteira para o yt-dlp e torcer.
    // ------------------------------------------------------------------
    static async Task<List<string>> ExpandLinks(string yt, List<string> links, Emitter o, CancellationToken ct)
    {
        var result = new List<string>();
        foreach (var link in links)
        {
            if (!LooksLikePlaylist(link)) { result.Add(link); continue; }

            await o.Send("STEP", "Lendo a playlist: " + link);
            var urls = new List<string>();
            // Emitter "silencioso": guarda os links e só mostra erros (uma playlist de 300 vídeos
            // encheria o log com 300 links).
            var quiet = new Emitter((k, t) =>
            {
                lock (urls)
                {
                    if (t.StartsWith("http")) urls.Add(t.Trim());
                    else if (t.StartsWith("ERROR") || t.StartsWith("WARNING")) return o.Send("LOG", t);
                }
                return Task.CompletedTask;
            });

            // --flat-playlist = lista os vídeos SEM abrir cada um (rápido e com poucos pedidos).
            // --print url     = imprime só o link de cada vídeo, um por linha.
            var a = new List<string> { "--flat-playlist", "--print", "url", "--sleep-requests", "1" };
            a.AddRange(JsRuntimeArgs());
            a.AddRange(new[] { "--", link });
            await Jobs.RunProcess(yt, a, quiet, ct);

            if (urls.Count == 0)
            {
                await o.Send("WARN", "Não consegui ler a playlist; vou tentar o link como vídeo único.");
                result.Add(link);
            }
            else
            {
                await o.Send("STEP", $"Playlist com {urls.Count} vídeo(s).");
                result.AddRange(urls);
            }
        }
        // Distinct: o mesmo vídeo colado duas vezes (ou em duas playlists) entra uma vez só.
        return result.Distinct().ToList();
    }

    // ------------------------------------------------------------------
    // Cooldown = pausa com contagem regressiva na tela.
    // Usa PROG para a contagem: aparece na linha de progresso e NÃO enche o arquivo de log.
    // Task.Delay(…, ct): se o usuário clicar em Cancelar, a pausa para na hora.
    // ------------------------------------------------------------------
    static async Task Cooldown(int minutes, string reason, Emitter o, CancellationToken ct)
    {
        await o.Send("WARN", $"{reason} Pausando {minutes} min para o YouTube \"esfriar\"...");
        var end = DateTime.Now.AddMinutes(minutes);
        while (DateTime.Now < end)
        {
            var left = end - DateTime.Now;
            await o.Send("PROG", $"⏸ Pausa anti-bloqueio: {left:mm\\:ss} restantes (Cancelar interrompe a fila)");
            await Task.Delay(1000, ct);
        }
        await o.Send("STEP", "Pausa encerrada. Continuando a fila...");
    }

    // ------------------------------------------------------------------
    // Run = A FILA. Aceita um ou vários links (um por linha), inclusive playlists.
    //   1. Lê os links, abre as playlists, tira repetidos.
    //   2. Baixa um por vez. Indisponível -> pula. Bloqueio -> guarda e PAUSA.
    //   3. No fim, repescagem: tenta de novo os bloqueados/falhos (uma vez).
    //   4. O que ainda falhar vai para falhas.txt (botão "Tentar os que falharam").
    //   5. Mostra o resumo.
    // ------------------------------------------------------------------
    public static async Task<bool> Run(RunRequest req, Emitter o, CancellationToken ct)
    {
        // Separa por quebra de linha, espaço ou tab: aceita colar uma lista de qualquer jeito.
        // Exceção: uma linha de BUSCA ("ytsearch1:nome da música", o Vexa manda assim) fica inteira,
        // senão "nome da música" viraria três "links".
        var raw = (req.Input ?? "")
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(l => Regex.IsMatch(l.Trim(), @"^ytsearch\d{0,2}:", RegexOptions.IgnoreCase)
                ? new[] { l.Trim() }
                : l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            .Select(x => x.Trim().Trim('"'))
            .Where(x => x.Length > 0)
            .ToList();
        if (raw.Count == 0) { await o.Send("ERR", "Cole o link do vídeo (ou vários, um por linha)."); return false; }

        // Valida cada link. Os inválidos são avisados e ficam de fora.
        var links = new List<string>();
        foreach (var r in raw)
        {
            var safe = NormalizeUrl(r);
            if (safe == null) await o.Send("WARN", "Ignorado (não é um link válido): " + r);
            else links.Add(safe);
        }
        if (links.Count == 0) { await o.Send("ERR", "Nenhum link válido. Use endereços http(s)://..."); return false; }

        if (!await Jobs.EnsureDeps(o, ct)) return false;
        var dest = Jobs.ResolveDestination(req, null);
        await o.Send("FOLDER", dest);
        await o.Send("STEP", "Salvando em: " + dest + "  (uma subpasta por plataforma)");
        var yt = Tools.Find("yt-dlp")!;
        var ffmpeg = Tools.Find("ffmpeg")!;

        var urls = await ExpandLinks(yt, links, o, ct);
        var queue = urls.Select((u, i) => new QueueItem(i + 1, u)).ToList();
        int total = queue.Count;
        // Numeração "001 - " só faz sentido com mais de um vídeo.
        string Prefix(QueueItem q) => total > 1 ? $"{q.Number:000} - " : "";
        // Eventos "estruturados" para a interface de usuário montar a lista bonitinha:
        //   QUEUE  total
        //   ITEM   número|total|link            (começou um item)
        //   RESULT status|link|arquivo           (terminou um item)
        // O modo dev simplesmente ignora esses tipos.
        await o.Send("QUEUE", total.ToString());

        // Pastas que receberam arquivos (para o botão "Abrir pasta" no fim).
        var usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Process = baixa UM item da fila na subpasta da plataforma, converte se for TikTok,
        // e avisa a tela do arquivo gerado. Função local: enxerga dest, yt, ffmpeg, req... daqui de dentro.
        async Task<DlStatus> Process(QueueItem q, string cookieBrowser = "")
        {
            var plat = Platform(q.Url);
            var folder = Path.Combine(dest, plat);           // ex.: Downloads\TikTok
            Directory.CreateDirectory(folder);
            await o.Send("ITEM", $"{q.Number}|{total}|{q.Url}");

            var (st, file) = await DownloadOne(yt, q.Url, req.Format, folder, Prefix(q), o, ct, cookieBrowser, req.Extra);
            // Plano B para achar o arquivo: se o caminho lido do yt-dlp não existe no disco
            // (título com caracteres estranhos), procura pelo [ID] no nome, que é sempre simples.
            if (st == DlStatus.Ok && (file == null || !File.Exists(file)))
                file = FindById(folder, file);
            if (st == DlStatus.Ok && file != null && File.Exists(file))
            {
                // (MKV é escolha de quem quer o original: não reconverte.)
                if (plat == "TikTok" && IsVideoFormat(req.Format) && !(req.Format ?? "").EndsWith(":mkv"))
                    file = await ConvertToUniversal(ffmpeg, file, o, ct);
                await o.Send("FILE", file);
                // Entra direto na Biblioteca, já com o ID do vídeo e o link de origem.
                Library.RegisterDownload(file, q.Url);
            }
            if (st is DlStatus.Ok or DlStatus.Skipped) usedFolders.Add(folder);
            await o.Send("RESULT", $"{st}|{q.Url}|{file ?? ""}");
            return st;
        }

        int ok = 0, skipped = 0;
        var unavailable = new List<QueueItem>();
        var retry = new List<(QueueItem item, DlStatus why)>();
        int blocksInARow = 0;

        // ---------- 1ª passada ----------
        for (int i = 0; i < queue.Count; i++)
        {
            var q = queue[i];
            await o.Send("STEP", $"[{q.Number}/{total}] {q.Url}");
            var st = await Process(q);

            switch (st)
            {
                case DlStatus.Ok: ok++; blocksInARow = 0; break;
                case DlStatus.Skipped: skipped++; blocksInARow = 0; await o.Send("LOG", "↷ Já estava no histórico, pulei."); break;
                case DlStatus.Unavailable: unavailable.Add(q); blocksInARow = 0; await o.Send("WARN", "Indisponível, pulando para o próximo."); break;
                case DlStatus.Failed: retry.Add((q, st)); await o.Send("WARN", "Falhou; vou tentar de novo no fim da fila."); break;
                case DlStatus.Blocked:
                    retry.Add((q, st));
                    blocksInARow++;
                    // Só pausa se ainda tem vídeo para baixar depois deste.
                    if (i < queue.Count - 1)
                    {
                        bool longPause = blocksInARow >= BlocksForLongPause;
                        await Cooldown(longPause ? LongPauseMinutes : PauseMinutes,
                            longPause ? $"Bloqueado {blocksInARow}x seguidas pelo YouTube." : "O YouTube bloqueou (suspeita de robô).",
                            o, ct);
                    }
                    break;
            }
        }

        // ---------- Repescagem ----------
        var stillFailed = new List<QueueItem>();
        if (retry.Count > 0)
        {
            // Se teve bloqueio, espera antes de insistir.
            if (retry.Any(r => r.why == DlStatus.Blocked))
                await Cooldown(PauseMinutes, "Antes da repescagem.", o, ct);

            await o.Send("STEP", $"Repescagem: tentando de novo {retry.Count} vídeo(s)...");
            // Plano B ligado em Ferramentas? Os BLOQUEADOS são tentados com o login do navegador.
            var browser = Settings.CookieBrowser;
            if (browser != "" && retry.Any(r => r.why == DlStatus.Blocked))
                await o.Send("STEP", $"Plano B ativo: os bloqueados vão usar os cookies do {browser}.");
            blocksInARow = 0;
            for (int i = 0; i < retry.Count; i++)
            {
                var (q, why) = retry[i];
                await o.Send("STEP", $"[repescagem {i + 1}/{retry.Count}] {q.Url}");
                var st = await Process(q, why == DlStatus.Blocked ? browser : "");
                switch (st)
                {
                    case DlStatus.Ok: ok++; blocksInARow = 0; break;
                    case DlStatus.Skipped: skipped++; blocksInARow = 0; break;
                    case DlStatus.Unavailable: unavailable.Add(q); blocksInARow = 0; break;
                    case DlStatus.Blocked:
                        stillFailed.Add(q);
                        blocksInARow++;
                        // Na repescagem, 3 bloqueios seguidos = desiste do resto (fica salvo para depois).
                        if (blocksInARow >= BlocksForLongPause)
                        {
                            stillFailed.AddRange(retry.Skip(i + 1).Select(r => r.item));
                            await o.Send("WARN", "O YouTube continua bloqueando. Salvei o resto para tentar mais tarde.");
                            i = retry.Count;   // sai do for
                        }
                        else if (i < retry.Count - 1)
                            await Cooldown(PauseMinutes, "Bloqueado de novo.", o, ct);
                        break;
                    default: stillFailed.Add(q); break;
                }
            }
        }

        // ---------- Salva as falhas ----------
        try
        {
            var path = FailedPath();
            if (stillFailed.Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllLines(path, stillFailed.Select(f => f.Url));
            }
            else if (File.Exists(path)) File.Delete(path);   // tudo resolvido: limpa a lista antiga
        }
        catch { }

        // Tudo caiu numa plataforma só? Então "Abrir pasta" abre direto a subpasta dela.
        if (usedFolders.Count == 1) await o.Send("FOLDER", usedFolders.First());

        // ---------- Resumo ----------
        await o.Send("STEP", "══════════ RESUMO ══════════");
        await o.Send("OK", $"{ok} baixado(s)");
        if (skipped > 0) await o.Send("LOG", $"↷ {skipped} já estavam baixados (pulados)");
        if (unavailable.Count > 0)
        {
            await o.Send("ERR", $"{unavailable.Count} indisponível(is):");
            foreach (var u in unavailable) await o.Send("LOG", "   " + u.Url);
        }
        if (stillFailed.Count > 0)
        {
            await o.Send("WARN", $"{stillFailed.Count} não baixado(s) por bloqueio/erro (salvos para tentar depois):");
            foreach (var f in stillFailed) await o.Send("LOG", "   " + f.Url);
        }

        return stillFailed.Count == 0 && (ok + skipped) > 0;
    }

    // ------------------------------------------------------------------
    // NormalizeUrl = só deixa passar endereços http/https.
    // Se a pessoa colou "youtube.com/..." sem o https://, completa. Devolve null se não for um link válido.
    // ------------------------------------------------------------------
    public static string? NormalizeUrl(string text)
    {
        text = text.Trim();
        // Busca por título (o Vex manda "ytsearch1:nome da música"): é válida, o yt-dlp entende.
        if (Regex.IsMatch(text, @"^ytsearch\d{0,2}:\S", RegexOptions.IgnoreCase)) return text;
        if (text.StartsWith("-")) return null;                       // parece opção do yt-dlp, não link
        if (!text.Contains("://")) text = "https://" + text;         // completa o esquema
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        return text;
    }

    // ==================================================================
    // PROBE = "LER O VÍDEO ANTES DE BAIXAR"
    // ==================================================================
    // Pergunta ao yt-dlp (yt-dlp -J) tudo sobre UM link: título, canal, duração, miniatura e a
    // lista de formatos. A tela usa isso para mostrar só as qualidades que EXISTEM de verdade
    // (4K, 1440p, 1080p 60fps...) com o tamanho aproximado de cada uma.
    // Não baixa nada. Só é usado com UM link (com 40 links seriam 40 consultas extras ao YouTube).
    // ==================================================================

    /// <summary>Uma qualidade de vídeo disponível. Fps = 60 para "60fps", 30 para o resto.</summary>
    public record VideoQuality(int Height, int Fps, string Label, long? ApproxBytes);

    /// <summary>O que o Klipfy descobriu sobre um link.</summary>
    public record MediaProbe(string Title, string? Uploader, double? Duration, string? Thumbnail,
                             List<VideoQuality> Video, string? AudioDesc, long? AudioBytes);

    public static async Task<MediaProbe?> ProbeAsync(string url, CancellationToken ct)
    {
        var yt = Tools.Find("yt-dlp");
        var safe = NormalizeUrl(url);
        if (yt == null || safe == null) return null;

        var args = new List<string> { "-J", "--no-playlist", "--skip-download", "--no-warnings", "--encoding", "utf-8", "--sleep-requests", "1" };
        args.AddRange(JsRuntimeArgs());
        args.AddRange(new[] { "--", safe });
        LogFile.Write("STEP", "Lendo as qualidades de: " + safe);

        var (code, stdout, stderr) = await Jobs.RunCapture(yt, args, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            LogFile.Write("ERR", "Não consegui ler as qualidades: " + stderr.Trim());
            return null;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            string Str(System.Text.Json.JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
            double? Num(System.Text.Json.JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : null;
            long? Size(System.Text.Json.JsonElement e) => (long?)(Num(e, "filesize") ?? Num(e, "filesize_approx"));

            // Melhor áudio separado (para somar no tamanho dos vídeos e descrever a fonte do áudio).
            double bestAbr = 0; long? audioBytes = null; string? audioDesc = null;
            // Qualidades de vídeo agrupadas por (altura, fps). Guarda o MAIOR tamanho de cada grupo.
            var groups = new Dictionary<(int h, int fps), long?>();

            if (root.TryGetProperty("formats", out var formats) && formats.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var f in formats.EnumerateArray())
                {
                    var vcodec = Str(f, "vcodec");
                    var acodec = Str(f, "acodec");
                    if (Str(f, "ext") == "mhtml") continue;   // "storyboards" (miniaturas), não é vídeo

                    if ((vcodec == "none" || vcodec == "") && acodec != "none" && acodec != "")
                    {
                        var abr = Num(f, "abr") ?? Num(f, "tbr") ?? 0;
                        if (abr >= bestAbr)
                        {
                            bestAbr = abr;
                            audioBytes = Size(f);
                            var codec = acodec.Split('.')[0].Replace("mp4a", "AAC").Replace("opus", "Opus");
                            var asr = Num(f, "asr");
                            audioDesc = $"{codec} • {abr:0} kbps" + (asr is > 0 ? $" • {asr / 1000:0.#} kHz" : "");
                        }
                        continue;
                    }

                    var h = (int)(Num(f, "height") ?? 0);
                    if (h < 144 || vcodec == "none") continue;
                    var fps = (Num(f, "fps") ?? 30) >= 48 ? 60 : 30;
                    var key = (h, fps);
                    var size = Size(f);
                    if (!groups.TryGetValue(key, out var cur) || (size ?? 0) > (cur ?? 0)) groups[key] = size;
                }
            }

            static string Label(int h) => h switch
            {
                >= 4320 => "8K",
                >= 2160 => "4K",
                >= 1440 => "2K • 1440p",
                _ => $"{h}p"
            };

            var video = groups
                .OrderByDescending(g => g.Key.h).ThenByDescending(g => g.Key.fps)
                .Select(g => new VideoQuality(g.Key.h, g.Key.fps,
                    Label(g.Key.h) + (g.Key.fps == 60 ? " • 60fps" : ""),
                    g.Value.HasValue ? g.Value + (audioBytes ?? 0) : null))
                .ToList();

            var title = Str(root, "title");
            var uploader = Str(root, "uploader");
            // Miniatura: prefere uma .jpg (o WPF nem sempre abre .webp, o formato padrão do YouTube).
            var thumb = Str(root, "thumbnail");
            if (root.TryGetProperty("thumbnails", out var thumbs) && thumbs.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                string? jpg = null;
                foreach (var t in thumbs.EnumerateArray())
                {
                    var u = Str(t, "url");
                    if (u.Contains(".jpg", StringComparison.OrdinalIgnoreCase)) jpg = u;   // a lista vem da menor para a maior
                }
                if (jpg != null) thumb = jpg;
            }
            return new MediaProbe(title == "" ? safe : title, uploader == "" ? null : uploader,
                                  Num(root, "duration"), thumb == "" ? null : thumb, video, audioDesc, audioBytes);
        }
        catch (Exception ex)
        {
            LogFile.Write("ERR", "Resposta estranha do yt-dlp ao ler qualidades: " + ex.Message);
            return null;
        }
    }
}
