// =====================================================================================
// VexaBridge.cs  —  A PONTE ENTRE O VEXA E O KLIPFY ABERTO
// =====================================================================================
// O Vexa (outro programa) conversa com este Klipfy por um "named pipe": um canal local do
// Windows, só deste usuário, que NÃO passa pela rede. Cada conversa é:
//
//     Vexa  ->  uma linha JSON   {"acao":"baixar","links":"https://...","formato":"a:mp3:0"}
//     Klipfy ->  uma linha JSON  {"ok":true,"mensagem":"Comecei a baixar...","dados":{...}}
//
// Tudo que a ponte faz passa pelos MESMOS caminhos dos botões: RunAsync (fila com os cards),
// Biblioteca, player, Hub e Ajustes. Ou seja: o que o Vexa manda você VÊ acontecendo na janela.
//
// Fila do Vexa: o Klipfy roda uma tarefa por vez. Se o Vexa pedir algo com o Klipfy ocupado,
// o pedido espera aqui ("na_fila") e começa sozinho quando a tarefa atual terminar.
//
// Só existe na SUA edição (a pública do GitHub não abre a ponte: veja AppInfo.DevModeAllowed).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Klipfy;

static class VexaBridge
{
    /// <summary>Nome do canal. O Vexa usa o mesmo nome (VexaTools\KlipfyPonte.cs).</summary>
    public const string PipeName = "Klipfy.Vexa.v1";

    static UserWindow? _w;
    static CancellationTokenSource? _parar;

    static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,   // acentos saem legíveis
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // ================================================================== tarefas pedidas pelo Vexa
    sealed class TarefaVexa
    {
        public int Id;
        public string Tipo = "";                 // baixar, converter, motor
        public string Titulo = "";
        public RunRequest[] Pedidos = Array.Empty<RunRequest>();
        public string Estado = "na_fila";        // na_fila, rodando, concluido, com_problemas, falhou, cancelado
        public DateTime Criado = DateTime.Now;
        public DateTime? Fim;
        public int Total, Prontos, Pulados, Indisponiveis, NaoBaixados;
        public readonly List<string> Arquivos = new();
        public string Pasta = "", Erro = "";
        public bool CancelPedido;
    }

    static readonly List<TarefaVexa> _tarefas = new();
    static TarefaVexa? _rodando;
    static int _proximoId = 1;

    // ================================================================== ligar / desligar
    public static void Start(UserWindow w)
    {
        if (!AppInfo.DevModeAllowed || _w != null) return;   // edição pública: sem ponte
        _w = w;
        w.StateChanged += Pump;                              // terminou uma tarefa? começa a próxima da fila do Vexa
        _parar = new CancellationTokenSource();
        var ct = _parar.Token;
        _ = Task.Run(() => Escutar(ct));
        LogFile.Write("STEP", "Ponte do Vexa aberta (" + PipeName + ").");
    }

    public static void Stop()
    {
        try { _parar?.Cancel(); } catch { }
    }

