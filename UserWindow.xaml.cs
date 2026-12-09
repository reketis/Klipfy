// =====================================================================================
// UserWindow.xaml.cs  —  A JANELA DO KLIPFY (modo usuário e modo dev)
// =====================================================================================
// Responsabilidades (só estas):
//   1. Menu lateral (montado a partir do ToolRegistry) e troca de página.
//   2. Rodar os pedidos das páginas no motor (RunAsync) e mostrar a FILA à direita:
//      um card por item com selo da plataforma, título, %, barra, status e velocidade.
//   3. Modo dev (Ctrl+D): terminal com o log ao vivo, o comando executado e diagnóstico.
//   4. Motor: verificar, atualizar uma vez por dia, avisar as páginas (StateChanged).
//   5. Avisos rápidos (toasts) e a janelinha de confirmação.
// As páginas falam com esta janela só pelo IShell.
//
// Mensagens do motor que viram tela aqui:
//   CMD    comando           -> terminal (aba "Comando executado")
//   QUEUE  total             -> contador da fila
//   ITEM   n|total|link      -> cria o card do item
//   PROG   texto             -> % / velocidade / tempo do item atual (ou a pausa anti-bloqueio)
//   RESULT status|link|arq   -> finaliza o card (✓ salvo, ✖ indisponível, ⏸ bloqueado…)
//   LOG/STEP/OK/WARN/ERR     -> terminal (e alguns viram status amigável)
//   FOLDER                   -> pasta do botão "Abrir pasta"
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Klipfy;

internal partial class UserWindow : Window, IShell
{
    // ================================================================== estado
    bool _busy, _updating, _dev;
    string _engineText = "Verificando motor…";
    CancellationTokenSource? _cts;
    string _lastFolder = "", _lastError = "", _lastCmd = "";
    string _currentPage = "";
    string? _runPage;                 // "download" / "convert" enquanto roda (null = tarefa do motor)
    string _formatLabel = "MP4";      // texto do selo do item ("MP4", "MP3"...)
    string _currentTool = "klipfy";   // yt-dlp / ffmpeg / winget (para o filtro do terminal)
    double _ffDuration;               // duração do arquivo que o ffmpeg está convertendo (para calcular o %)
    DateTime _lastProgToTerm = DateTime.MinValue;
    bool _full;
    WindowState _prevState;

    readonly Dictionary<string, UserControl> _pages = new();
    readonly Dictionary<string, RadioButton> _navButtons = new();
    readonly Dictionary<string, TextBlock> _navLabels = new();
    TextBlock? _downloadBadge;
    Border? _downloadBadgeBox;

    // Um card da fila.
    class QItem
    {
        public string Key = "", Page = "", State = "wait";   // wait, run, ok, skip, bad, retry, fail, cancel
        public string? Folder;
        public Border Root = null!;
        public TextBlock Title = null!, Pct = null!, Status = null!, Speed = null!;
        public ProgressBar Bar = null!;
        public Button Open = null!;
    }
    readonly List<QItem> _items = new();               // todos os cards (de todas as execuções)
    readonly Dictionary<string, QItem> _runItems = new(); // cards da execução atual (chave = link ou arquivo)
    QItem? _current;

    // Linhas do terminal (guardadas para poder filtrar depois).
    record TermLine(string Time, string Source, string Kind, string Text);
    readonly List<TermLine> _term = new();
    string _termFilter = "ALL";

    public UserWindow()
    {
        InitializeComponent();
        BuildMenu();
    }

    Brush B(string key) => (Brush)FindResource(key);

    // ================================================================== IShell
    public bool IsFree => !_busy && !_updating;
    public bool IsUpdating => _updating;
    public bool IsDevMode => _dev;
    public string EngineText => _engineText;
    public event Action? StateChanged;

    void RaiseState()
    {
        BtnMode.IsEnabled = !_busy;
        BtnCancel.Visibility = _busy && _runPage != null ? Visibility.Visible : Visibility.Collapsed;
        StateChanged?.Invoke();
    }

    public void SendFiles(string tag, IEnumerable<string> files)
    {
        if (GetPage(tag) is IAcceptsFiles target) target.AcceptFiles(files);
        Navigate(tag);
    }

    public void Navigate(string tag)
    {
        if (_navButtons.TryGetValue(tag, out var rb))
        {
            if (rb.IsChecked == true) ShowPage(tag);   // já marcado: o Checked não dispararia de novo
            else rb.IsChecked = true;
        }
    }

    public async Task UpdateEngineNow()
    {
        bool ok = await RunAsync(new[] { new RunRequest("update", null, null, null, null) }, "Atualizando o motor…");
        if (ok) Settings.MarkUpdatedToday();
    }

