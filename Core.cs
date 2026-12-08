// =====================================================================================
// Core.cs  —  O "MOTOR" DO KLIPFY
// =====================================================================================
// Este arquivo NÃO tem nada de tela. Ele contém toda a lógica de trabalho:
//   - achar o yt-dlp e o ffmpeg no computador (classe Tools)
//   - instalar / atualizar / desinstalar essas ferramentas (classe Jobs)
//   - baixar vídeos, converter e comprimir arquivos (classe Jobs)
//   - rodar programas externos e ler o que eles escrevem (RunProcess / Pump)
//
// IDEIA CENTRAL: o Klipfy não baixa nem converte nada sozinho.
// Ele é um "controle remoto" bonito para dois programas de linha de comando:
//   * yt-dlp  -> baixa vídeo/áudio de YouTube, TikTok, Instagram etc.
//   * ffmpeg  -> converte e comprime vídeo/áudio
// O Klipfy monta os argumentos, abre esses programas escondidos, e mostra o
// que eles escrevem na tela.
//
// Como a lógica está separada da tela, o MESMO código funciona na janela (modo GUI)
// e no modo "Vexa" sem janela (veja App.xaml.cs).
// =====================================================================================

// "using" = importa um namespace (um "pacote" de classes prontas do .NET).
// Sem o using você teria que escrever o nome completo, ex.: System.IO.Path.
using System.Diagnostics;               // Process, ProcessStartInfo: abrir programas externos
using System.IO;                        // Path, File, Directory, FileInfo, StreamReader: arquivos e pastas
using System.Linq;                      // .Where(), .Select(), .Distinct(), .FirstOrDefault(): consultas em listas
using System.Threading;                 // CancellationToken: cancelar operações
using System.Threading.Tasks;           // Task, async/await: trabalho assíncrono
using System.Collections.Generic;       // List<T>, IEnumerable<T>, Dictionary
using System.Text;                      // Encoding, StringBuilder
using System.Text.RegularExpressions;   // Regex: procurar padrões em texto

// "namespace Klipfy;" (file-scoped): tudo que está abaixo pertence ao namespace Klipfy.
// É o mesmo namespace dos outros arquivos, por isso eles enxergam estas classes.
namespace Klipfy;

// -------------------------------------------------------------------------------------
// RunRequest = "pedido de trabalho"
// -------------------------------------------------------------------------------------
// "record" é um tipo de dados imutável (depois de criado, não muda). Esta linha única já cria
// uma classe com 5 propriedades somente-leitura e um construtor.
// O "?" depois de string (string?) quer dizer "pode ser null" (o projeto usa <Nullable>enable).
//
//   Operation   -> o que fazer: "web" (fila de downloads; "tiktok" é sinônimo), "local", "update", "install", "uninstall"
//   Input       -> o link do vídeo OU o caminho do arquivo local
//   Format      -> o formato escolhido: "best", "1080", "mp3", "m4a", "mp4", "compact"
//   Destination -> onde salvar: "downloads", "desktop", "app", "custom"
//   CustomPath  -> a pasta, quando Destination == "custom"
//
// Tanto a janela quanto o modo Vex montam um RunRequest e entregam para Jobs.Execute.
record RunRequest(string Operation, string? Input, string? Format, string? Destination, string? CustomPath);

// Resultado de UM download. "enum" = uma lista fechada de opções com nome.
// Melhor que usar texto ("ok", "bloqueado"...): se errar uma letra, o compilador avisa.
//   Ok          -> baixou
//   Skipped     -> já estava no histórico (pulado)
//   Unavailable -> culpa do VÍDEO (removido, privado, bloqueado no país): esperar não resolve
//   Blocked     -> culpa do SEU IP (o YouTube desconfiou de robô): esperar resolve
//   Failed      -> qualquer outro erro
enum DlStatus { Ok, Skipped, Unavailable, Blocked, Failed }

// -------------------------------------------------------------------------------------
// Emitter = o "megafone" do motor
// -------------------------------------------------------------------------------------
/// <summary>Entrega mensagens "TIPO" + texto para a tela (LOG, STEP, OK, ERR, WARN, PROG, FOLDER, FILE, DONE).</summary>
// "class Emitter(Func<string, string, Task> sink)" usa construtor primário (C# 12):
// o parâmetro "sink" fica disponível dentro da classe inteira.
// Func<string, string, Task> = uma função que recebe (string, string) e devolve Task.
// Ou seja: quem cria o Emitter decide O QUE FAZER com cada mensagem.
//   - Na janela: escreve no log colorido.
//   - No modo Vex: escreve no console como "[TIPO] texto".
// O motor (Jobs) nunca sabe quem está ouvindo. Isso é desacoplamento.

