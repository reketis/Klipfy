// =====================================================================================
// MainWindow.xaml.cs  —  A LÓGICA DA JANELA PRINCIPAL
// =====================================================================================
// Este arquivo NÃO baixa nem converte nada. Ele só:
//   - monta as abas (Baixar / Converter / Ferramentas) e as opções de formato
//   - lê o que você escolheu na tela (link, formato, destino)
//   - cria um RunRequest e entrega para Jobs.Execute (Core/Jobs.cs)
//   - recebe as mensagens do motor (Emitter) e pinta o log, a barra de progresso e os botões
//
// O desenho da tela (botões, caixas, cores) está em MainWindow.xaml. As duas metades formam
// uma só classe (partial class). Os nomes x:Name do XAML (TxtInput, BtnGo, Pb...) viram
// variáveis aqui dentro automaticamente.
// =====================================================================================

using System.Collections.Generic;
using System.Diagnostics;               // Process.Start: abrir o Explorer
using System.IO;                        // Directory.Exists
using System.Linq;                      // OfType, FirstOrDefault, Select, First
using System.Text.RegularExpressions;   // Regex para achar o "45.3%" na linha de progresso
using System.Threading;                 // CancellationTokenSource
using System.Threading.Tasks;
using System.Windows;                   // Window, Visibility, MessageBox, Thickness...
using System.Windows.Controls;          // Button, RadioButton, TextBlock, StackPanel...
using System.Windows.Documents;         // Paragraph, Run, Block (texto formatado do log)
using System.Windows.Input;             // Key, KeyEventArgs
using System.Windows.Media;             // Brush, VisualTreeHelper
using Microsoft.Win32;                  // OpenFileDialog, OpenFolderDialog (janelas do Explorer)

namespace Klipfy;

public partial class MainWindow : Window
{
    // Dois records pequenos que descrevem o conteúdo de cada aba.
    //   Fmt    = uma opção de formato:  Key (valor interno), Title (o que aparece), Sub (texto cinza embaixo)
    //   TabCfg = configuração de uma aba: Op (operação do motor), Title, Hint (dica), Label (rótulo do campo), Formats
    record Fmt(string Key, string Title, string Sub);
    record TabCfg(string Op, string Title, string Hint, string Label, Fmt[] Formats);

    // Dicionário que mapeia o nome da aba -> sua configuração.
    // É assim que o programa é "guiado por dados": para criar uma aba nova de download, basta
    // acrescentar um item aqui (e um botão de aba no XAML), sem escrever código de tela novo.
    // "new()" abreviado funciona porque o tipo já foi declarado à esquerda (C# 9).
    static readonly Dictionary<string, TabCfg> Tabs = new()
    {
        ["web"] = new("web", "Baixar da internet",
            "Cole um ou vários links (um por linha): YouTube, TikTok, Instagram, X, Facebook, playlists... Cada plataforma vai para a sua subpasta. Ctrl+Enter inicia.",
            "LINKS (UM POR LINHA)",
            new[] {
                // A Key ("best", "1080", "mp3", "m4a") é exatamente o que o DownloadEngine (FormatArgs) espera.
                new Fmt("best", "Vídeo MP4 – Melhor qualidade", "com som AAC"),
                new Fmt("1080", "Vídeo MP4 – 1080p Full HD", "com som AAC"),
                new Fmt("mp3", "Áudio MP3", "melhor qualidade"),
                new Fmt("m4a", "Áudio M4A", "")
            }),
        ["local"] = new("local", "Converter e comprimir arquivos do meu PC",
            "Escolha um arquivo e converta ou comprima o vídeo para reduzir o espaço ocupado.",
            "ARQUIVO",
            new[] {
            new Fmt("mp4", "Converter para MP4 (H.264)", "universal"),
            new Fmt("compact", "Comprimir vídeo (MP4)", "Reduzir tamanho • Até 1080p"),
            new Fmt("mp3", "Extrair áudio MP3", "320 kbps"),
            new Fmt("m4a", "Extrair áudio M4A", "sem reencodar")
        }),
    };

    // ---- Estado da janela (a "memória" dela) ----
    string _tab = "web";                // aba atual
    bool _ready;                        // true depois que a janela terminou de carregar (evita eventos cedo demais)
    bool _busy;                         // true enquanto uma tarefa está rodando (impede clicar duas vezes)
    string _lastFolder = "";            // última pasta de destino, usada pelo botão "Abrir pasta"
    CancellationTokenSource? _cts;      // o "botão de cancelar" da tarefa em andamento (null se nada roda)

