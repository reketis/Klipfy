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
// Jobs.cs  —  O "CENTRAL" DO MOTOR
// =====================================================================================
// Jobs.Execute é a PORTA DE ENTRADA ÚNICA: a janela (modo usuário ou dev) e o modo Vexa
// montam um RunRequest e entregam aqui; o Execute repassa para o módulo certo:
//   "web" / "tiktok"           -> DownloadEngine  (Modules/Download)
//   "local"                    -> ConvertEngine   (Modules/Convert)
//   "update"/"install"/"uninstall" -> aqui mesmo (cuidam do yt-dlp e do ffmpeg)
//
// Além disso, Jobs guarda os SERVIÇOS COMPARTILHADOS que os módulos usam ("internal"):
//   RunProcess (abre programas externos), EnsureDeps (instala o que falta),
//   ResolveDestination (escolha de pasta -> pasta real), UniqueName, FormatBytes, Finish.
//
// Para criar uma ferramenta nova: crie Modules/NomeDaFerramenta/NomeEngine.cs com um
// "public static Task<bool> Run(RunRequest, Emitter, CancellationToken)" e acrescente um "case" aqui.
// =====================================================================================
static class Jobs
{
    // Regex que reconhece linhas de PROGRESSO nas saídas dos programas:
    //   - yt-dlp:  "[download]  45.3% of ..."     -> parte  \[download\]\s+\d+(\.\d+)?%
    //   - ffmpeg:  "frame=  120 ..." / "size=  1024kB ..." -> parte  (frame|size)=\s*\d
    // "^" = início da linha. "@" antes da string = string literal (a barra \ não precisa ser dobrada).
    // RegexOptions.Compiled = compila o regex uma vez para ficar mais rápido.
    static readonly Regex ProgressRx = new(@"^(\[download\]\s+\d+(\.\d+)?%|(frame|size)=\s*\d)", RegexOptions.Compiled);

    // ---------------------------------------------------------------
    // PONTO DE ENTRADA ÚNICO: recebe um RunRequest e chama a tarefa certa.
    //   "async Task<bool>" = método assíncrono que, no fim, entrega true (deu certo) ou false (falhou).
    //   CancellationToken ct = "botão de cancelar" que vem de quem chamou.
    // ---------------------------------------------------------------
    public static async Task<bool> Execute(RunRequest req, Emitter o, CancellationToken ct)
    {
        // switch decide qual método rodar com base no texto de Operation.
        switch (req.Operation)
        {
            case "update": return await Update(o, ct);                          // atualizar o yt-dlp
            case "install": return await EnsureDeps(o, ct, force: true);        // instalar yt-dlp + ffmpeg
            case "uninstall": return await Uninstall(o, ct);                    // remover yt-dlp + ffmpeg
            case "local": return await ConvertEngine.Run(req, o, ct);                       // converter/comprimir arquivo do PC
            case "web": return await DownloadEngine.Run(req, o, ct);                           // baixar de YouTube etc.
            case "tiktok": return await DownloadEngine.Run(req, o, ct);                        // compatibilidade (Vexa): TikTok agora usa a mesma fila
            default:
                // Operação que ninguém conhece: avisa o erro e devolve falha.
                await o.Send("ERR", "Operação desconhecida.");
                return false;
        }
    }