// -------------------------------------------------------------------------------------
// LogFile = grava tudo que acontece num arquivo, um por dia.
// C:\Users\VOCÊ\AppData\Local\Klipfy\logs\klipfy-2026-12-08.log
// -------------------------------------------------------------------------------------
// -------------------------------------------------------------------------------------
// Settings = preferências que ficam salvas entre uma execução e outra.
// Cada uma é um arquivinho de texto em C:\Users\VOCÊ\AppData\Local\Klipfy
// (simples de ler, de apagar e de entender, e serve tanto para a janela quanto para o modo Vexa).
// -------------------------------------------------------------------------------------
static class Settings
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy");
    static string CookieFile => Path.Combine(Dir, "cookies-navegador.txt");

    // Navegadores que o yt-dlp sabe ler: "" (desligado), "firefox", "chrome", "edge", "brave", "opera".
    static readonly string[] Allowed = { "", "firefox", "chrome", "edge", "brave", "opera" };

    static string UiModeFile => Path.Combine(Dir, "modo-interface.txt");
    static string FolderFile => Path.Combine(Dir, "pasta-downloads.txt");
    static string UpdateFile => Path.Combine(Dir, "ultima-atualizacao.txt");

    static string Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; } catch { return ""; }
    }
    static void Write(string file, string value)
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(file, value); } catch { }
    }

    /// <summary>Qual interface abre: "user" (padrão, simples) ou "dev" (completa, com log cru).</summary>
    public static string UiMode
    {
        get => Read(UiModeFile) == "dev" ? "dev" : "user";
        set => Write(UiModeFile, value == "dev" ? "dev" : "user");
    }

    /// <summary>Pasta escolhida para os downloads no modo usuário. "" = Downloads do Windows.</summary>
    public static string DownloadFolder
    {
        get => Read(FolderFile);
        set => Write(FolderFile, value ?? "");
    }

    /// <summary>O yt-dlp já foi atualizado hoje? (mesmo arquivo que o modo dev usa)</summary>
    public static bool UpdatedToday => Read(UpdateFile) == DateTime.Now.ToString("yyyy-MM-dd");
    public static void MarkUpdatedToday() => Write(UpdateFile, DateTime.Now.ToString("yyyy-MM-dd"));

    /// <summary>Navegador usado como "plano B" quando o YouTube bloqueia. "" = desligado.</summary>
    public static string CookieBrowser
    {
        get
        {
            try
            {
                var v = File.Exists(CookieFile) ? File.ReadAllText(CookieFile).Trim().ToLowerInvariant() : "";
                return Allowed.Contains(v) ? v : "";   // valor estranho no arquivo = desligado
            }
            catch { return ""; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(CookieFile, Allowed.Contains(value) ? value : "");
            }
            catch { }
        }
    }
}

static class LogFile
{
    // "lock" precisa de um objeto qualquer para servir de "cadeado".
    // stdout e stderr do yt-dlp chegam AO MESMO TEMPO (Task.WhenAll no RunProcess);
    // sem o cadeado, duas threads escreveriam no arquivo juntas e embaralhariam as linhas (ou dariam erro).
    static readonly object _lock = new();

    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy", "logs");

    // Um arquivo por dia: fica fácil achar "o erro de ontem".
    public static string Today => Path.Combine(Dir, $"klipfy-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Write(string kind, string text)
    {
        // PROG = linhas de progresso ("45.3% of ..."). Um vídeo gera centenas delas e
        // não ajudam a achar erro nenhum. Então não vão para o arquivo.
        if (kind == "PROG") return;
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Today, $"[{DateTime.Now:HH:mm:ss}] [{kind}] {text}\r\n");
            }
        }
        catch { }   // se não conseguir gravar o log, o download NÃO pode parar por isso
    }

    // Apaga logs com mais de 14 dias, para a pasta não crescer para sempre.
    public static void Cleanup(int days = 14)
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in new DirectoryInfo(Dir).EnumerateFiles("klipfy-*.log"))
                if (f.LastWriteTime < DateTime.Now.AddDays(-days)) f.Delete();
        }
        catch { }
    }
}