    // ================================================================== o canal
    static async Task Escutar(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream servidor;
            try
            {
                // maxNumberOfServerInstances = 1: se outro Klipfy já abriu a ponte, este não abre (um "dono" só).
                // CurrentUserOnly: só programas do SEU usuário do Windows conseguem conectar.
                servidor = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                                                     PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (IOException)
            {
                LogFile.Write("WARN", "Outro Klipfy já está com a ponte do Vexa. Esta janela não recebe comandos do Vexa.");
                return;
            }

            await using (servidor)
            {
                try
                {
                    await servidor.WaitForConnectionAsync(ct);
                    var leitor = new StreamReader(servidor, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                    var escritor = new StreamWriter(servidor, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };

                    string? linha = await leitor.ReadLineAsync(ct);
                    string resposta = linha == null ? Resposta(false, "Pedido vazio.") : await Processar(linha);
                    await escritor.WriteLineAsync(resposta);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    LogFile.Write("WARN", "Ponte do Vexa: " + ex.Message);   // cliente desconectou no meio: segue esperando o próximo
                }
            }
        }
    }

    static async Task<string> Processar(string linha)
    {
        try
        {
            using var doc = JsonDocument.Parse(linha);
            var p = doc.RootElement;
            string acao = Txt(p, "acao").ToLowerInvariant();
            LogFile.Write("STEP", "Vexa pediu: " + acao);

            // "sondar" fala com o YouTube (demora): fica fora da thread da tela.
            if (acao == "sondar") return await Sondar(Txt(p, "links"));

            // Todo o resto mexe na janela/biblioteca: roda na thread da tela (Dispatcher).
            var w = _w!;
            return await w.Dispatcher.InvokeAsync(() => ProcessarNaTela(acao, p)).Task.Unwrap();
        }
        catch (JsonException) { return Resposta(false, "O pedido do Vexa não era um JSON válido."); }
        catch (Exception ex)
        {
            LogFile.Write("ERR", "Ponte do Vexa: " + ex);
            return Resposta(false, "O Klipfy deu erro ao fazer isso: " + ex.Message);
        }
    }

    // ================================================================== as ações
    static async Task<string> ProcessarNaTela(string acao, JsonElement p)
    {
        var w = _w!;
        switch (acao)
        {
            case "ping":
                return Resposta(true, "Klipfy v" + AppInfo.Version + " aberto.");

            case "status":
                return Status();

            case "baixar":
            {
                string links = Txt(p, "links");
                if (links.Trim() == "") return Resposta(false, "Faltou o link (ou o nome do vídeo para buscar).");
                string formato = Txt(p, "formato", "v:0:0:mp4");
                var (destino, pasta) = Destino(p, padraoDownload: true);
                var req = new RunRequest("web", links, formato, destino, pasta, Txt(p, "extra") is { Length: > 0 } x ? x : null);
                int n = links.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                return Enfileirar("baixar", n > 1 ? $"Baixando {n} links (Vexa)" : "Baixando (Vexa)", new[] { req });
            }

            case "converter":
            {
                var arquivos = Lista(p, "arquivos").Select(a => a.Trim().Trim('"')).Where(a => a != "").ToList();
                // Também aceita itens da Biblioteca por ID ou por nome
                foreach (var m in AcharVarios(p)) arquivos.Add(m.FullPath);
                arquivos = arquivos.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (arquivos.Count == 0) return Resposta(false, "Diga quais arquivos converter (caminho completo ou nome na Biblioteca).");
                var faltando = arquivos.Where(a => !File.Exists(a)).ToList();
                if (faltando.Count > 0) return Resposta(false, "Não achei estes arquivos: " + string.Join("; ", faltando));

                string formato = Txt(p, "formato", "mp4");
                if (formato is not ("mp4" or "compact" or "mp3" or "m4a")) formato = "mp4";
                var (destino, pasta) = Destino(p, padraoDownload: false);
                var pedidos = arquivos.Select(a => new RunRequest("local", a, formato, destino, pasta)).ToArray();
                string nome = formato switch { "compact" => "Comprimindo", "mp3" => "Extraindo MP3", "m4a" => "Extraindo M4A", _ => "Convertendo" };
                return Enfileirar("converter", $"{nome} {arquivos.Count} arquivo(s) (Vexa)", pedidos);
            }

            case "tentar_falhas":
            {
                string links = "";
                try { var f = DownloadEngine.FailedPath(); if (File.Exists(f)) links = File.ReadAllText(f); } catch { }
                int n = links.Split('\n').Count(l => l.Trim().Length > 0);
                if (n == 0) return Resposta(true, "Não tem nenhum download que falhou guardado.");
                var (destino, pasta) = DownloadPage.MyFolder();
                var req = new RunRequest("web", links, Txt(p, "formato", "v:0:0:mp4"), destino, pasta);
                return Enfileirar("baixar", $"Tentando de novo {n} que falharam (Vexa)", new[] { req });
            }

            case "cancelar":
            {
                int tirados = 0;
                if (Bool(p, "tudo") == true)
                    foreach (var t in _tarefas.Where(t => t.Estado == "na_fila")) { t.Estado = "cancelado"; t.Fim = DateTime.Now; tirados++; }
                if (_rodando != null) _rodando.CancelPedido = true;
                bool cancelou = w.CancelarVexa();
                if (!cancelou && tirados == 0) return Resposta(true, "Não tinha nada rodando no Klipfy.");
                return Resposta(true, (cancelou ? "Cancelei a tarefa atual." : "") +
                                      (tirados > 0 ? $" Tirei {tirados} pedido(s) da fila." : ""));
            }

            case "motor":
            {
                string o = Txt(p, "operacao", "update");
                if (o is not ("update" or "install")) o = "update";
                return Enfileirar("motor", o == "install" ? "Instalando o motor (Vexa)" : "Atualizando o motor (Vexa)",
                                  new[] { new RunRequest(o, null, null, null, null) });
            }

            // ---------------------------------------------------------- Biblioteca
            case "buscar_biblioteca":
            {
                var porId = Txt(p, "id") != "" ? Achar(p) : null;   // id exato (o Vexa usa para tocar o item certo)
                var lista = porId != null ? new List<MediaItem> { porId } : Buscar(Txt(p, "texto"), Txt(p, "tipo"), Bool(p, "nao_assistidos") == true);
                int limite = (int)(Num(p, "limite") ?? 10);
                return Resposta(true, Resumo(lista, limite, Txt(p, "texto")), new { itens = lista.Take(limite).Select(Ficha), total = lista.Count });
            }

            case "recentes":
            {
                var lista = Library.Items().Where(m => Tipo(m, Txt(p, "tipo"))).OrderByDescending(m => m.AddedAt).ToList();
                int limite = (int)(Num(p, "limite") ?? 10);
                return Resposta(true, Resumo(lista, limite, null, "Adicionados por último"), new { itens = lista.Take(limite).Select(Ficha) });
            }

            case "continuar_assistindo":
            {
                var lista = Library.Items().Where(m => !m.Watched && m.Position > 5).OrderByDescending(m => m.LastPlayed ?? DateTime.MinValue).ToList();
                int limite = (int)(Num(p, "limite") ?? 10);
                return Resposta(true, lista.Count == 0 ? "Não tem nada pela metade." : Resumo(lista, limite, null, "Pela metade"),
                                new { itens = lista.Take(limite).Select(Ficha) });
            }

            case "pastas_biblioteca":
            {
                var raizes = LibraryTree.Build(Library.Items(), Library.Db.Folders());
                var colecoes = raizes.Select(r => new
                {
                    nome = r.Name, caminho = r.FullPath, offline = r.Offline, conteudo = r.CountText(),
                    subpastas = r.Children.Values.OrderBy(c => c.Name, NaturalComparer.Instance).Select(c => new { nome = c.Name, conteudo = c.CountText() })
                }).ToList();
                string msg = colecoes.Count == 0 ? "A Biblioteca ainda não tem pastas."
                    : "Coleções: " + string.Join("; ", colecoes.Select(c => $"{c.nome} ({c.conteudo}{(c.offline ? ", offline" : "")})"));
                return Resposta(true, msg, new { colecoes, status = Library.Status, escaneando = Library.IsScanning });
            }

            case "adicionar_pasta":
            {
                string pasta = Txt(p, "pasta").Trim().Trim('"');
                if (!Directory.Exists(pasta)) return Resposta(false, "Essa pasta não existe: " + pasta);
                string? erro = Library.AddFolder(pasta);
                return erro == null ? Resposta(true, $"Adicionei \"{pasta}\" na Biblioteca. Estou lendo os vídeos e músicas dela.")
                                    : Resposta(false, erro);
            }

            case "progresso":
            {
                // O player do chat do Vexa avisa onde parou: o mesmo "continuar assistindo" do Klipfy e do Hub
                string id = Txt(p, "id");
                double pos = Num(p, "pos") ?? 0, dur = Num(p, "dur") ?? 0;
                if (id == "" || dur <= 0) return Resposta(false, "Faltou id/pos/dur.");
                Library.SavePosition(id, pos, dur);
                return Resposta(true, "ok");
            }

            case "reescanear":
                _ = Library.RescanAll();
                return Resposta(true, "Relendo todas as pastas da Biblioteca.");

            case "tocar":
            {
                var m = Achar(p);
                if (m == null) return Resposta(false, NaoAchei(p));
                return Resposta(true, w.TocarVexa(m, Bool(p, "do_inicio") == true), new { item = Ficha(m) });
            }

            case "player":
            {
                var player = Application.Current.Windows.OfType<PlayerWindow>().FirstOrDefault();
                if (player == null) return Resposta(false, "Nenhum vídeo está tocando no Klipfy agora.");
                return Resposta(true, player.ComandoVexa(Txt(p, "comando", "onde"), Num(p, "valor")));
            }

            case "abrir_pasta":
            {
                string alvo = Txt(p, "pasta");
                if (alvo == "")
                {
                    var m = Achar(p);
                    if (m != null && File.Exists(m.FullPath))
                    {
                        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{m.FullPath}\"");
                        return Resposta(true, $"Abri a pasta de \"{m.Title}\".");
                    }
                    alvo = w.SnapshotVexa().UltimaPasta;
                }
                if (!Directory.Exists(alvo)) return Resposta(false, "Não sei qual pasta abrir.");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{alvo}\"") { UseShellExecute = true });
                return Resposta(true, "Abri a pasta " + alvo);
            }