    // ------------------------------------------------------------------
    // EnsureDeps = "garanta que as dependências existem"
    //   force == true  -> usuário clicou em "Instalar": avisa mesmo se já estiver tudo instalado.
    //   force == false -> chamada interna antes de baixar/converter: só instala se faltar.
    // ------------------------------------------------------------------
    internal static async Task<bool> EnsureDeps(Emitter o, CancellationToken ct, bool force = false)
    {
        // Lista de tuplas (id do pacote no winget, nome bonito) do que está faltando.
        var missing = new List<(string wingetId, string label)>();
        if (Tools.Find("yt-dlp") == null) missing.Add(("yt-dlp.yt-dlp", "yt-dlp"));
        if (Tools.Find("ffmpeg") == null) missing.Add(("Gyan.FFmpeg", "FFmpeg"));

        if (Tools.Find("ffmpeg") == null) missing.Add(("Gyan.FFmpeg", "FFmpeg"));
        // NOVO: Deno = runtime de JavaScript. O YouTube manda "desafios" em JS que o
        // yt-dlp precisa resolver; sem um runtime, alguns formatos somem e os erros aumentam.
        if (Tools.Find("deno") == null) missing.Add(("DenoLand.Deno", "Deno"));

        // Nada faltando: está tudo certo.
        if (missing.Count == 0)
        {
            if (force) await o.Send("OK", "Dependências já estão instaladas!");
            return true;
        }

        // Faltam coisas, então precisamos do winget (instalador de programas do Windows).
        var winget = Tools.Find("winget");
        if (winget == null)
        {
            // Sem winget: ensina o caminho manual (modo portátil com a pasta "tools").
            await o.Send("ERR", "Faltam: " + string.Join(", ", missing.Select(m => m.label)) +
                ". O winget não foi encontrado — coloque yt-dlp.exe e ffmpeg.exe na pasta \"tools\" ao lado do Klipfy.exe.");
            return false;
        }

        // Instala um por um, mostrando o andamento.
        foreach (var m in missing)
        {
            await o.Send("STEP", $"{m.label} não encontrado. Instalando via winget...");
            // Equivale a rodar no terminal:  winget install yt-dlp.yt-dlp --accept-source-agreements --accept-package-agreements
            // Os "--accept-..." evitam que o winget pare esperando você aceitar os termos.
            await RunProcess(winget, new[] { "install", m.wingetId, "--accept-source-agreements", "--accept-package-agreements" }, o, ct);
        }

        // Confere de novo: instalou mesmo? (o resultado do winget não é confiável, então olhamos o disco)
        bool ok = Tools.Find("yt-dlp") != null && Tools.Find("ffmpeg") != null;
        if (ok) await o.Send("OK", "Dependências prontas!");
        else await o.Send("ERR", "Não consegui instalar tudo. Se o winget pediu permissão, aceite e tente de novo.");
        return ok;
    }

    // Atualiza o yt-dlp. Os sites mudam o tempo todo, e o yt-dlp precisa acompanhar.
    // Atualiza o yt-dlp. Os sites mudam o tempo todo, e o yt-dlp precisa acompanhar.
    static async Task<bool> Update(Emitter o, CancellationToken ct)
    {
        var yt = Tools.Find("yt-dlp");
        if (yt == null) { await o.Send("ERR", "yt-dlp não está instalado. Use o botão Instalar."); return false; }

        await o.Send("STEP", "Buscando atualizações do yt-dlp...");
        // Plano A: "yt-dlp -U" = o próprio yt-dlp se atualiza. Devolve 0 se deu certo.
        int code = await RunProcess(yt, new[] { "-U" }, o, ct);
        if (code != 0)
        {
            // Plano B: pede ao winget.
            var winget = Tools.Find("winget");
            if (winget != null)
            {
                await o.Send("WARN", "Atualização direta falhou. Tentando pelo winget...");
                // --force: o "yt-dlp -U" já trocou o arquivo em outras vezes, então o winget
                // acha que ele foi "modificado" e se recusa a mexer. O --force manda substituir mesmo assim.
                // É seguro porque é o MESMO programa: só estamos trocando por uma versão nova.
                code = await RunProcess(winget, new[] { "upgrade", "yt-dlp.yt-dlp", "--force",
                    "--accept-source-agreements", "--accept-package-agreements" }, o, ct);
            }
        }

        if (code == 0) await o.Send("OK", "Motor atualizado!");
        // NOVO: antes, quando falhava, não aparecia nenhuma mensagem clara de erro.
        else await o.Send("ERR", "Não consegui atualizar o yt-dlp agora. Vou tentar de novo na próxima vez que abrir.");
        return code == 0;
    }

    // Remove yt-dlp e FFmpeg (só os instalados pelo winget).
    static async Task<bool> Uninstall(Emitter o, CancellationToken ct)
    {
        var winget = Tools.Find("winget");
        if (winget == null) { await o.Send("ERR", "winget não encontrado."); return false; }

        await o.Send("STEP", "Removendo yt-dlp...");
        await RunProcess(winget, new[] { "uninstall", "yt-dlp.yt-dlp", "--accept-source-agreements" }, o, ct);
        await o.Send("STEP", "Removendo FFmpeg...");
        await RunProcess(winget, new[] { "uninstall", "Gyan.FFmpeg", "--accept-source-agreements" }, o, ct);
        await o.Send("OK", "Dependências desinstaladas.");
        return true;   // note: sempre devolve true, mesmo se o winget falhar (candidato a melhoria)
    }