    // ================================================================== barra de título escura
    // O Windows desenha a barra de título. Estas chamadas pedem a versão escura (Windows 10 20H1+ / 11)
    // e, no Windows 11, a mesma cor do menu lateral. Se não funcionar, nada quebra.
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void Window_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));      // DWMWA_USE_IMMERSIVE_DARK_MODE
            int caption = 0x0015100E;                                     // #0E1015 em formato 0x00BBGGRR
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));   // DWMWA_CAPTION_COLOR (Windows 11)
        }
        catch { }
    }

    // ================================================================== menu e páginas
    void BuildMenu()
    {
        foreach (var tool in ToolRegistry.All)
        {
            var icon = new TextBlock { Text = tool.Icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = tool.Label, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var dock = new DockPanel { LastChildFill = true };
            if (tool.Tag == "download")
            {
                // Contador de itens ativos na fila, ao lado de "Baixar".
                _downloadBadge = new TextBlock { Text = "0", FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 10.5, Foreground = B("MutedBrush") };
                _downloadBadgeBox = new Border
                {
                    Child = _downloadBadge, Background = B("Panel2Brush"), BorderBrush = B("Line2Brush"), BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center,
                    Visibility = Visibility.Collapsed
                };
                DockPanel.SetDock(_downloadBadgeBox, Dock.Right);
                dock.Children.Add(_downloadBadgeBox);
            }
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(icon);
            left.Children.Add(label);
            dock.Children.Add(left);

            var rb = new RadioButton { Style = (Style)FindResource("NavItem"), GroupName = "nav", Tag = tool.Tag, Content = dock };
            rb.Checked += (s, e) => ShowPage((string)((RadioButton)s).Tag);
            PnlNav.Children.Add(rb);
            _navButtons[tool.Tag] = rb;
            _navLabels[tool.Tag] = label;
        }
    }

    void ShowPage(string tag)
    {
        _currentPage = tag;
        var page = GetPage(tag);
        PageHost.Content = page;
        var sp = page as IShellPage;
        sp?.OnShown();

        // Painel de fila: só nas páginas que pedem (título != null).
        var actTitle = sp?.ActivityTitle;
        bool showAct = actTitle != null;
        ActivityCard.Visibility = showAct ? Visibility.Visible : Visibility.Collapsed;
        ActivityGap.Width = new GridLength(showAct ? 24 : 0);
        ActivityCol.MinWidth = showAct ? 330 : 0;
        ActivityCol.Width = showAct ? new GridLength(5, GridUnitType.Star) : new GridLength(0);
        if (showAct) TxtActTitle.Text = actTitle!;
        if (tag == "convert")
        {
            TxtEmptyTitle.Text = "Nenhuma conversão ainda";
            TxtEmptySub.Text = "Escolha ou arraste arquivos ao lado e clique em Converter para acompanhar aqui.";
        }
        else
        {
            TxtEmptyTitle.Text = "Sua fila está vazia";
            TxtEmptySub.Text = "Cole os links ao lado, escolha vídeo ou áudio e clique em Baixar para acompanhar o progresso aqui.";
        }
        foreach (var it in _items) it.Root.Visibility = it.Page == tag ? Visibility.Visible : Visibility.Collapsed;
        UpdateQueueCounters();
    }

    UserControl GetPage(string tag)
    {
        if (!_pages.TryGetValue(tag, out var page))
        {
            var tool = ToolRegistry.All.First(t => t.Tag == tag);
            page = tool.Create(this);
            _pages[tag] = page;
        }
        return page;
    }

    // ================================================================== início / fim
    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        // Edição pública (GitHub): sem modo dev. A chave do rodapé some e o Ctrl+D não faz nada.
        TxtVersion.Text = "Klipfy v" + AppInfo.Version;
        if (!AppInfo.DevModeAllowed) BtnMode.Visibility = Visibility.Collapsed;
        SetDevMode(AppInfo.DevModeAllowed && Settings.UiMode == "dev", announce: false);
        Navigate(ToolRegistry.All[0].Tag);
        LogFile.Cleanup();
        Term("klipfy", "OK", "Klipfy iniciado.");
        // Biblioteca: abre o banco e começa a procurar vídeos em segundo plano.
        Library.Start();
        // Hub: se estava ligado da última vez, liga de novo (streaming na rede de casa).
        if (Settings.HubEnabled) _ = HubServer.StartAsync();
        // Vexa: abre o canal para o Vexa mandar comandos (baixar, converter, tocar, Hub...). Só na sua edição.
        VexaBridge.Start(this);
        await RefreshEngine();
        await AutoUpdate();
        RefreshRetry();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        VexaBridge.Stop();
        _cts?.Cancel();
        try { Task.Run(HubServer.StopAsync).Wait(1500); } catch { }
        Library.Stop();
    }

    // ================================================================== atalhos de teclado
    void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ModalLayer.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseModal(false); e.Handled = true; }
            return;
        }
        if (ctrl && e.Key == Key.D) { if (!_busy && AppInfo.DevModeAllowed) SetDevMode(!_dev); e.Handled = true; }
        else if (ctrl && e.Key == Key.Enter) { (PageHost.Content as IShellPage)?.PrimaryAction(); e.Handled = true; }
        else if (e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        else if (e.Key == Key.Escape && _full) { ToggleFullScreen(); e.Handled = true; }
    }

    void ToggleFullScreen()
    {
        if (!_full)
        {
            _prevState = WindowState;
            WindowState = WindowState.Normal;   // truque do WPF para esconder a barra de tarefas
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = _prevState;
        }
        _full = !_full;
    }

    // ================================================================== modo dev
    void BtnMode_Click(object sender, RoutedEventArgs e) => SetDevMode(!_dev);

    void SetDevMode(bool on, bool announce = true)
    {
        _dev = on;
        if (AppInfo.DevModeAllowed) Settings.UiMode = on ? "dev" : "user";
        TerminalDrawer.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        EngineCard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Title = on ? "Klipfy  •  MODO DEV" : "Klipfy";

        // A chave do rodapé.
        ModeText.Text = on ? "Modo usuário" : "Modo dev";
        ModeText.Foreground = on ? B("YellowBrush") : B("TextBrush");
        ModeIcon.Foreground = on ? B("YellowBrush") : B("MutedBrush");
        ModePill.Background = on ? B("AmberSoftBrush") : B("LineBrush");
        ModeDot.Fill = on ? B("YellowBrush") : B("MutedBrush");
        ModeDot.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        BtnMode.BorderBrush = on ? (Brush)new BrushConverter().ConvertFrom("#80D97706")! : B("LineBrush");
        BtnMode.Background = on ? B("AmberSoftBrush") : B("PanelBrush");

        // Nomes do menu que mudam no modo dev (ex.: Ajustes -> Ferramentas).
        foreach (var t in ToolRegistry.All)
            if (_navLabels.TryGetValue(t.Tag, out var lbl)) lbl.Text = on && t.DevLabel != null ? t.DevLabel : t.Label;

        RaiseState();
        if (announce)
        {
            if (on) { Term("klipfy", "WARN", "Modo dev ativado: terminal de log, comando executado e flags extras liberados."); ShowToast("Modo dev ativado • terminal aberto", "warning"); }
            else ShowToast("Modo usuário • interface simplificada", "info");
        }
    }

    // ================================================================== motor (yt-dlp / ffmpeg / deno)
    async Task RefreshEngine()
    {
        var (yt, ff, dn) = await Task.Run(() => (Tools.Find("yt-dlp") != null, Tools.Find("ffmpeg") != null, Tools.Find("deno") != null));
        _engineText = (yt && ff) ? "Motor pronto ✓"
                    : "Faltam componentes: " + string.Join(", ", new[] { yt ? null : "yt-dlp", ff ? null : "FFmpeg" }.Where(x => x != null)) +
                      ". Eles são instalados sozinhos no primeiro uso.";
        if (_updating) _engineText = "Atualizando o motor…";
        TxtEngineState.Text = _updating ? "Atualizando…" : (yt && ff) ? "● Pronto" : "● Incompleto";
        TxtEngineState.Foreground = (yt && ff) ? B("GreenBrush") : B("YellowBrush");
        void Pill(TextBlock t, string name, bool okk) { t.Text = name + (okk ? " ✓" : " ✗"); t.Foreground = okk ? B("MutedBrush") : B("RedBrush"); }
        Pill(PillYt, "yt-dlp", yt);
        Pill(PillFf, "ffmpeg", ff);
        Pill(PillDeno, "deno", dn);
        RaiseState();
    }

    // Atualiza o yt-dlp uma vez por dia, em silêncio. Enquanto atualiza, as páginas travam os
    // botões de ação (IsFree = false): trocar o yt-dlp.exe durante um download o quebraria.
    async Task AutoUpdate()
    {
        if (Settings.UpdatedToday || Tools.Find("yt-dlp") == null) return;
        _updating = true;
        await RefreshEngine();
        Term("yt-dlp", "STEP", "Atualização diária do yt-dlp…");
        var quiet = new Emitter((k, t) => Dispatcher.InvokeAsync(() => { if (k is "LOG" or "OK" or "ERR" or "WARN" or "CMD") Term(_currentTool, k, t); }).Task);
        bool ok = false;
        try { ok = await Task.Run(() => Jobs.Execute(new RunRequest("update", null, null, null, null), quiet, CancellationToken.None)); }
        catch { }
        if (ok) Settings.MarkUpdatedToday();
        _updating = false;
        await RefreshEngine();
        if (!ok) { _engineText += " (não consegui atualizar agora; tento de novo na próxima vez)"; RaiseState(); }
    }

    // ================================================================== execução
    public async Task<bool> RunAsync(RunRequest[] reqs, string title)
    {
        if (!IsFree || reqs.Length == 0) return false;
        bool engineTask = reqs.All(r => r.Operation is "update" or "install" or "uninstall");
        _runPage = engineTask ? null : reqs[0].Operation == "local" ? "convert" : "download";
        _runItems.Clear();
        _current = null;
        _lastFolder = "";
        _lastError = "";
        _busy = true;
        if (!engineTask)
        {
            TxtActStatus.Visibility = Visibility.Collapsed;
            TxtSummary.Visibility = Visibility.Collapsed;
            BtnOpen.Visibility = Visibility.Collapsed;
            BtnRetry.Visibility = Visibility.Collapsed;
            if (_currentPage != _runPage) Navigate(_runPage!);
        }
        else ShowToast(title, "info");
        RaiseState();
        Term("klipfy", "STEP", "▶ " + title);

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var o = new Emitter((k, t) => Dispatcher.InvokeAsync(() => Handle(k, t)).Task);

        // Conversões: um card por arquivo, já aparecendo "na fila".
        foreach (var r in reqs.Where(r => r.Operation == "local"))
            AddItem(r.Input ?? "", "convert", "Arquivo", Path.GetFileName(r.Input ?? ""), "", FormatLabel(r.Format, true));

        bool allOk = true;
        bool cancelled = false;
        try
        {
            foreach (var req in reqs)
            {
                _formatLabel = FormatLabel(req.Format, req.Operation == "local");
                if (req.Operation == "local" && _runItems.TryGetValue(req.Input ?? "", out var ci))
                {
                    _current = ci;
                    SetItem(ci, "run", "Convertendo…", "AccentLineBrush");
                    _ffDuration = 0;
                }
                bool ok = await Task.Run(() => Jobs.Execute(req, o, ct));
                if (req.Operation == "local" && _current != null)
                {
                    if (ok) SetItem(_current, "ok", "✓ Convertido", "GreenBrush", 100);
                    else SetItem(_current, "fail", "✖ Falhou" + (_dev ? " (veja o terminal)" : ""), "RedBrush");
                }
                allOk &= ok;
            }
        }
        catch (OperationCanceledException) { cancelled = true; allOk = false; }
        catch (Exception ex) { _lastError = "Erro inesperado: " + ex.Message; allOk = false; Term("klipfy", "ERR", ex.ToString()); }
        finally
        {
            _busy = false;
            _cts?.Dispose();
            _cts = null;
            FinishRun(allOk, cancelled, engineTask, title);
            await RefreshEngine();
            RefreshRetry();
        }
        return allOk;
    }

    static string FormatLabel(string? fmt, bool conversion)
    {
        if (conversion) return fmt switch { "compact" => "MP4", "mp3" => "MP3", "m4a" => "M4A", _ => "MP4" };
        if (fmt == null || fmt is "best" or "1080" or "mp4") return "MP4";
        if (fmt is "mp3" or "m4a") return fmt.ToUpperInvariant();
        var p = fmt.Split(':');
        if (p[0] == "a" && p.Length > 1) return p[1].ToUpperInvariant();
        if (p[0] == "v" && p.Length > 3) return p[3].ToUpperInvariant();
        return "MP4";
    }

    void FinishRun(bool ok, bool cancelled, bool engineTask, string title)
    {
        if (engineTask)
        {
            ShowToast(ok ? "Pronto ✓" : (_lastError != "" ? _lastError : "Não deu certo. Veja o terminal no modo dev."), ok ? "success" : "error");
            return;
        }
        foreach (var it in _runItems.Values.Where(i => i.State is "wait" or "run"))
            SetItem(it, "cancel", cancelled ? "Cancelado" : "Não terminou", "FaintBrush");

        int done = _runItems.Values.Count(i => i.State == "ok");
        int skip = _runItems.Values.Count(i => i.State == "skip");
        int bad = _runItems.Values.Count(i => i.State == "bad");
        int later = _runItems.Values.Count(i => i.State is "retry" or "fail" or "cancel");

        var parts = new List<string>();
        if (done > 0) parts.Add($"✔ {done} pronto(s)");
        if (skip > 0) parts.Add($"↷ {skip} já existia(m)");
        if (bad > 0) parts.Add($"✖ {bad} indisponível(is)");
        if (later > 0) parts.Add($"⏸ {later} não baixado(s)");
        TxtSummary.Text = string.Join("    ", parts);
        TxtSummary.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_lastError != "")
        {
            TxtActStatus.Text = _lastError;
            TxtActStatus.Foreground = B("RedBrush");
            TxtActStatus.Visibility = Visibility.Visible;
        }
        else TxtActStatus.Visibility = Visibility.Collapsed;

        if (Directory.Exists(_lastFolder)) BtnOpen.Visibility = Visibility.Visible;

        if (cancelled) ShowToast("Cancelado", "warning");
        else if (_runItems.Count == 0) ShowToast(ok ? "Pronto ✓" : (_lastError != "" ? _lastError : "Não deu certo"), ok ? "success" : "error");
        else if (bad + later == 0) ShowToast(_runPage == "convert" ? "Conversão concluída ✓" : "Tudo pronto ✓", "success");
        else ShowToast("Terminou com alguns problemas", "warning");

        _current = null;
        UpdateQueueCounters();
    }

    void BtnCancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    void BtnOpen_Click(object sender, RoutedEventArgs e) => OpenFolder(_lastFolder);

    static void OpenFolder(string? folder)
    {
        if (folder != null && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }

    // "Tentar os que falharam": abre a página Baixar e começa com os links do falhas.txt.
    void BtnRetry_Click(object sender, RoutedEventArgs e)
    {
        string links;
        try { links = File.ReadAllText(DownloadEngine.FailedPath()); } catch { RefreshRetry(); return; }
        Navigate("download");
        if (GetPage("download") is DownloadPage dp) dp.StartWith(links);
    }

    void RefreshRetry()
    {
        int n = 0;
        try { var p = DownloadEngine.FailedPath(); if (File.Exists(p)) n = File.ReadAllLines(p).Count(l => l.Trim().Length > 0); } catch { }
        TxtRetry.Text = $"Tentar os que falharam ({n})";
        BtnRetry.Visibility = n > 0 && !_busy ? Visibility.Visible : Visibility.Collapsed;
    }

    void BtnClearDone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var it in _items.Where(i => i.Page == _currentPage && i.State is not ("wait" or "run")).ToList())
        {
            PnlItems.Children.Remove(it.Root);
            _items.Remove(it);
        }
        if (!_busy) { TxtSummary.Visibility = Visibility.Collapsed; TxtActStatus.Visibility = Visibility.Collapsed; }
        UpdateQueueCounters();
    }

    void UpdateQueueCounters()
    {
        var visible = _items.Count(i => i.Page == _currentPage);
        TxtQueueCount.Text = visible.ToString();
        EmptyState.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
        ItemsScroll.Visibility = visible == 0 ? Visibility.Collapsed : Visibility.Visible;

        var active = _items.Count(i => i.Page == "download" && i.State is "wait" or "run");
        if (_downloadBadge != null && _downloadBadgeBox != null)
        {
            _downloadBadge.Text = active.ToString();
            _downloadBadgeBox.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ================================================================== cards da fila
    static (string bg, string fg, string icon) PlatformStyle(string plat) => plat switch
    {
        "YouTube" => ("YouTubeSoftBrush", "YouTubeTextBrush", ""),
        "Instagram" => ("InstagramSoftBrush", "InstagramTextBrush", ""),
        "TikTok" => ("Panel3Brush", "TextBrush", ""),
        "Facebook" => ("FacebookSoftBrush", "AccentTextBrush", ""),
        "X" => ("Panel3Brush", "MutedBrush", ""),
        "Arquivo" => ("AccentSoftBrush", "AccentTextBrush", ""),
        _ => ("Panel3Brush", "MutedBrush", ""),
    };

    QItem AddItem(string key, string page, string platform, string title, string subtitle, string fmt)
    {
        // A mesma chave numa nova execução substitui o card antigo.
        var old = _items.FirstOrDefault(i => i.Key == key && i.Page == page);
        if (old != null) { PnlItems.Children.Remove(old.Root); _items.Remove(old); }

        var (bg, fg, icon) = PlatformStyle(platform);
        var it = new QItem { Key = key, Page = page };

        // Selo quadrado (ícone da plataforma + formato)
        var tile = new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Background = B(bg),
            BorderBrush = B("Line2Brush"), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top
        };
        var tileStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        tileStack.Children.Add(new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 15, Foreground = B(fg), HorizontalAlignment = HorizontalAlignment.Center });
        tileStack.Children.Add(new TextBlock { Text = fmt, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 8.5, FontWeight = FontWeights.Bold, Foreground = B(fg), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
        tile.Child = tileStack;

        // Selo de texto da plataforma + endereço
        var chip = new Border { Background = B(bg), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        chip.Child = new TextBlock { Text = platform, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = B(fg) };
        var meta = new DockPanel();
        DockPanel.SetDock(chip, Dock.Left);
        meta.Children.Add(chip);
        meta.Children.Add(new TextBlock { Text = subtitle, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 10, Foreground = B("FaintBrush"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

        it.Title = new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0), ToolTip = title };
        var info = new StackPanel { Margin = new Thickness(12, 0, 10, 0) };
        info.Children.Add(meta);
        info.Children.Add(it.Title);

        it.Pct = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = B("AccentLineBrush"), VerticalAlignment = VerticalAlignment.Top };

        var head = new DockPanel();
        DockPanel.SetDock(tile, Dock.Left);
        DockPanel.SetDock(it.Pct, Dock.Right);
        head.Children.Add(tile);
        head.Children.Add(it.Pct);
        head.Children.Add(info);

        it.Bar = new ProgressBar { Minimum = 0, Maximum = 100, Margin = new Thickness(0, 10, 0, 8), Background = B("SidebarBrush") };
        it.Status = new TextBlock { Text = "Na fila…", FontSize = 11.5, Foreground = B("MutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis };
        it.Speed = new TextBlock { FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11, Foreground = B("FaintBrush"), VerticalAlignment = VerticalAlignment.Center };
        it.Open = new Button { Style = (Style)FindResource("LinkBtn"), Content = "Abrir pasta", Visibility = Visibility.Collapsed, Margin = new Thickness(8, 0, 0, 0) };
        it.Open.Click += (s, e) => OpenFolder(it.Folder);
        var foot = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(it.Speed);
        right.Children.Add(it.Open);
        DockPanel.SetDock(right, Dock.Right);
        foot.Children.Add(right);
        foot.Children.Add(it.Status);

        var body = new StackPanel();
        body.Children.Add(head);
        body.Children.Add(it.Bar);
        body.Children.Add(foot);
        it.Root = new Border
        {
            Background = B("Panel2Brush"), BorderBrush = B("Line2Brush"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 10), Child = body,
            Visibility = page == _currentPage ? Visibility.Visible : Visibility.Collapsed
        };

        PnlItems.Children.Insert(0, it.Root);   // o mais novo em cima
        _items.Add(it);
        _runItems[key] = it;
        UpdateQueueCounters();
        return it;
    }

    void SetItem(QItem it, string state, string status, string brush, double? pct = null)
    {
        it.State = state;
        it.Status.Text = status;
        it.Status.Foreground = B(brush);
        bool finished = state is not ("wait" or "run");
        if (pct.HasValue) { it.Bar.IsIndeterminate = false; it.Bar.Value = pct.Value; it.Pct.Text = $"{pct.Value:0}%"; }
        if (state == "run" && !pct.HasValue) it.Bar.IsIndeterminate = true;
        if (finished)
        {
            it.Bar.IsIndeterminate = false;
            it.Speed.Text = "";
            switch (state)
            {
                case "ok":
                    it.Bar.Value = 100; it.Bar.Foreground = B("GreenStrongBrush");
                    it.Pct.Text = "100%"; it.Pct.Foreground = B("GreenBrush");
                    it.Open.Visibility = Directory.Exists(it.Folder) ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case "skip":
                    it.Bar.Value = 100; it.Bar.Foreground = B("Line3Brush");
                    it.Pct.Text = ""; it.Open.Visibility = Directory.Exists(it.Folder) ? Visibility.Visible : Visibility.Collapsed;
                    break;
                case "bad":
                    it.Bar.Value = 100; it.Bar.Foreground = B("RedStrongBrush"); it.Pct.Text = "";
                    break;
                default:
                    it.Bar.Foreground = B("AmberBrush"); it.Pct.Text = "";
                    break;
            }
        }
        UpdateQueueCounters();
    }

    static string Pretty(string url)
    {
        var s = Regex.Replace(url, @"^https?://(www\.)?", "");
        return s.Length > 60 ? s[..60] + "…" : s;
    }

    // Título a partir do nome do arquivo: tira "001 - " da frente e o " [ID]" do fim.
    static string TitleFromFile(string file)
    {
        var n = Path.GetFileNameWithoutExtension(file);
        n = Regex.Replace(n, @"^\d{3} - ", "");
        n = Regex.Replace(n, @"\s*\[[A-Za-z0-9_-]+\]$", "");
        return n;
    }

    // ================================================================== mensagens do motor
    static readonly Regex PctRx = new(@"(\d+(?:\.\d+)?)%", RegexOptions.Compiled);
    static readonly Regex SpeedRx = new(@" at\s+(\S+)", RegexOptions.Compiled);
    static readonly Regex EtaRx = new(@"ETA\s+(\S+)", RegexOptions.Compiled);
    static readonly Regex DurRx = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    static readonly Regex TimeRx = new(@"time=\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    static readonly Regex FfSpeedRx = new(@"speed=\s*(\S+)", RegexOptions.Compiled);

    static double Secs(Match m) =>
        int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 +
        double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);

    void Handle(string kind, string text)
    {
        VexaBridge.Observar(kind, text);   // a ponte do Vexa guarda os arquivos gerados pela tarefa que ele pediu
        switch (kind)
        {
            case "CMD":
                _lastCmd = text;
                TxtLastCmd.Text = text;
                var tool = text.Split(' ')[0].ToLowerInvariant();
                _currentTool = tool is "yt-dlp" or "ffmpeg" or "winget" or "deno" ? tool : "klipfy";
                Term(_currentTool, "CMD", "$ " + text);
                return;

            case "QUEUE":
                Term("klipfy", "STEP", $"Fila com {text} item(ns).");
                return;

            case "ITEM":
            {
                var p = text.Split('|', 3);
                if (p.Length < 3) return;
                var plat = DownloadEngine.Platform(p[2]);
                _current = AddItem(p[2], "download", plat, Pretty(p[2]), p[1] == "1" ? "" : $"{p[0]} de {p[1]}", _formatLabel);
                SetItem(_current, "run", "Conectando…", "AccentLineBrush");
                _current.Bar.IsIndeterminate = true;
                Term("klipfy", "STEP", $"[{p[0]}/{p[1]}] {p[2]}");
                return;
            }

            case "RESULT":
            {
                var p = text.Split('|', 3);
                if (p.Length < 3 || !_runItems.TryGetValue(p[1], out var it)) return;
                var plat = DownloadEngine.Platform(p[1]);
                if (p[2] != "")
                {
                    it.Title.Text = TitleFromFile(p[2]);
                    it.Title.ToolTip = p[2];
                    it.Folder = Path.GetDirectoryName(p[2]);
                }
                switch (p[0])
                {
                    case "Ok": SetItem(it, "ok", $"✓ Salvo em \\{plat}", "GreenBrush"); break;
                    case "Skipped": SetItem(it, "skip", "↷ Já tinha baixado", "MutedBrush"); break;
                    case "Unavailable": SetItem(it, "bad", "✖ Indisponível (removido ou privado)", "RedBrush"); break;
                    case "Blocked": SetItem(it, "retry", "⏸ Bloqueado • vai tentar de novo", "YellowBrush"); break;
                    default: SetItem(it, "fail", "! Falhou • vai tentar de novo", "YellowBrush"); break;
                }
                Term("klipfy", p[0] == "Ok" ? "OK" : p[0] is "Skipped" ? "LOG" : "WARN", $"{p[0]}: {p[1]}");
                return;
            }

            case "PROG":
                if (text.StartsWith("⏸"))
                {
                    // Pausa anti-bloqueio: contagem no rodapé da fila.
                    TxtActStatus.Text = text;
                    TxtActStatus.Foreground = B("YellowBrush");
                    TxtActStatus.Visibility = Visibility.Visible;
                    return;
                }
                TxtActStatus.Visibility = _lastError == "" ? Visibility.Collapsed : Visibility.Visible;
                if (_dev && (DateTime.Now - _lastProgToTerm).TotalMilliseconds > 900)
                {
                    _lastProgToTerm = DateTime.Now;
                    Term(_currentTool, "PROG", text);
                }
                if (_current == null) return;
                var m = PctRx.Match(text);
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                                                 System.Globalization.CultureInfo.InvariantCulture, out var pct))
                {
                    // yt-dlp: "[download]  45.3% of 10.00MiB at 2.50MiB/s ETA 00:03"
                    SetItem(_current, "run", "Baixando…", "MutedBrush", pct);
                    var parts = new List<string>();
                    var sp = SpeedRx.Match(text); if (sp.Success && !sp.Groups[1].Value.StartsWith("Unknown")) parts.Add(sp.Groups[1].Value.Replace("iB", "B"));
                    var eta = EtaRx.Match(text); if (eta.Success && !eta.Groups[1].Value.StartsWith("Unknown")) parts.Add("falta " + eta.Groups[1].Value);
                    _current.Speed.Text = string.Join(" • ", parts);
                }
                else
                {
                    // ffmpeg: "frame=  120 ... time=00:00:05.00 ... speed=3.1x" -> % pelo tempo / duração.
                    var tm = TimeRx.Match(text);
                    if (tm.Success && _ffDuration > 0)
                    {
                        var p2 = Math.Min(99, Secs(tm) / _ffDuration * 100);
                        SetItem(_current, "run", _runPage == "convert" ? "Convertendo…" : "Ajustando o vídeo…", "MutedBrush", p2);
                        var fs = FfSpeedRx.Match(text);
                        _current.Speed.Text = fs.Success ? fs.Groups[1].Value : "";
                    }
                }
                return;

            case "LOG":
                Term(_currentTool, "LOG", text);
                var d = DurRx.Match(text);
                if (d.Success && _ffDuration == 0) _ffDuration = Secs(d);
                if (_current != null && _current.State == "run")
                {
                    if (text.StartsWith("[Merger]")) _current.Status.Text = "Juntando áudio e vídeo…";
                    else if (text.StartsWith("[ExtractAudio]")) _current.Status.Text = "Convertendo o áudio…";
                    else if (text.StartsWith("[download] Sleeping") || text.Contains("Sleeping")) _current.Status.Text = "Pausa curta anti-bloqueio…";
                }
                return;

            case "STEP":
                Term("klipfy", "STEP", text);
                if (text.StartsWith("Convertendo para H.264") && _current != null)
                {
                    _ffDuration = 0;
                    _current.Status.Text = "Ajustando o vídeo para abrir em qualquer aparelho…";
                }
                else if (text.StartsWith("Pausa encerrada")) TxtActStatus.Visibility = Visibility.Collapsed;
                return;

            case "ERR":
                Term(_currentTool, "ERR", text);
                // Erros "de usuário" (link inválido, arquivo não encontrado...) aparecem na fila.
                if (!text.StartsWith("O processo terminou") && !text.StartsWith("Não consegui atualizar"))
                {
                    _lastError = text;
                    TxtActStatus.Text = text;
                    TxtActStatus.Foreground = B("RedBrush");
                    TxtActStatus.Visibility = Visibility.Visible;
                }
                else if (text.StartsWith("Não consegui atualizar")) _lastError = text;
                return;

            case "OK":
            case "WARN":
                Term(_currentTool, kind, text);
                return;

            case "FILE":
                Term("klipfy", "LOG", "📄 " + text);
                if (_runPage == "convert" && _current != null) _current.Folder = Path.GetDirectoryName(text);
                return;

            case "FOLDER":
                _lastFolder = text;
                return;
        }
    }

    // ================================================================== terminal (modo dev)
    void Term(string source, string kind, string text)
    {
        var line = new TermLine(DateTime.Now.ToString("HH:mm:ss"), source, kind, text);
        _term.Add(line);
        if (_term.Count > 4000) _term.RemoveRange(0, 1000);
        if (PassesFilter(line)) AppendTerm(line);
    }

    bool PassesFilter(TermLine l) => _termFilter switch
    {
        "ALL" => true,
        "ERR" => l.Kind == "ERR" || l.Text.StartsWith("ERROR"),
        _ => l.Source == _termFilter
    };

    void AppendTerm(TermLine l)
    {
        string srcBrush = l.Source switch { "yt-dlp" => "#60A5FA", "ffmpeg" => "#A78BFA", "winget" => "#34D399", "deno" => "#FBBF24", _ => "#94A3B8" };
        string txtBrush = l.Kind switch
        {
            "ERR" => "#F87171", "WARN" => "#FBBF24", "OK" => "#34D399", "STEP" => "#E2E8F0",
            "CMD" => "#93C5FD", "PROG" => "#64748B", _ => "#AAB4C8"
        };
        if (l.Text.StartsWith("ERROR")) txtBrush = "#F87171";
        var conv = new BrushConverter();
        var p = new Paragraph { Margin = new Thickness(0) };
        p.Inlines.Add(new Run($"[{l.Time}] ") { Foreground = (Brush)conv.ConvertFrom("#64748B")! });
        p.Inlines.Add(new Run($"[{l.Source}] ") { Foreground = (Brush)conv.ConvertFrom(srcBrush)!, FontWeight = FontWeights.SemiBold });
        p.Inlines.Add(new Run(l.Text) { Foreground = (Brush)conv.ConvertFrom(txtBrush)! });
        TermOut.Document.Blocks.Add(p);
        if (TermOut.Document.Blocks.Count > 2500 && TermOut.Document.Blocks.FirstBlock is Block first) TermOut.Document.Blocks.Remove(first);
        if (TerminalDrawer.Visibility == Visibility.Visible) TermOut.ScrollToEnd();
    }

    void TermFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (TermOut == null) return;   // ainda montando a tela
        _termFilter = (string)((RadioButton)sender).Tag;
        TermOut.Document.Blocks.Clear();
        foreach (var l in _term.Where(PassesFilter).TakeLast(2000)) AppendTerm(l);
        TermOut.ScrollToEnd();
    }

    void TermTab_Checked(object sender, RoutedEventArgs e)
    {
        if (TermOut == null || TermCmdPanel == null) return;   // ainda montando a tela
        bool cmd = sender == TermTabCmd;
        TermOut.Visibility = cmd ? Visibility.Collapsed : Visibility.Visible;
        TermCmdPanel.Visibility = cmd ? Visibility.Visible : Visibility.Collapsed;
    }

    void BtnClearTerm_Click(object sender, RoutedEventArgs e)
    {
        _term.Clear();
        TermOut.Document.Blocks.Clear();
        Term("klipfy", "LOG", "Console limpo.");
    }

    void BtnTermSize_Click(object sender, RoutedEventArgs e) => TerminalDrawer.Height = TerminalDrawer.Height > 300 ? 250 : 440;

    void BtnOpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(LogFile.Dir); } catch { }
        OpenFolder(LogFile.Dir);
    }

    void BtnCopyCmd_Click(object sender, RoutedEventArgs e)
    {
        if (_lastCmd == "") return;
        try { Clipboard.SetText(_lastCmd); ShowToast("Comando copiado!", "success"); } catch { }
    }

    async void BtnDiag_Click(object sender, RoutedEventArgs e)
    {
        TermTabOut.IsChecked = true;
        Term("klipfy", "STEP", "── Diagnóstico rápido ──");
        foreach (var (name, args) in new[] { ("yt-dlp", "--version"), ("ffmpeg", "-version"), ("deno", "--version"), ("winget", "--version") })
        {
            var exe = Tools.Find(name);
            if (exe == null) { Term(name, "ERR", $"{name} não encontrado."); continue; }
            var sw = Stopwatch.StartNew();
            var (code, outp, err) = await Jobs.RunCapture(exe, new[] { args }, CancellationToken.None);
            var first = (outp + err).Split('\n').FirstOrDefault(x => x.Trim() != "")?.Trim() ?? "";
            Term(name, code == 0 ? "OK" : "ERR", $"{name} {args} -> {first} ({sw.ElapsedMilliseconds} ms) • {exe}");
        }
        var cb = Settings.CookieBrowser;
        Term("klipfy", "LOG", $"Plano B (cookies): {(cb == "" ? "desligado" : cb)} • Pasta: {(Settings.DownloadFolder == "" ? "Downloads do Windows" : Settings.DownloadFolder)}");
        Term("klipfy", "LOG", $"Histórico: {Path.Combine(Path.GetDirectoryName(LogFile.Dir)!, "historico-downloads.txt")}");
    }

    // ================================================================== avisos (toasts)
    public void ShowToast(string message, string kind = "info")
    {
        var (border, fg) = kind switch
        {
            "success" => ("#8010B981", "GreenBrush"),
            "warning" => ("#80D97706", "YellowBrush"),
            "error" => ("#80DC2626", "RedBrush"),
            _ => ("#2A303D", "TextBrush")
        };
        var toast = new Border
        {
            Background = B("PanelBrush"),
            BorderBrush = (Brush)new BrushConverter().ConvertFrom(border)!,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 10, 16, 10),
            Margin = new Thickness(0, 8, 0, 0),
            MaxWidth = 420,
            Opacity = 0,
            Child = new TextBlock { Text = message, Foreground = B(fg), FontSize = 12.5, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap }
        };
        ToastHost.Children.Add(toast);
        toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        timer.Tick += (s, e) =>
        {
            timer.Stop();
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (s2, e2) => ToastHost.Children.Remove(toast);
            toast.BeginAnimation(OpacityProperty, fade);
        };
        timer.Start();
    }

    // ================================================================== janelinha de confirmação
    TaskCompletionSource<bool>? _modal;

    public Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        _modal?.TrySetResult(false);
        _modal = new TaskCompletionSource<bool>();
        ModalTitle.Text = title;
        ModalText.Text = message;
        ModalYes.Content = confirmText;
        ModalLayer.Visibility = Visibility.Visible;
        return _modal.Task;
    }

    void CloseModal(bool result)
    {
        ModalLayer.Visibility = Visibility.Collapsed;
        _modal?.TrySetResult(result);
        _modal = null;
    }

    void ModalYes_Click(object sender, RoutedEventArgs e) => CloseModal(true);
    void ModalNo_Click(object sender, RoutedEventArgs e) => CloseModal(false);
}