    bool _full;                         // está em tela cheia?
    WindowState _prevState;             // estado anterior (Normal/Maximizada) para voltar do F11

    // Construtor da janela.
    public MainWindow()
    {
        // InitializeComponent() lê o MainWindow.xaml e cria todos os controles na tela.
        // SEM esta linha a janela abre vazia.
        InitializeComponent();
    }

    // Atalho para buscar uma cor (Brush) nos recursos definidos no App.xaml pelo nome. Ex.: B("GreenBrush").
    // "FindResource" procura o recurso subindo da janela até o Application.
    Brush B(string key) => (Brush)FindResource(key);

    // ---------------------------------------------------------------- início
    // Evento Loaded: dispara quando a janela terminou de carregar (ligado no XAML: Loaded="Window_Loaded").
    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _ready = true;
        // marca a primeira aba
        // Procura o botão de aba com Tag "web" e marca. Isso dispara Tab_Checked -> SetTab("web"),
        // que preenche título, dica e formatos.
        foreach (var rb in FindTabs()) if ((string)rb.Tag == "web") rb.IsChecked = true;
        // Verifica se yt-dlp e ffmpeg existem e atualiza os selos ✓/✗ no topo.
        await RefreshDeps();
        // Marca o navegador do "plano B" que está salvo.
        var cb = Settings.CookieBrowser;
        foreach (var rb in PnlCookies.Children.OfType<RadioButton>())
            rb.IsChecked = (string)rb.Tag == cb;
        LogFile.Cleanup();            // NOVO: limpa logs velhos
        await AutoUpdateIfNeeded();   // NOVO: atualiza o yt-dlp se ainda não atualizou hoje
    }

    // Caminha por TODA a árvore visual da janela procurando RadioButtons do grupo "tabs".
    // (Poderia ser mais simples dando x:Name a cada aba no XAML; isto é um ponto de refatoração.)
    IEnumerable<RadioButton> FindTabs()
    {
        var list = new List<RadioButton>();
        // Função local RECURSIVA: visita os filhos de d, e os filhos dos filhos, até o fim.
        void Walk(DependencyObject d)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                var c = VisualTreeHelper.GetChild(d, i);
                // "c is RadioButton rb" = teste de tipo + conversão numa linha (pattern matching).
                if (c is RadioButton rb && rb.GroupName == "tabs") list.Add(rb);
                Walk(c);
            }
        }
        Walk(this);
        return list;
    }

    // Evento Checked das abas: dispara quando você clica numa aba.
    void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        // O nome da aba está guardado na propriedade Tag do botão (definida no XAML).
        SetTab((string)((RadioButton)sender).Tag);
    }

    // Reconfigura a tela inteira para a aba escolhida.
    void SetTab(string t)
    {
        _tab = t;
        bool tools = t == "tools";
        // A aba "Ferramentas" mostra um painel diferente: esconde um e mostra o outro.
        // Visibility.Collapsed = invisível E sem ocupar espaço (Hidden ocuparia).
        MainPane.Visibility = tools ? Visibility.Collapsed : Visibility.Visible;
        ToolsPane.Visibility = tools ? Visibility.Visible : Visibility.Collapsed;
        CookiePane.Visibility = ToolsPane.Visibility;
        if (tools) return;

        // Pega a configuração da aba e escreve nos controles.
        var c = Tabs[t];
        TitleText.Text = c.Title;
        HintText.Text = c.Hint;
        InLabel.Text = c.Label;
        TxtInput.Text = "";   // limpa o campo ao trocar de aba
        // Só a aba "web" aceita várias linhas (a fila). Nas outras, Enter inicia direto.
        bool multi = t == "web";
        TxtInput.AcceptsReturn = multi;
        TxtInput.MinHeight = multi ? 90 : 0;
        RefreshRetry();
        // O botão "Procurar…" só faz sentido na aba de arquivos locais.
        BtnBrowse.Visibility = t == "local" ? Visibility.Visible : Visibility.Collapsed;
        // O texto da opção de destino "app" muda conforme a aba (é o mesmo botão com texto diferente).
        RdApp.Content = t == "local"
            ? "Pasta Downloads ao lado do arquivo"
            : "Pasta Downloads ao lado do programa";

        // Recria os cartões de formato do zero, desta vez no código (não no XAML),
        // porque a lista muda de aba para aba.
        PnlFormats.Children.Clear();
        for (int i = 0; i < c.Formats.Length; i++)
        {
            var f = c.Formats[i];
            var sp = new StackPanel();                                  // empilha título + subtítulo
            sp.Children.Add(new TextBlock { Text = f.Title });
            if (f.Sub != "")
                sp.Children.Add(new TextBlock { Text = f.Sub, FontSize = 12, Foreground = B("MutedBrush") });
            PnlFormats.Children.Add(new RadioButton
            {
                Style = (Style)FindResource("Card"),   // usa o estilo "Card" do App.xaml
                GroupName = "fmt",                     // mesmo grupo = só um pode ficar marcado
                Tag = f.Key,                           // guarda a chave do formato ("mp3", "best"...) para ler depois
                IsChecked = i == 0,                    // o primeiro vem marcado por padrão
                Content = sp
            });
        }
    }

    // Verifica yt-dlp e ffmpeg e atualiza os selos do cabeçalho.
    async Task RefreshDeps()
    {
        // Task.Run joga a busca em disco para outra thread, assim a janela não congela enquanto procura.
        // O resultado é uma tupla (bool, bool) que já "desmontamos" em (yt, ff).
        var (yt, ff) = await Task.Run(() => (Tools.Find("yt-dlp") != null, Tools.Find("ffmpeg") != null));
        TxtYt.Text = "yt-dlp " + (yt ? "✓" : "✗");
        TxtYt.Foreground = yt ? B("GreenBrush") : B("RedBrush");   // verde se achou, vermelho se não
        TxtFf.Text = "ffmpeg " + (ff ? "✓" : "✗");
        TxtFf.Foreground = ff ? B("GreenBrush") : B("RedBrush");
        // O botão "Instalar" do topo só aparece se faltar alguma coisa.
        BtnInstall.Visibility = (yt && ff) ? Visibility.Collapsed : Visibility.Visible;
    }
    // Atualiza o yt-dlp no máximo UMA vez por dia, ao abrir o programa.
    // Guarda a data da última atualização num arquivinho de texto.
    async Task AutoUpdateIfNeeded()
    {
        // Sem yt-dlp não há o que atualizar (o botão Instalar cuida disso).
        if (Tools.Find("yt-dlp") == null) return;

        var file = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Klipfy", "ultima-atualizacao.txt");
        var today = DateTime.Now.ToString("yyyy-MM-dd");

        // Já atualizou hoje? Então não faz nada.
        try
        {
            if (File.Exists(file) && File.ReadAllText(file).Trim() == today) return;
        }
        catch { }

        // Usa o MESMO caminho do botão "Atualizar" da aba Ferramentas.
        bool ok = await RunAsync(new RunRequest("update", null, null, null, null));
        if (!ok) return;   // falhou: NÃO grava a data, assim tenta de novo na próxima vez que abrir

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, today);
        }
        catch { }
    }

    // ---------------------------------------------------------------- escolher arquivo / pasta (janelas do Explorer)
    // Clique em "Procurar…": abre a janela padrão do Windows para escolher um arquivo.
    void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Escolha o arquivo para converter",
            // Formato do Filter: "Descrição|padrões|Descrição|padrões". Os padrões vão separados por ";".
            Filter = "Vídeo e áudio|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.flv;*.wmv;*.m4v;*.ts;*.mp3;*.m4a;*.wav;*.aac;*.ogg;*.flac;*.opus|Todos os arquivos|*.*"
        };
        // ShowDialog devolve true se o usuário clicou em Abrir. (this) faz a janela ficar presa à principal.
        if (dlg.ShowDialog(this) == true) TxtInput.Text = dlg.FileName;
    }

    // Abre a janela de escolher pasta. Devolve true se escolheu.
    bool PickFolder()
    {
        var dlg = new OpenFolderDialog { Title = "Escolha a pasta de destino" };
        // Se já havia uma pasta digitada e ela existe, começa a navegação por ela.
        if (Directory.Exists(TxtCustom.Text)) dlg.InitialDirectory = TxtCustom.Text;
        if (dlg.ShowDialog(this) == true)
        {
            TxtCustom.Text = dlg.FolderName;
            return true;
        }
        return false;
    }

    // Método de uma linha (=>) que só repassa o clique para PickFolder.
    void BtnPickFolder_Click(object sender, RoutedEventArgs e) => PickFolder();

    // Clique em qualquer opção de destino (Downloads / Área de Trabalho / ao lado do programa / Outra pasta).
    void Dest_Click(object sender, RoutedEventArgs e)
    {
        bool custom = RdCustom.IsChecked == true;
        // Mostra a caixa de texto da pasta personalizada só quando "Outra pasta…" está marcada.
        PnlCustom.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        // ao clicar em "Outra pasta…" já abre a janela do Explorer
        // ReferenceEquals(sender, RdCustom): só abre a janela se o clique foi EXATAMENTE nesse botão.
        if (custom && ReferenceEquals(sender, RdCustom)) PickFolder();
    }
    

    // Descobre qual formato está marcado: procura entre os RadioButtons criados em SetTab aquele com IsChecked e lê sua Tag.
    // "?." = só continua se não for null; "as string" = converte para string (ou null se não der); "?? """ = vazio se for null.
    string SelectedFormat() =>
        (PnlFormats.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string) ?? "";

    // Traduz o radio de destino marcado para o texto que o motor entende (ResolveDestination em Core/Jobs.cs).
    string SelectedDest() =>
        RdDesktop.IsChecked == true ? "desktop" :
        RdApp.IsChecked == true ? "app" :
        RdCustom.IsChecked == true ? "custom" : "downloads";

    // ---------------------------------------------------------------- executar
    // Clique em "Iniciar".
    async void BtnGo_Click(object sender, RoutedEventArgs e)
    {
        var dest = SelectedDest();
        // Escolheu "Outra pasta…" mas não definiu qual? Abre o seletor; se cancelar, aborta.
        if (dest == "custom" && string.IsNullOrWhiteSpace(TxtCustom.Text))
        {
            if (!PickFolder()) return;
        }
        // Aqui nasce o RunRequest: junta TUDO o que a tela sabe e entrega ao "RunAsync".
        // Operação = Tabs[_tab].Op ("web" ou "local").
        await RunAsync(new RunRequest(Tabs[_tab].Op, TxtInput.Text, SelectedFormat(), dest, TxtCustom.Text));
    }

    // Enter dentro da caixa: nas abas de uma linha, inicia. Na aba "web" (várias linhas),
    // Enter pula linha e Ctrl+Enter inicia.
    // É PreviewKeyDown (no XAML): roda ANTES da caixa de texto inserir a quebra de linha.
    void TxtInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !BtnGo.IsEnabled) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (!TxtInput.AcceptsReturn || ctrl)
        {
            e.Handled = true;   // não deixa a caixa inserir a quebra de linha
            BtnGo_Click(sender, e);
        }
    }

    // Mostra o botão "Tentar os que falharam" se existir falhas.txt com links (só na aba web).
    void RefreshRetry()
    {
        int n = 0;
        try
        {
            var path = DownloadEngine.FailedPath();
            if (File.Exists(path)) n = File.ReadAllLines(path).Count(l => l.Trim().Length > 0);
        }
        catch { }
        BtnRetry.Content = $"↻  Tentar os que falharam ({n})";
        BtnRetry.Visibility = (n > 0 && _tab == "web") ? Visibility.Visible : Visibility.Collapsed;
    }

    // Clique num navegador do "plano B": salva na hora (Tag "" = desligado).
    void Cookie_Click(object sender, RoutedEventArgs e)
    {
        var browser = (string)((RadioButton)sender).Tag;
        Settings.CookieBrowser = browser;
        LogCard.Visibility = Visibility.Visible;
        Log("GreenBrush", browser == ""
            ? "✔ Plano B desligado: a repescagem não usa cookies."
            : $"✔ Plano B: a repescagem de vídeos bloqueados vai usar os cookies do {browser}.");
    }

    // Coloca os links que falharam na caixa e inicia a fila com eles.
    void BtnRetry_Click(object sender, RoutedEventArgs e)
    {
        try { TxtInput.Text = File.ReadAllText(DownloadEngine.FailedPath()); }
        catch { RefreshRetry(); return; }
        BtnGo_Click(sender, e);
    }

    // Botão "Instalar" do cabeçalho: pedido sem link/formato, só a operação "install".
    async void BtnInstall_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(new RunRequest("install", null, null, null, null));

    // Botões da aba Ferramentas (Atualizar / Instalar / Desinstalar). A operação vem da Tag do botão.
    async void Tool_Click(object sender, RoutedEventArgs e)
    {
        var op = (string)((Button)sender).Tag;
        // Desinstalar pede confirmação (Sim/Não). Se não for "Yes", sai sem fazer nada.
        if (op == "uninstall" &&
            MessageBox.Show(this, "Remover yt-dlp e FFmpeg?", "Klipfy", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        await RunAsync(new RunRequest(op, null, null, null, null));
    }

    // Troca para o modo usuário (só quando nada está rodando, senão fechar a janela cancelaria o download).
    void BtnUserMode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) { MessageBox.Show(this, "Espere a tarefa atual terminar (ou cancele) para trocar de modo.", "Klipfy"); return; }
        App.SwitchMode("user", this);
    }

    // Botão Cancelar: "?." só chama Cancel se _cts não for null. Isso aciona o ct.Register em RunProcess, que mata o processo.
    void BtnCancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // Botão "Abrir pasta": abre o Explorer do Windows na pasta onde o arquivo foi salvo.
    void BtnOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_lastFolder))
            // As aspas em volta do caminho protegem pastas com espaço no nome.
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastFolder}\"") { UseShellExecute = true });
    }

    // ---------------------------------------------------------------------
    // RunAsync = executa um RunRequest "ligando" o motor à tela
    // ---------------------------------------------------------------------
    async Task<bool> RunAsync(RunRequest req)
    {
        if (_busy) return false;   // já tem tarefa rodando: ignora o clique (e avisa que NÃO rodou)
        // Prepara a tela para uma nova execução: mostra o painel de log, limpa tudo, esconde "Abrir pasta".
        LogCard.Visibility = Visibility.Visible;
        TxtLog.Document.Blocks.Clear();
        TxtProg.Text = "";
        BtnOpen.Visibility = Visibility.Collapsed;
        _lastFolder = "";
        SetBusy(true);

        // Novo "botão de cancelar" para esta execução.
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        // O Emitter da janela: cada mensagem do motor vem de OUTRA thread, mas só a thread da interface pode mexer
        // nos controles. Dispatcher.InvokeAsync "transfere" a chamada de Handle(...) para a thread certa.
        var o = new Emitter((k, t) => Dispatcher.InvokeAsync(() => Handle(k, t)).Task);

        // Declarado FORA do try: assim continua existindo depois do finally, para o "return ok".
        // Começa false: se der erro ou cancelar, o resultado é "não deu certo".
        bool ok = false;
        try
        {
            // Task.Run executa o motor em segundo plano, mantendo a janela responsiva.
            ok = await Task.Run(() => Jobs.Execute(req, o, ct));
            await o.Send("DONE", ok ? "ok" : "fail");    // sinal final para a tela atualizar a barra e o botão
        }
        catch (OperationCanceledException) { Handle("WARN", "Cancelado."); }   // usuário cancelou
        catch (Exception ex) { Handle("ERR", ex.Message); }                    // erro inesperado
        finally
        {
            // "finally" roda SEMPRE (deu certo, erro ou cancelamento): destrava a tela e limpa.
            SetBusy(false);
            _cts?.Dispose();
            _cts = null;
            await RefreshDeps();   // reconfere as dependências (pode ter instalado/desinstalado algo)
            RefreshRetry();        // a fila pode ter criado ou limpado o falhas.txt
        }
        return ok;   // true = deu certo; false = falhou, foi cancelado ou já estava ocupado
    }

    // Liga/desliga o "modo ocupado": desabilita botões e alterna a barra de progresso.
    void SetBusy(bool b)
    {
        _busy = b;
        BtnGo.IsEnabled = !b;
        BtnInstall.IsEnabled = !b;
        BtnRetry.IsEnabled = !b;
        BtnUserMode.IsEnabled = !b;
        // Para cada card da aba Ferramentas, pega o primeiro Button dentro e habilita/desabilita.
        // Isso depende da estrutura exata do XAML (Border > StackPanel > Button): frágil se mudar o layout.
        // Versão tolerante: só mexe nos cards que realmente têm botão.
        foreach (var border in ToolsPane.Children.OfType<Border>())
            if (border.Child is StackPanel sp)
                foreach (var btn in sp.Children.OfType<Button>()) btn.IsEnabled = !b;
        BtnCancel.Visibility = b ? Visibility.Visible : Visibility.Collapsed;
        // IsIndeterminate = barra "animada" sem valor definido, até chegar o primeiro percentual real.
        if (b) { Pb.Value = 0; Pb.IsIndeterminate = true; }
        else Pb.IsIndeterminate = false;
    }

    // Regex que captura o número antes do "%": "45.3%" -> grupo 1 = "45.3".
    // \d+ = um ou mais dígitos; (?:\.\d+)? = parte decimal opcional (o "?:" evita criar um grupo extra).
    static readonly Regex PercentRx = new(@"(\d+(?:\.\d+)?)%", RegexOptions.Compiled);

    // ---------------------------------------------------------------------
    // Handle = RECEBE cada mensagem do motor e decide o que mostrar
    // É o equivalente, na janela, do Console.WriteLine do modo Vex.
    // ---------------------------------------------------------------------
    void Handle(string kind, string text)
    {
        switch (kind)
        {
            case "LOG": Log("LogTextBrush", text); break;               // saída crua do programa (cinza)
            case "STEP": Log("YellowBrush", "▶ " + text); break;        // etapa em andamento (amarelo)
            case "OK": Log("GreenBrush", "✔ " + text); break;           // sucesso (verde)
            case "ERR": Log("RedBrush", "✖ " + text); break;            // erro (vermelho)
            case "WARN": Log("YellowBrush", "! " + text); break;        // aviso (amarelo)
            case "FOLDER": _lastFolder = text; break;
            case "FILE": Log("MutedBrush", "📄 " + System.IO.Path.GetFileName(text)); break;   // arquivo gerado (o Vex usa o caminho completo)                   // não aparece: só guarda a pasta para "Abrir pasta"
            case "PROG":
                // Linha de progresso: mostra o texto e tenta extrair o percentual para a barra.
                TxtProg.Text = text;
                var m = PercentRx.Match(text);
                // double.TryParse com CultureInfo.InvariantCulture garante que "45.3" é lido com PONTO como decimal,
                // mesmo num Windows em português (onde o padrão seria vírgula).
                if (m.Success &&
                    double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                                    System.Globalization.CultureInfo.InvariantCulture, out var pct))
                {
                    Pb.IsIndeterminate = false;
                    Pb.Value = pct;
                }
                // Observação: a linha do ffmpeg ("frame=...") não tem "%", então a barra fica sem percentual nas conversões.
                break;
            case "DONE":
                // Fim da execução: limpa a linha de progresso, enche a barra se deu certo e mostra "Abrir pasta".
                TxtProg.Text = "";
                if (text == "ok") { Pb.IsIndeterminate = false; Pb.Value = 100; }
                if (_lastFolder != "" && _tab != "tools") BtnOpen.Visibility = Visibility.Visible;
                break;
        }
    }

    // Acrescenta uma linha colorida no log.
    void Log(string brushKey, string text)
    {
        // Paragraph = um bloco de texto do RichTextBox; Run = um pedaço de texto dentro dele. Margin 0 = linhas coladas.
        var p = new Paragraph(new Run(text)) { Margin = new Thickness(0), Foreground = B(brushKey) };
        TxtLog.Document.Blocks.Add(p);
        // Limite de 3000 linhas: se passar, apaga a mais antiga (evita o log crescer sem parar numa playlist enorme).
        if (TxtLog.Document.Blocks.Count > 3000 && TxtLog.Document.Blocks.FirstBlock is Block first)
            TxtLog.Document.Blocks.Remove(first);
        TxtLog.ScrollToEnd();   // rola para a última linha
    }

    // ---------------------------------------------------------------- tela cheia (F11) e fechar
    // KeyDown da janela inteira (ligado no XAML). F11 alterna tela cheia; Esc sai dela.
    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11) ToggleFullScreen();
        else if (e.Key == Key.Escape && _full) ToggleFullScreen();
    }

    void ToggleFullScreen()
    {
        if (!_full)
        {
            // ENTRAR em tela cheia: guarda o estado, volta ao normal, tira a borda e maximiza.
            // (Voltar a Normal antes é um truque do WPF: sem isso a barra de tarefas pode continuar visível.)
            _prevState = WindowState;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            // SAIR: devolve a borda e o estado que a janela tinha antes.
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _prevState;
        }
        _full = !_full;   // inverte o booleano
    }

    // Ao fechar a janela, cancela qualquer tarefa em andamento (senão o yt-dlp/ffmpeg ficaria rodando "órfão").
    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => _cts?.Cancel();
}