            case "marcar_assistido":
            {
                var m = Achar(p);
                if (m == null) return Resposta(false, NaoAchei(p));
                bool v = Bool(p, "assistido") ?? true;
                Library.SetWatched(m.Id, v);
                return Resposta(true, v ? $"Marquei \"{m.Title}\" como assistido." : $"Tirei \"{m.Title}\" dos assistidos.");
            }

            case "enviar_para_converter":
            {
                var itens = AcharVarios(p).Where(m => File.Exists(m.FullPath)).ToList();
                if (itens.Count == 0) return Resposta(false, NaoAchei(p));
                w.EnviarParaConverterVexa(itens.Select(m => m.FullPath).ToArray());
                w.MostrarVexa();
                return Resposta(true, $"Mandei {itens.Count} arquivo(s) para a página Converter. É só escolher o formato (ou me pedir para converter).");
            }

            // ---------------------------------------------------------- janela, Hub e ajustes
            case "abrir":
            {
                string pagina = Txt(p, "pagina", "download");
                if (!ToolRegistry.All.Any(t => t.Tag == pagina)) pagina = "download";
                w.MostrarVexa();
                w.Navigate(pagina);
                return Resposta(true, "Abri o Klipfy na página " + ToolRegistry.All.First(t => t.Tag == pagina).Label + ".");
            }