class Emitter(Func<string, string, Task> sink)
{
    // "=>" aqui é um método de uma linha (expression-bodied).
    // Troca quebras de linha por espaço, porque cada mensagem precisa caber em UMA linha.
    // "kind" é o tipo da mensagem: LOG, STEP, OK, ERR, WARN, PROG, FOLDER ou DONE.
    public Task Send(string kind, string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ");
        LogFile.Write(kind, text);   // NOVO: toda mensagem também vai para o arquivo
        return sink(kind, text);
    }

    // Tap = "grampo": cria um Emitter NOVO que deixa alguém espiar cada mensagem
    // e depois entrega ela normalmente para o mesmo destino (janela ou console).
    // Chama "sink" direto, e não "Send": assim a mensagem não é gravada duas vezes no log
    // (o Send do Emitter novo já grava uma vez).
    public Emitter Tap(Action<string, string> spy) => new((k, t) =>
    {
        spy(k, t);
        return sink(k, t);
    });
}

// -------------------------------------------------------------------------------------
// Tools = "onde estão o yt-dlp e o ffmpeg?"
// -------------------------------------------------------------------------------------
// "static class" = não dá para criar objetos dela; só tem membros estáticos (usados direto: Tools.Find(...)).
static class Tools
{
    // Extensão dos executáveis: ".exe" no Windows, vazio em outros sistemas.
    // "readonly" = só pode receber valor aqui na declaração (ou no construtor).
    static readonly string Ext = OperatingSystem.IsWindows() ? ".exe" : "";

    /// <summary>Pasta onde o Klipfy.exe está (funciona também no .exe de arquivo único).</summary>
    // Environment.ProcessPath = caminho real do .exe em execução.
    // Usamos isso (e não só AppContext.BaseDirectory) porque, num .exe de arquivo único,
    // BaseDirectory aponta para uma pasta temporária de extração.
    // "??" = se o lado esquerdo for null, usa o direito.
    public static string AppDir =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    // Lista (em ordem de prioridade) de pastas onde procurar os programas.
    // "yield return" transforma o método num "gerador": devolve um item de cada vez, sob demanda,
    // sem montar uma lista inteira na memória.
    public static IEnumerable<string> SearchDirs()
    {
        // Modo portátil: yt-dlp.exe e ffmpeg.exe dentro de "tools" ao lado do programa
        // 1ª prioridade: pasta "tools" ao lado do Klipfy.exe
        yield return Path.Combine(AppDir, "tools");
        // 2ª prioridade: a própria pasta do Klipfy.exe
        yield return AppDir;

        // 3ª: todas as pastas da variável de ambiente PATH do Windows.
        // PATH é uma lista de pastas separadas por ";" onde o Windows procura programas.
        // StringSplitOptions.RemoveEmptyEntries descarta pedaços vazios.
        // Trim('"') tira aspas que algumas entradas do PATH têm.
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return d.Trim('"');

        // LOCALAPPDATA = C:\Users\VOCÊ\AppData\Local
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(local))
        {
            // O winget cria "atalhos" para programas instalados nesta pasta (Links).
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links");
            yield return Path.Combine(local, "Microsoft", "WindowsApps");   // onde o próprio winget.exe costuma ficar
        }
        // ProgramFiles = C:\Program Files
        var pf = Environment.GetEnvironmentVariable("ProgramFiles");
        if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "yt-dlp");
    }

    // Monta o valor de um PATH novo juntando só as pastas que existem, sem repetir.
    // Esse PATH é entregue aos processos filhos (veja RunProcess), assim o yt-dlp acha o ffmpeg.
    // Where(Directory.Exists) filtra; Distinct() remove duplicatas; string.Join une com ";".
    public static string BuildPath() => string.Join(Path.PathSeparator, SearchDirs().Where(Directory.Exists).Distinct());

    // Procura um programa pelo nome (ex.: "ffmpeg") e devolve o caminho completo, ou null se não achar.
    public static string? Find(string name)
    {
        // Passo 1: varre as pastas conhecidas, na ordem de prioridade.
        foreach (var dir in SearchDirs())
        {
            try
            {
                var f = Path.Combine(dir, name + Ext);   // ex.: C:\tools\ffmpeg.exe
                if (File.Exists(f)) return f;
            }
            catch { }   // pasta inválida / sem permissão: ignora e segue para a próxima
        }
        // Último recurso: pacotes instalados pelo winget
        // Passo 2: o winget guarda cada pacote numa subpasta de ...\WinGet\Packages.
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(local))
        {
            var pk = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(pk))
            {
                // Procura o arquivo em TODAS as subpastas (AllDirectories). Pode ser lento, por isso é o último recurso.
                try { return Directory.EnumerateFiles(pk, name + Ext, SearchOption.AllDirectories).FirstOrDefault(); }
                catch { }
            }
        }
        return null;   // não achou em lugar nenhum
    }
}