    // Converte bytes em texto legível: 1536 -> "1.5 KB"; 5242880 -> "5 MB".
    internal static string FormatBytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        // Enquanto o valor for >= 1024, divide por 1024 e avança para a próxima unidade.
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        // :0.## = até 2 casas decimais, sem zeros sobrando.
        return $"{value:0.##} {units[unit]}";
    }

    // ------------------------------------------------------------------
    // Finish = mensagem final padrão: sucesso (código 0) ou erro (qualquer outro código)
    // ------------------------------------------------------------------
    internal static async Task<bool> Finish(int code, Emitter o)
    {
        if (code == 0) await o.Send("OK", "Concluído com sucesso!");
        else await o.Send("ERR", $"O processo terminou com erro (código {code}). Detalhes em: {LogFile.Today}");
        return code == 0;
    }

    /// <summary>
    /// "app" = cria uma pasta "Downloads" dentro da pasta do arquivo original (conversão local)
    /// ou dentro da pasta do programa (downloads da internet).
    /// </summary>
    // ResolveDestination transforma a escolha do usuário ("desktop", "app"...) numa pasta REAL
    // que já existe no disco. originalFile é null nos downloads e tem o caminho no modo "local".
    internal static string ResolveDestination(RunRequest req, string? originalFile)
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);   // C:\Users\VOCÊ
        var userDownloads = Path.Combine(user, "Downloads");
        string dest;
        switch (req.Destination)
        {
            case "desktop":
                dest = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                break;
            case "app":
                // Pasta "Downloads" ao lado do arquivo original (local) ou ao lado do Klipfy.exe (web/tiktok).
                var baseDir = originalFile != null
                    ? (Path.GetDirectoryName(originalFile) ?? Tools.AppDir)
                    : Tools.AppDir;
                dest = Path.Combine(baseDir, "Downloads");
                break;
            case "custom":
                dest = (req.CustomPath ?? "").Trim().Trim('"');
                if (dest.Length == 0) dest = userDownloads;
                // Se for só a raiz do disco (C: ou C:\), cria uma subpasta, como no script original
                // Detecta "X:" ou "X:\" (2º caractere é ':' e, sem a barra final, sobram só 2 letras)
                // e evita despejar arquivos soltos na raiz do disco.
                if (dest.Length >= 2 && dest[1] == ':' && dest.TrimEnd('\\', '/').Length == 2)
                    dest = Path.Combine(dest.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, "download de vídeo");
                dest = dest.TrimEnd('\\', '/');
                break;
            default:
                // "downloads" e qualquer valor desconhecido caem aqui.
                dest = userDownloads;
                break;
        }

        // Garante que a pasta existe (CreateDirectory não reclama se já existir).
        try { Directory.CreateDirectory(dest); }
        catch
        {
            // Sem permissão para criar a pasta (ex.: programa em Arquivos de Programas): usa Downloads do usuário
            dest = userDownloads;
            Directory.CreateDirectory(dest);
        }
        return dest;
    }

    // Devolve um caminho de arquivo que AINDA NÃO existe, para nunca sobrescrever nada.
    // Se "convertido_video.mp4" já existe, tenta "1_convertido_video.mp4", "2_...", e assim por diante.
    // "n++" usa o valor atual de n e depois soma 1.
    internal static string UniqueName(string dir, string prefix, string name, string ext)
    {
        var file = Path.Combine(dir, prefix + name + ext);
        int n = 1;
        while (File.Exists(file)) file = Path.Combine(dir, $"{n++}_{prefix}{name}{ext}");
        return file;
    }

    // ------------------------------------------------------------------
    // RunProcess = A FUNÇÃO MAIS IMPORTANTE DO PROJETO
    // Abre um programa externo (yt-dlp, ffmpeg, winget), espera ele terminar e
    // manda tudo que ele escreve para o Emitter, linha por linha.
    // Devolve o "código de saída" do programa: 0 = sucesso, diferente de 0 = erro, -1 = nem conseguiu abrir.
    // ------------------------------------------------------------------
    internal static async Task<int> RunProcess(string file, IEnumerable<string> args, Emitter o, CancellationToken ct)
    {
        // ProcessStartInfo = "como abrir o programa".
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,     // captura a saída normal (stdout) em vez de mostrar no console
            RedirectStandardError = true,      // captura a saída de erro (stderr). O ffmpeg escreve o progresso AQUI.
            UseShellExecute = false,           // obrigatório para poder redirecionar a saída
            CreateNoWindow = true,             // não abre aquela janela preta do terminal
            StandardOutputEncoding = Encoding.UTF8,   // lê acentos e emojis corretamente
            StandardErrorEncoding = Encoding.UTF8
        };
        // ArgumentList adiciona cada argumento separado; o .NET cuida das aspas e espaços.
        // Isso evita bugs com caminhos com espaços e evita "injeção" de comandos via shell.
        var argList = args.ToList();
        foreach (var a in argList) psi.ArgumentList.Add(a);
        // CMD = o comando exato que vai rodar (o terminal do modo dev mostra na aba "Comando").
        await o.Send("CMD", CommandLine(file, argList));
        // Dá ao processo filho o nosso PATH ampliado (assim o yt-dlp consegue achar o ffmpeg).
        psi.Environment["PATH"] = Tools.BuildPath();
        // O yt-dlp é feito em Python: isso força saída em UTF-8.
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        // "using var" = o objeto é liberado automaticamente quando o método terminar.
        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (Exception ex) { await o.Send("ERR", "Não consegui iniciar " + Path.GetFileName(file) + ": " + ex.Message); return -1; }

        // Se o usuário cancelar (ct), mata o processo e todos os filhos dele (Kill(true) = árvore inteira).
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });

        // Função local: classifica cada linha como PROGRESSO ou LOG comum.
        // PROG vira barra de progresso na tela; LOG vai para a caixa de texto.
        async Task Emit(string line)
        {
            if (ProgressRx.IsMatch(line)) await o.Send("PROG", line);
            else await o.Send("LOG", line);
        }

        // Lê stdout e stderr AO MESMO TEMPO (Task.WhenAll). Se lesse um de cada vez, o programa
        // poderia travar esperando alguém esvaziar o outro buffer (um "deadlock" clássico).
        await Task.WhenAll(Pump(p.StandardOutput, Emit), Pump(p.StandardError, Emit));
        await p.WaitForExitAsync();         // espera o processo realmente encerrar
        ct.ThrowIfCancellationRequested();  // se foi cancelado, lança OperationCanceledException (a janela trata isso)
        return p.ExitCode;
    }

    /// <summary>Monta o comando como você digitaria no terminal (com aspas onde tem espaço).</summary>
    internal static string CommandLine(string file, IEnumerable<string> args)
    {
        static string Q(string a) => a.Length == 0 || a.Any(c => char.IsWhiteSpace(c) || c == '"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;
        return Path.GetFileNameWithoutExtension(file) + " " + string.Join(" ", args.Select(Q));
    }

    /// <summary>
    /// RunCapture = roda um programa e devolve TUDO o que ele escreveu (sem mandar linha por linha para a tela).
    /// Usado para "perguntas" rápidas, como ler as qualidades de um vídeo (yt-dlp -J devolve um JSON).
    /// </summary>
    internal static async Task<(int code, string stdout, string stderr)> RunCapture(string file, IEnumerable<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PATH"] = Tools.BuildPath();
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        using var p = new Process { StartInfo = psi };
        try { p.Start(); } catch { return (-1, "", ""); }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await Task.WhenAll(outTask, errTask);
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, outTask.Result, errTask.Result);
    }

    /// <summary>Lê o texto separando por \n e também por \r (ffmpeg/winget atualizam a mesma linha com \r).</summary>
    // Por que não usar ReadLine()? Porque ffmpeg/winget "redesenham" a mesma linha de progresso usando só \r.
    // ReadLine só entenderia \n e ficaria esperando uma linha completa que nunca chega.
    // Então lemos caractere por caractere e cortamos em \r OU \n.
    static async Task Pump(StreamReader r, Func<string, Task> onLine)
    {
        var buf = new char[2048];          // lê em blocos de até 2048 caracteres
        var sb = new StringBuilder();      // monta a linha atual caractere a caractere
        int n;
        // ReadAsync devolve quantos caracteres leu; 0 = o programa fechou a saída (acabou).
        while ((n = await r.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            for (int i = 0; i < n; i++)
            {
                var c = buf[i];
                if (c == '\r' || c == '\n')
                {
                    // Fim de linha: entrega o que juntou (se não estiver vazio) e zera o acumulador.
                    if (sb.Length > 0) { await onLine(sb.ToString()); sb.Clear(); }
                }
                else sb.Append(c);   // caractere normal: acumula
            }
        }
        // Sobrou texto sem quebra de linha no final? Entrega também.
        if (sb.Length > 0) await onLine(sb.ToString());
    }
}