            case "hub":
            {
                bool? ligar = Bool(p, "ligar");
                if (ligar == true && !HubServer.IsRunning)
                {
                    if (!await HubServer.StartAsync()) return Resposta(false, "Não consegui ligar o Hub: " + HubServer.LastError);
                    Settings.HubEnabled = true;
                }
                else if (ligar == false && HubServer.IsRunning)
                {
                    await HubServer.StopAsync();
                    Settings.HubEnabled = false;
                    return Resposta(true, "Desliguei o Hub.");
                }
                if (!HubServer.IsRunning) return Resposta(true, "O Hub está desligado.", new { ligado = false });
                var enderecos = HubServer.Addresses();
                string cod = Settings.HubCode;
                return Resposta(true,
                    $"Hub ligado. Abra no celular ou na TV: {enderecos.FirstOrDefault() ?? "(sem rede)"}" +
                    (cod != "" ? $" — código de acesso {cod}." : ".") + (HubServer.Watching > 0 ? $" {HubServer.Watching} aparelho(s) assistindo agora." : ""),
                    new { ligado = true, porta = HubServer.Port, enderecos, codigo = cod, assistindo = HubServer.Watching });
            }

            case "configurar":
            {
                var feito = new List<string>();
                if (p.TryGetProperty("pasta_padrao", out var pp))
                {
                    string pasta = (pp.GetString() ?? "").Trim().Trim('"');
                    if (pasta != "" && !Directory.Exists(pasta)) { try { Directory.CreateDirectory(pasta); } catch { return Resposta(false, "Não consegui criar a pasta " + pasta); } }
                    Settings.DownloadFolder = pasta;
                    feito.Add(pasta == "" ? "downloads voltam para a pasta Downloads do Windows" : "downloads agora vão para " + pasta);
                }
                if (p.TryGetProperty("navegador_cookies", out var nc))
                {
                    Settings.CookieBrowser = (nc.GetString() ?? "").ToLowerInvariant();
                    feito.Add(Settings.CookieBrowser == "" ? "plano B de cookies desligado" : "plano B de cookies: " + Settings.CookieBrowser);
                }
                return feito.Count == 0 ? Resposta(false, "Diga o que configurar: pasta_padrao ou navegador_cookies.")
                                        : Resposta(true, "Pronto: " + string.Join("; ", feito) + ".");
            }