// -------------------------------------------------------------------------------------
// Jobs = todas as "tarefas" que o Klipfy sabe executar
// -------------------------------------------------------------------------------------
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
            case "local": return await Local(req, o, ct);                       // converter/comprimir arquivo do PC
            case "web": return await Web(req, o, ct);                           // baixar de YouTube etc.
            case "tiktok": return await Web(req, o, ct);                        // compatibilidade (Vexa): TikTok agora usa a mesma fila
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
    static async Task<bool> EnsureDeps(Emitter o, CancellationToken ct, bool force = false)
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

    // ------------------------------------------------------------------
    // Local = converter / comprimir / extrair áudio de um arquivo que já está no PC (usa ffmpeg)
    // ------------------------------------------------------------------
    static async Task<bool> Local(RunRequest req, Emitter o, CancellationToken ct)
    {
        // Limpa o texto digitado: tira espaços e aspas (quem usa "Copiar como caminho" no Windows cola com aspas).
        var input = (req.Input ?? "").Trim().Trim('"');
        // Validações no começo ("guard clauses"): se algo está errado, sai logo.
        if (input == "") { await o.Send("ERR", "Escolha o arquivo que quer converter."); return false; }
        if (!File.Exists(input)) { await o.Send("ERR", "Arquivo não encontrado!"); return false; }
        if (!await EnsureDeps(o, ct)) return false;

        var dest = ResolveDestination(req, input);                     // pasta onde salvar
        var baseName = Path.GetFileNameWithoutExtension(input);        // nome sem extensão: "video.mp4" -> "video"
        var ffmpeg = Tools.Find("ffmpeg")!;                            // "!" = "garanto que não é null" (EnsureDeps já checou)
        await o.Send("FOLDER", dest);                                  // a janela guarda a pasta para o botão "Abrir pasta"
        await o.Send("STEP", "Salvando em: " + dest);

        // switch expression: escolhe a extensão do arquivo de saída. "_" = qualquer outro caso (mp4 e compact).
        string ext = req.Format switch { "mp3" => ".mp3", "m4a" => ".m4a", _ => ".mp4" };
        // Nome final sem sobrescrever nada: "compactado_video.mp4" ou "convertido_video.mp4" (com número se já existir).
        var outFile = UniqueName(dest, req.Format == "compact" ? "compactado_" : "convertido_", baseName, ext);

        await o.Send("STEP", req.Format == "compact"
            ? "Comprimindo vídeo: " + Path.GetFileName(outFile)
            : "Convertendo: " + Path.GetFileName(outFile));

        // Argumentos do ffmpeg para cada formato. Cada texto é um item separado do array.
        // Opções comuns:
        //   -hide_banner  : não imprime o cabeçalho de versão do ffmpeg
        //   -y            : sobrescreve o arquivo de saída sem perguntar
        //   -i input      : arquivo de entrada
        string[] args = req.Format switch
        {
            // MP3: -vn = sem vídeo; -b:a 320k = áudio a 320 kbps (qualidade máxima do MP3)
            "mp3" => new[] { "-hide_banner", "-y", "-i", input, "-vn", "-b:a", "320k", outFile },
            // M4A: -c:a copy = copia o áudio SEM recodificar (rápido, sem perda).
            // Atenção: só funciona se o áudio original já for AAC; com outro codec o ffmpeg dá erro.
            "m4a" => new[] { "-hide_banner", "-y", "-i", input, "-vn", "-c:a", "copy", outFile },
            // COMPRIMIR vídeo:
            "compact" => new[] {
            "-hide_banner", "-y", "-i", input,
            // -vf scale=...: limita a resolução a no máx. 1920x1080 mantendo a proporção.
            //   min(1920,iw) -> nunca aumenta o vídeo (iw/ih = largura/altura originais)
            //   force_original_aspect_ratio=decrease -> encolhe sem distorcer
            //   force_divisible_by=2 -> largura/altura pares (o H.264 exige)
            "-vf", "scale=w='min(1920,iw)':h='min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
            // -c:v libx264 = codec H.264; -preset medium = equilíbrio velocidade x tamanho;
            // -crf 28 = qualidade (quanto MAIOR o número, menor o arquivo e pior a imagem; 18~23 é "bom", 28 é "comprimido");
            // -pix_fmt yuv420p = formato de cor compatível com qualquer player.
            "-c:v", "libx264", "-preset", "medium", "-crf", "28", "-pix_fmt", "yuv420p",
            // áudio em AAC 128 kbps; +faststart move os metadados para o início (vídeo começa a tocar antes de baixar tudo na web)
            "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", outFile
        },
            // CONVERTER para MP4 (caso padrão "_"): H.264 + AAC, crf 22 = boa qualidade, preset fast = mais rápido.
            _ => new[] {
            "-hide_banner", "-y", "-i", input,
            "-c:v", "libx264", "-preset", "fast", "-crf", "22",
            "-c:a", "aac", outFile
        }
        };

        // Roda o ffmpeg e espera terminar. code == 0 significa sucesso (convenção de todos os programas).
        int code = await RunProcess(ffmpeg, args, o, ct);

        // Avisa quem estiver ouvindo (janela ou Vex) qual arquivo foi gerado.
        if (code == 0 && File.Exists(outFile)) await o.Send("FILE", outFile);

        // Só no modo "comprimir": mostra quanto o arquivo diminuiu.
        if (code == 0 && req.Format == "compact" && File.Exists(outFile))
        {
            long original = new FileInfo(input).Length;     // tamanho em bytes antes
            long final = new FileInfo(outFile).Length;      // tamanho em bytes depois
            // Percentual de redução = (1 - depois/antes) * 100. O "original > 0" evita divisão por zero.
            double reduction = original > 0 ? (1.0 - (double)final / original) * 100.0 : 0;

            string originalText = FormatBytes(original);
            string finalText = FormatBytes(final);
            // Se "reduction" for negativo, o arquivo cresceu (acontece ao comprimir um vídeo já muito comprimido).
            // {reduction:F1} = formata com 1 casa decimal.
            string message = reduction >= 0
                ? $"Tamanho: {originalText} → {finalText}. Redução de {reduction:F1}%."
                : $"Tamanho: {originalText} → {finalText}. O arquivo aumentou {Math.Abs(reduction):F1}%.";

            await o.Send("STEP", message);
        }

        return await Finish(code, o);
    }

    // ADICIONE este método auxiliar dentro da classe Jobs.
    // (Comentário deixado pelo autor original; é uma sobra de quando o método foi colado no arquivo.)
    // Converte bytes em texto legível: 1536 -> "1.5 KB"; 5242880 -> "5 MB".
    static string FormatBytes(long bytes)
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
    static string[] FormatArgs(string? format) => format switch
    {
        "1080" => new[] { "-f", "bv*[height<=1080]+ba[ext=m4a]/bv*[height<=1080]+ba/best", "--merge-output-format", "mp4" },
        "mp3"  => new[] { "-x", "--audio-format", "mp3", "--audio-quality", "0" },
        "m4a"  => new[] { "-x", "--audio-format", "m4a" },
        _      => new[] { "-f", "bv*+ba[ext=m4a]/bv*+ba/best", "--merge-output-format", "mp4" },
    };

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
                                            string cookieBrowser = "")
    {
        // "%" no prefixo seria lido como campo do yt-dlp; o prefixo só tem números, mas por garantia:
        var template = Path.Combine(dest, namePrefix.Replace("%", "%%") + "%(title)s [%(id)s].%(ext)s");

        // --no-playlist: cada item da fila é UM vídeo (playlists já foram abertas em ExpandLinks).
        // --encoding utf-8: força o yt-dlp a escrever as mensagens em UTF-8. Sem isso, títulos com
        // acento ou símbolo ("Música", "＞") chegavam embaralhados e o caminho do arquivo não batia.
        var a = new List<string> { "--newline", "--windows-filenames", "--no-overwrites", "--no-playlist", "--encoding", "utf-8" };
        a.AddRange(PoliteArgs());
        // --embed-metadata: grava DENTRO do arquivo o título, a data e o LINK de origem (no campo "comment").
        // Assim, mesmo que o arquivo seja renomeado e perca o [ID] do nome, a futura biblioteca
        // consegue descobrir de onde ele veio lendo os metadados.
        a.Add("--embed-metadata");
        a.AddRange(FormatArgs(format));
        // Plano B: usa o login do navegador (cookies). Para o YouTube você vira "uma pessoa logada",
        // e não um programa anônimo. Só é usado na repescagem de vídeos bloqueados (veja Web).
        if (cookieBrowser != "") a.AddRange(new[] { "--cookies-from-browser", cookieBrowser });
        a.AddRange(new[] { "-o", template, "--", link });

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

        int code = await RunProcess(yt, a, spy, ct);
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
    static bool IsVideoFormat(string? format) => format is not ("mp3" or "m4a");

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
            int code = await RunProcess(ffmpeg, new[] {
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
            await RunProcess(yt, a, quiet, ct);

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
    // Web = A FILA. Aceita um ou vários links (um por linha), inclusive playlists.
    //   1. Lê os links, abre as playlists, tira repetidos.
    //   2. Baixa um por vez. Indisponível -> pula. Bloqueio -> guarda e PAUSA.
    //   3. No fim, repescagem: tenta de novo os bloqueados/falhos (uma vez).
    //   4. O que ainda falhar vai para falhas.txt (botão "Tentar os que falharam").
    //   5. Mostra o resumo.
    // ------------------------------------------------------------------
    static async Task<bool> Web(RunRequest req, Emitter o, CancellationToken ct)
    {
        // Separa por quebra de linha, espaço ou tab: aceita colar uma lista de qualquer jeito.
        var raw = (req.Input ?? "")
            .Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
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

        if (!await EnsureDeps(o, ct)) return false;
        var dest = ResolveDestination(req, null);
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

            var (st, file) = await DownloadOne(yt, q.Url, req.Format, folder, Prefix(q), o, ct, cookieBrowser);
            // Plano B para achar o arquivo: se o caminho lido do yt-dlp não existe no disco
            // (título com caracteres estranhos), procura pelo [ID] no nome, que é sempre simples.
            if (st == DlStatus.Ok && (file == null || !File.Exists(file)))
                file = FindById(folder, file);
            if (st == DlStatus.Ok && file != null && File.Exists(file))
            {
                if (plat == "TikTok" && IsVideoFormat(req.Format))
                    file = await ConvertToUniversal(ffmpeg, file, o, ct);
                await o.Send("FILE", file);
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
    static string? NormalizeUrl(string text)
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

    // ------------------------------------------------------------------
    // ReportNewFiles = depois de um download, avisa "FILE <caminho>" para cada arquivo novo na pasta.
    // Como o nome final tem título e id, em vez de adivinhar olhamos o que foi gravado desde "since".
    // Ignora arquivos temporários (.part, .ytdl...). Em playlists, emite um FILE por arquivo.
    // ------------------------------------------------------------------
    static async Task ReportNewFiles(string dest, DateTime since, Emitter o)
    {
        try
        {
            var limit = since.AddSeconds(-2);   // folga pequena por causa da precisão do relógio do disco
            var skip = new[] { ".part", ".ytdl", ".temp", ".tmp" };
            var files = new DirectoryInfo(dest).EnumerateFiles()
                .Where(f => f.LastWriteTimeUtc >= limit
                         && !skip.Contains(f.Extension.ToLowerInvariant())
                         && !f.Name.StartsWith("temp_tiktok_"))
                .OrderBy(f => f.Name);
            foreach (var f in files) await o.Send("FILE", f.FullName);
        }
        catch { /* se não der para listar, o download já aconteceu; só não avisamos os arquivos */ }
    }

    // ------------------------------------------------------------------
    // Finish = mensagem final padrão: sucesso (código 0) ou erro (qualquer outro código)
    // ------------------------------------------------------------------
    static async Task<bool> Finish(int code, Emitter o)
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
    static string ResolveDestination(RunRequest req, string? originalFile)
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
    static string UniqueName(string dir, string prefix, string name, string ext)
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
    static async Task<int> RunProcess(string file, IEnumerable<string> args, Emitter o, CancellationToken ct)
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
        foreach (var a in args) psi.ArgumentList.Add(a);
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