            case "historico":
            {
                var ult = _tarefas.AsEnumerable().Reverse().Take((int)(Num(p, "limite") ?? 8)).ToList();
                string msg = ult.Count == 0 ? "O Vexa ainda não pediu nada ao Klipfy nesta sessão."
                    : string.Join(" | ", ult.Select(t => $"#{t.Id} {t.Titulo}: {Legivel(t.Estado)}"));
                return Resposta(true, msg, new { tarefas = ult.Select(FichaTarefa) });
            }

            default:
                return Resposta(false, $"O Klipfy não conhece a ação \"{acao}\".");
        }
    }

    // ================================================================== fila do Vexa
    static string Enfileirar(string tipo, string titulo, RunRequest[] pedidos)
    {
        var t = new TarefaVexa { Id = _proximoId++, Tipo = tipo, Titulo = titulo, Pedidos = pedidos };
        _tarefas.Add(t);
        if (_tarefas.Count > 40) _tarefas.RemoveRange(0, _tarefas.Count - 40);

        bool vaiComecar = _rodando == null && _w!.IsFree && !_tarefas.Any(x => x.Estado == "na_fila" && x != t);
        Pump();
        int naFrente = _tarefas.Count(x => x.Estado is "na_fila" or "rodando" && x.Id < t.Id);
        string msg = vaiComecar || t.Estado == "rodando"
            ? $"Comecei: {titulo.Replace(" (Vexa)", "")}. Dá para acompanhar na fila do Klipfy."
            : $"O Klipfy está ocupado; seu pedido entrou na fila ({naFrente} na frente) e começa sozinho.";
        return Resposta(true, msg, new { tarefa = t.Id });
    }

    static void Pump()
    {
        var w = _w;
        if (w == null || _rodando != null || !w.IsFree) return;
        var prox = _tarefas.FirstOrDefault(t => t.Estado == "na_fila");
        if (prox != null) _ = Rodar(prox);
    }

    static async Task Rodar(TarefaVexa t)
    {
        var w = _w!;
        _rodando = t;
        t.Estado = "rodando";
        bool ok = false;
        try { ok = await w.RunAsync(t.Pedidos, t.Titulo); }
        catch (Exception ex) { t.Erro = ex.Message; }

        var s = w.SnapshotVexa();
        t.Total = s.Total; t.Prontos = s.Prontos; t.Pulados = s.Pulados; t.Indisponiveis = s.Indisponiveis; t.NaoBaixados = s.NaoBaixados;
        t.Pasta = s.UltimaPasta;
        if (t.Erro == "") t.Erro = s.UltimoErro;
        t.Estado = t.CancelPedido ? "cancelado"
                 : ok ? "concluido"
                 : t.Prontos + t.Pulados > 0 ? "com_problemas"
                 : "falhou";
        t.Fim = DateTime.Now;
        _rodando = null;

        // Começa a próxima depois que a janela terminar de se atualizar
        _ = w.Dispatcher.BeginInvoke(new Action(Pump), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Chamado pela janela (UserWindow.Handle) para cada mensagem do motor: guarda os arquivos da tarefa do Vexa.</summary>
    public static void Observar(string kind, string text)
    {
        var t = _rodando;
        if (t == null) return;
        if (kind == "FILE") AddArquivo(t, text);
        else if (kind == "RESULT")
        {
            var parts = text.Split('|', 3);
            if (parts.Length == 3 && parts[0] == "Ok" && parts[2] != "") AddArquivo(t, parts[2]);
        }
    }

    static void AddArquivo(TarefaVexa t, string caminho)
    {
        caminho = caminho.Trim();
        if (caminho != "" && !t.Arquivos.Contains(caminho, StringComparer.OrdinalIgnoreCase)) t.Arquivos.Add(caminho);
    }

    // ================================================================== status
    static string Status()
    {
        var s = _w!.SnapshotVexa();
        var partes = new List<string>();

        if (s.Atualizando) partes.Add("O Klipfy está atualizando o motor.");
        else if (s.Ocupado)
        {
            string oque = s.Tarefa == "convert" ? "Convertendo" : "Baixando";
            int feitos = s.Prontos + s.Pulados + s.Indisponiveis + s.NaoBaixados;
            string atual = s.Atual is { Length: > 0 } a ? $" \"{a}\"" : "";
            string pct = s.AtualPct > 0 ? $" ({s.AtualPct:0}%" + (s.AtualVelocidade is { Length: > 0 } v ? $", {v}" : "") + ")" : "";
            partes.Add(s.Total > 1 ? $"{oque} {Math.Min(feitos + 1, s.Total)} de {s.Total}:{atual}{pct}." : $"{oque}{atual}{pct}.");
            if (s.Prontos > 0) partes.Add($"{s.Prontos} pronto(s).");
            if (s.Aviso.StartsWith("⏸")) partes.Add("Em pausa anti-bloqueio: " + s.Aviso.TrimStart('⏸', ' '));
        }
        else partes.Add("O Klipfy está livre.");

        int naFila = _tarefas.Count(t => t.Estado == "na_fila");
        if (naFila > 0) partes.Add($"{naFila} pedido(s) do Vexa esperando na fila.");
        var ultima = _tarefas.LastOrDefault(t => t.Fim != null);
        if (!s.Ocupado && ultima != null && (DateTime.Now - ultima.Fim!.Value).TotalMinutes < 30)
            partes.Add($"Última: {ultima.Titulo.Replace(" (Vexa)", "")} — {Legivel(ultima.Estado)} ({ResumoContagem(ultima)}).");
        if (s.FalhasSalvas > 0) partes.Add($"{s.FalhasSalvas} link(s) que falharam guardados para tentar de novo.");

        var player = Application.Current.Windows.OfType<PlayerWindow>().FirstOrDefault();
        if (player != null) partes.Add($"Tocando no player: \"{player.TituloVexa}\".");

        return Resposta(true, string.Join(" ", partes), new
        {
            versao = AppInfo.Version,
            fila = s,
            tarefas = _tarefas.AsEnumerable().Reverse().Take(10).Select(FichaTarefa),
            hub = new { ligado = HubServer.IsRunning, enderecos = HubServer.IsRunning ? HubServer.Addresses() : new List<string>() },
            biblioteca = new { itens = Library.IsStarted ? Library.Items().Count : 0, escaneando = Library.IsScanning, status = Library.Status },
            player = player?.TituloVexa
        });
    }

    static object FichaTarefa(TarefaVexa t) => new
    {
        id = t.Id, tipo = t.Tipo, titulo = t.Titulo, estado = t.Estado,
        total = t.Total, prontos = t.Prontos, pulados = t.Pulados, indisponiveis = t.Indisponiveis, naoBaixados = t.NaoBaixados,
        arquivos = t.Arquivos, pasta = t.Pasta, erro = t.Erro, criado = t.Criado, fim = t.Fim
    };

    static string Legivel(string estado) => estado switch
    {
        "na_fila" => "na fila", "rodando" => "rodando", "concluido" => "concluída",
        "com_problemas" => "terminou com problemas", "cancelado" => "cancelada", _ => "falhou"
    };

    static string ResumoContagem(TarefaVexa t)
    {
        var x = new List<string>();
        if (t.Prontos > 0) x.Add($"{t.Prontos} pronto(s)");
        if (t.Pulados > 0) x.Add($"{t.Pulados} já existia(m)");
        if (t.Indisponiveis > 0) x.Add($"{t.Indisponiveis} indisponível(is)");
        if (t.NaoBaixados > 0) x.Add($"{t.NaoBaixados} não baixado(s)");
        return x.Count == 0 ? (t.Erro != "" ? t.Erro : "sem detalhes") : string.Join(", ", x);
    }

    // ================================================================== Biblioteca: busca
    static string SemAcento(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    static bool Tipo(MediaItem m, string tipo) => tipo switch
    {
        "video" => m.Kind == "video",
        "audio" or "musica" => m.Kind == "audio",
        _ => true
    };

    /// <summary>Procura pelo título, pela pasta e pela plataforma. Mais palavras batendo = mais acima.</summary>
    static List<MediaItem> Buscar(string texto, string tipo, bool soNaoAssistidos)
    {
        var palavras = SemAcento(texto).Split(new[] { ' ', '-', '_', '.', ',' }, StringSplitOptions.RemoveEmptyEntries)
                                       .Where(w => w.Length > 1).ToArray();
        var resultado = new List<(MediaItem m, int pontos)>();
        foreach (var m in Library.Items())
        {
            if (!Tipo(m, tipo) || (soNaoAssistidos && m.Watched)) continue;
            if (palavras.Length == 0) { resultado.Add((m, 0)); continue; }
            string titulo = SemAcento(m.Title);
            string resto = SemAcento(m.RelPath + " " + m.Platform + " " + m.Id);
            int pontos = 0;
            foreach (var w in palavras)
            {
                if (titulo.Contains(w)) pontos += 3;
                else if (resto.Contains(w)) pontos += 1;
            }
            if (pontos == 0) continue;
            if (titulo.Contains(string.Join(' ', palavras))) pontos += 5;   // a frase inteira no título
            if (m.Online) pontos += 1;
            resultado.Add((m, pontos));
        }
        return resultado.OrderByDescending(r => r.pontos).ThenByDescending(r => r.m.AddedAt).Select(r => r.m).ToList();
    }

    static MediaItem? Achar(JsonElement p)
    {
        string id = Txt(p, "id");
        if (id != "" && Library.IsStarted)
        {
            var m = Library.Db.ById(id);
            if (m != null) return Library.Items().FirstOrDefault(x => x.Id == m.Id) ?? m;
        }
        string texto = Txt(p, "texto");
        return texto == "" ? null : Buscar(texto, Txt(p, "tipo"), false).FirstOrDefault();
    }

    static List<MediaItem> AcharVarios(JsonElement p)
    {
        var lista = new List<MediaItem>();
        var todos = Library.IsStarted ? Library.Items() : new List<MediaItem>();
        foreach (var id in Lista(p, "ids"))
        {
            var m = todos.FirstOrDefault(x => x.Id == id.Trim());
            if (m != null) lista.Add(m);
        }
        if (lista.Count == 0 && (Txt(p, "id") != "" || Txt(p, "texto") != ""))
        {
            var m = Achar(p);
            if (m != null) lista.Add(m);
        }
        return lista;
    }

    static string NaoAchei(JsonElement p) =>
        $"Não achei \"{(Txt(p, "texto") is { Length: > 0 } t ? t : Txt(p, "id"))}\" na Biblioteca do Klipfy.";

    static object Ficha(MediaItem m) => new
    {
        id = m.Id, titulo = m.Title, tipo = m.Kind, plataforma = m.Platform,
        duracao = m.Duration > 0 ? LibraryPage.FormatTime(m.Duration) : "",
        caminho = m.FullPath, online = m.Online, assistido = m.Watched,
        parouEm = m.Position > 5 && !m.Watched ? LibraryPage.FormatTime(m.Position) : "",
        posicaoSeg = m.Watched ? 0 : Math.Round(m.Position, 1),       // para o player do chat do Vexa continuar de onde parou
        duracaoSeg = Math.Round(m.Duration, 1),
        ext = m.Ext,
        miniatura = File.Exists(m.ThumbPath) ? m.ThumbPath : ""
    };

    static string Resumo(List<MediaItem> lista, int limite, string? busca, string titulo = "Achei")
    {
        if (lista.Count == 0) return busca is { Length: > 0 } ? $"Não achei nada com \"{busca}\" na Biblioteca." : "A Biblioteca está vazia.";
        var linhas = lista.Take(limite).Select((m, i) =>
            $"{i + 1}. {m.Title}" + (m.Duration > 0 ? $" ({LibraryPage.FormatTime(m.Duration)})" : "") +
            (m.Platform != "Local" ? $" [{m.Platform}]" : "") + (m.Online ? "" : " [offline]") + $" id={m.Id}");
        return $"{titulo}: {lista.Count} item(ns)" + (lista.Count > limite ? $", mostrando {limite}" : "") + ". " + string.Join(" | ", linhas);
    }

    // ================================================================== sondar um link
    static async Task<string> Sondar(string link)
    {
        if (link.Trim() == "") return Resposta(false, "Faltou o link.");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var r = await DownloadEngine.ProbeAsync(link.Trim(), cts.Token);
        if (r == null) return Resposta(false, "Não consegui ler esse link (vídeo privado, removido ou o motor não está pronto).");
        string qualidades = r.Video.Count == 0 ? "só áudio"
            : string.Join(", ", r.Video.Select(v => v.Label + (v.ApproxBytes is long b ? $" (~{Jobs.FormatBytes(b)})" : "")));
        string dur = r.Duration is double d ? LibraryPage.FormatTime(d) : "?";
        return Resposta(true, $"\"{r.Title}\"" + (r.Uploader != null ? $" de {r.Uploader}" : "") + $", {dur}. Qualidades: {qualidades}.", r);
    }

    // ================================================================== utilidades
    static (string destino, string pasta) Destino(JsonElement p, bool padraoDownload)
    {
        string pasta = Txt(p, "pasta").Trim().Trim('"');
        if (pasta != "") return ("custom", pasta);
        string d = Txt(p, "destino");
        if (d is "desktop" or "app" or "downloads") return (d, "");
        // Sem destino: downloads vão para a pasta escolhida no Klipfy; conversões ficam ao lado do arquivo original.
        return padraoDownload ? DownloadPage.MyFolder() : ("app", "");
    }

    static string Txt(JsonElement p, string nome, string padrao = "") =>
        p.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? padrao)
        : p.TryGetProperty(nome, out v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText()
        : padrao;

    static bool? Bool(JsonElement p, string nome) =>
        p.TryGetProperty(nome, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => v.GetString()?.ToLowerInvariant() is "true" or "sim" or "1" ? true
                                      : v.GetString()?.ToLowerInvariant() is "false" or "nao" or "não" or "0" ? false : null,
                _ => null
            }
            : null;

    static double? Num(JsonElement p, string nome)
    {
        if (!p.TryGetProperty(nome, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    /// <summary>Aceita lista JSON ["a","b"] ou texto com um item por linha / separado por ";".</summary>
    static List<string> Lista(JsonElement p, string nome)
    {
        if (!p.TryGetProperty(nome, out var v)) return new();
        if (v.ValueKind == JsonValueKind.Array)
            return v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString() ?? "").Where(s => s != "").ToList();
        if (v.ValueKind == JsonValueKind.String)
            return (v.GetString() ?? "").Split(new[] { '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s != "").ToList();
        return new();
    }

    static string Resposta(bool ok, string mensagem, object? dados = null) =>
        JsonSerializer.Serialize(new { ok, mensagem, dados }, Json);
}
