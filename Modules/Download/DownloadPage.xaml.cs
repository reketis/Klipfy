// =====================================================================================
// DownloadPage.xaml.cs  —  PÁGINA DO MÓDULO "BAIXAR"
// =====================================================================================
// Só cuida da TELA. Fluxo:
//   1. Você cola os links -> aparecem os selos das plataformas (YouTube 2, TikTok 1...).
//   2. Escolhe "Vídeo" ou "Só o áudio" -> a área abre com as opções (animação).
//   3. Com UM link, a página pede ao DownloadEngine.ProbeAsync para LER o vídeo e mostra
//      só as qualidades que existem (4K, 1080p 60fps...) com o tamanho aproximado.
//      Com vários links, mostra "limites" (Até 1080p...): cada vídeo vem no melhor até ele.
//   4. Monta o formato ("v:1080:60:mp4" / "a:mp3:320") e pede para a janela rodar.
// Quem baixa de verdade é o DownloadEngine.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Klipfy;

public partial class DownloadPage : UserControl, IShellPage
{
    readonly IShell _shell;
    readonly bool _ready;
    string _kind = "";                                   // "", "video" ou "audio"
    readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(700) };
    CancellationTokenSource? _probeCts;
    string? _probeUrl;                                   // link que está sendo (ou foi) lido
    DownloadEngine.MediaProbe? _probe;                   // resultado da leitura (null = sem leitura)
    readonly Dictionary<string, DownloadEngine.MediaProbe?> _probeCache = new();

    internal DownloadPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _ready = true;
        _debounce.Tick += (s, e) => { _debounce.Stop(); RefreshOptions(); UpdatePreview(); };
        _shell.StateChanged += UpdateState;
        BuildQualityChips(null);
        UpdateState();
        UpdateButton();
        OnShown();
    }

    Brush B(string key) => (Brush)FindResource(key);

    // ================================================================== IShellPage
    public string? ActivityTitle => "Fila de mídias";
    public void PrimaryAction() => BtnDownload_Click(this, new RoutedEventArgs());

    public void OnShown()
    {
        TxtFolder.Text = FolderText();
        BtnResetFolder.Visibility = Settings.DownloadFolder == "" ? Visibility.Collapsed : Visibility.Visible;
        UpdatePreview();
    }

    internal static string FolderText()
    {
        var f = Settings.DownloadFolder;
        return f == "" ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") : f;
    }

    // Destino para o motor: pasta escolhida ("custom") ou Downloads do Windows ("downloads").
    internal static (string dest, string custom) MyFolder()
    {
        var f = Settings.DownloadFolder;
        return f != "" ? ("custom", f) : ("downloads", "");
    }

    void UpdateState()
    {
        DevSection.Visibility = _shell.IsDevMode ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton();
        if (_shell.IsDevMode) UpdatePreview();
    }

    // ================================================================== links
    List<string> Links() =>
        TxtLinks.Text.Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => DownloadEngine.NormalizeUrl(x.Trim().Trim('"')))
            .Where(x => x != null).Select(x => x!).Distinct().ToList();

    void TxtLinks_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        TxtLinksHint.Visibility = TxtLinks.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var links = Links();
        TxtLinkCount.Text = links.Count switch { 0 => "Nenhum link ainda", 1 => "1 link pronto para baixar", _ => $"{links.Count} links prontos para baixar" };
        TxtLinkCount.Foreground = B("MutedBrush");
        UpdatePlatformChips(links);
        UpdateButton();
        _debounce.Stop();
        _debounce.Start();   // espera você parar de digitar/colar para ler o vídeo
    }

    // Selos "YouTube 2", "TikTok 1"... ao lado do título.
    void UpdatePlatformChips(List<string> links)
    {
        PnlPlatforms.Children.Clear();
        if (links.Count == 0)
        {
            PnlPlatforms.Children.Add(new TextBlock { Text = "Nenhum link detectado ainda", Style = (Style)FindResource("Hint") });
            return;
        }
        foreach (var g in links.GroupBy(l => DownloadEngine.Platform(l)))
        {
            var (bg, fg) = g.Key switch
            {
                "YouTube" => ("YouTubeSoftBrush", "YouTubeTextBrush"),
                "Instagram" => ("InstagramSoftBrush", "InstagramTextBrush"),
                "Facebook" => ("FacebookSoftBrush", "AccentTextBrush"),
                "TikTok" => ("Panel3Brush", "TextBrush"),
                _ => ("Panel2Brush", "MutedBrush")
            };
            var tb = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = B(fg) };
            tb.Inlines.Add(new Run(g.Key));
            tb.Inlines.Add(new Run("  " + g.Count()) { FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 10.5 });
            PnlPlatforms.Children.Add(new Border
            {
                Background = B(bg), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(6, 0, 0, 0), Child = tb
            });
        }
    }

    void BtnPaste_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var t = Clipboard.GetText().Trim();
            if (t == "") { _shell.ShowToast("Não tem nenhum texto copiado.", "warning"); return; }
            TxtLinks.Text = TxtLinks.Text.Trim().Length == 0 ? t : TxtLinks.Text.TrimEnd() + Environment.NewLine + t;
            TxtLinks.CaretIndex = TxtLinks.Text.Length;
        }
        catch { }
    }

    void BtnClearLinks_Click(object sender, RoutedEventArgs e) => TxtLinks.Clear();

    // ================================================================== Vídeo / Áudio
    void Kind_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        bool first = _kind == "";
        _kind = sender == RbVideo ? "video" : "audio";
        PnlVideoOpts.Visibility = _kind == "video" ? Visibility.Visible : Visibility.Collapsed;
        PnlAudioOpts.Visibility = _kind == "audio" ? Visibility.Visible : Visibility.Collapsed;
        ChevVideo.Text = _kind == "video" ? "" : "";
        ChevAudio.Text = _kind == "audio" ? "" : "";

        // Animação: na primeira vez a área "cresce" de cima para baixo; depois só um fade rápido.
        OptionsHost.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (first)
            OptionsScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        OptionsHost.BeginAnimation(OpacityProperty, new DoubleAnimation(first ? 0 : 0.4, 1, TimeSpan.FromMilliseconds(first ? 260 : 160)) { EasingFunction = ease });

        RefreshOptions();
        UpdateButton();
        UpdatePreview();
    }

    void Opt_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        UpdateButton();
        UpdatePreview();
    }

    void AudioFmt_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        var fmt = SelectedTag(PnlAudioFmt, "mp3");
        bool lossless = fmt is "wav" or "flac";
        PnlAudioQual.Visibility = lossless ? Visibility.Collapsed : Visibility.Visible;
        TxtLossless.Visibility = lossless ? Visibility.Visible : Visibility.Collapsed;
        RbKbpsBest.Content = fmt is "m4a" or "opus" ? "Original (sem converter)" : "Melhor (automática)";
        UpdateButton();
        UpdatePreview();
    }

    static string SelectedTag(Panel p, string fallback) =>
        p.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? fallback;

    // ================================================================== leitura do vídeo (probe)
    void RefreshOptions()
    {
        if (_kind == "") return;
        var links = Links();
        if (links.Count == 1)
        {
            TxtOptsNote.Visibility = Visibility.Collapsed;
            _ = Probe(links[0]);
            return;
        }

        // Nenhum ou vários links: sem leitura.
        CancelProbe();
        _probe = null;
        _probeUrl = null;
        ProbeCard.Visibility = Visibility.Collapsed;
        TxtOptsNote.Visibility = Visibility.Visible;
        TxtOptsNote.Text = links.Count == 0
            ? "Cole UM link para o Klipfy ler o vídeo e mostrar as qualidades exatas (4K, 1080p 60fps…)."
            : $"{links.Count} links: escolha um limite. Cada vídeo vem na melhor qualidade até ele.";
        BuildQualityChips(null);
    }

    void CancelProbe()
    {
        try { _probeCts?.Cancel(); } catch { }
        _probeCts = null;
    }

    async Task Probe(string url)
    {
        if (url == _probeUrl)
        {
            // Já lido: só redesenha (o texto muda entre vídeo e áudio). Ainda lendo: espera.
            if (_probeCache.TryGetValue(url, out var done)) ShowProbe(url, done);
            return;
        }
        _probeUrl = url;
        CancelProbe();

        ProbeCard.Visibility = Visibility.Visible;
        ThumbBox.Background = B("Panel3Brush");
        ThumbIcon.Visibility = Visibility.Visible;
        TxtProbeTitle.Text = "Lendo o vídeo…";
        TxtProbeMeta.Text = DownloadEngine.Platform(url) + "  •  " + url;
        TxtProbeState.Text = "Descobrindo as qualidades disponíveis";
        TxtProbeState.Foreground = B("AccentTextBrush");
        ProbeBar.Visibility = Visibility.Visible;

        DownloadEngine.MediaProbe? probe;
        if (!_probeCache.TryGetValue(url, out probe))
        {
            // Se o motor estiver se atualizando agora, espera ele terminar (o yt-dlp.exe está sendo trocado).
            while (_shell.IsUpdating) await Task.Delay(500);
            var cts = _probeCts = new CancellationTokenSource();
            try { probe = await DownloadEngine.ProbeAsync(url, cts.Token); }
            catch (OperationCanceledException) { return; }
            catch { probe = null; }
            if (cts.IsCancellationRequested || url != _probeUrl) return;   // você trocou de link no meio
            _probeCache[url] = probe;
        }
        if (url != _probeUrl) return;
        ShowProbe(url, probe);
    }

    void ShowProbe(string url, DownloadEngine.MediaProbe? probe)
    {
        _probe = probe;
        ProbeCard.Visibility = Visibility.Visible;
        ProbeBar.Visibility = Visibility.Collapsed;
        if (probe == null)
        {
            TxtProbeTitle.Text = "Não consegui ler esse link";
            TxtProbeState.Text = "Dá para baixar mesmo assim: escolha um limite de qualidade abaixo.";
            TxtProbeState.Foreground = B("YellowBrush");
            BuildQualityChips(null);
        }
        else
        {
            TxtProbeTitle.Text = probe.Title;
            TxtProbeTitle.ToolTip = probe.Title;
            var meta = new List<string>();
            if (probe.Uploader != null) meta.Add(probe.Uploader);
            if (probe.Duration is > 0) meta.Add(TimeSpan.FromSeconds(probe.Duration.Value).ToString(probe.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss"));
            meta.Add(DownloadEngine.Platform(url));
            TxtProbeMeta.Text = string.Join("  •  ", meta);
            var best = probe.Video.FirstOrDefault();
            TxtProbeState.Text = _kind == "audio"
                ? (probe.AudioDesc != null ? "Áudio original: " + probe.AudioDesc : "Pronto para extrair o áudio")
                : best != null ? $"{probe.Video.Count} qualidade(s) disponível(is) • até {best.Label}" : "Vídeo sem lista de qualidades: vem no melhor disponível";
            TxtProbeState.Foreground = B("GreenBrush");
            BuildQualityChips(probe.Video);
            LoadThumb(probe.Thumbnail);
        }
        UpdateButton();
    }

    void LoadThumb(string? url)
    {
        if (url == null) return;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(url);
            bmp.DecodePixelWidth = 224;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            // Se a imagem não baixar ou não abrir, volta o ícone no lugar.
            bmp.DownloadFailed += (s, e) => { ThumbBox.Background = B("Panel3Brush"); ThumbIcon.Visibility = Visibility.Visible; };
            bmp.DecodeFailed += (s, e) => { ThumbBox.Background = B("Panel3Brush"); ThumbIcon.Visibility = Visibility.Visible; };
            bmp.EndInit();
            ThumbBox.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            ThumbIcon.Visibility = Visibility.Collapsed;
        }
        catch { }
    }

    static string Size(long? bytes)
    {
        if (bytes is not > 0) return "";
        double mb = bytes.Value / 1024d / 1024d;
        return mb >= 1024 ? $"~{mb / 1024:0.0} GB" : $"~{mb:0} MB";
    }

    // Monta os chips de qualidade. Tag = "ALTURA:FPS" (0 = sem limite).
    void BuildQualityChips(List<DownloadEngine.VideoQuality>? real)
    {
        var keep = SelectedTag(PnlQualities, "0:0");
        PnlQualities.Children.Clear();

        void Add(string tag, string label, string extra)
        {
            var tb = new TextBlock();
            tb.Inlines.Add(new Run(label) { FontWeight = FontWeights.SemiBold });
            if (extra != "") tb.Inlines.Add(new Run("  " + extra) { Foreground = B("FaintBrush") });
            var rb = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "quality", Tag = tag, Content = tb };
            rb.Checked += Opt_Changed;
            PnlQualities.Children.Add(rb);
        }

        if (real != null && real.Count > 0)
        {
            Add("0:0", "Melhor disponível", Size(real[0].ApproxBytes));
            foreach (var q in real) Add($"{q.Height}:{q.Fps}", q.Label, Size(q.ApproxBytes));
        }
        else
        {
            Add("0:0", "Melhor disponível", "");
            Add("2160:0", "Até 4K", "");
            Add("1440:0", "Até 1440p", "");
            Add("1080:0", "Até 1080p", "");
            Add("720:0", "Até 720p", "");
            Add("480:0", "Até 480p", "");
        }

        var toCheck = PnlQualities.Children.OfType<RadioButton>().FirstOrDefault(r => (string)r.Tag == keep)
                      ?? PnlQualities.Children.OfType<RadioButton>().First();
        toCheck.IsChecked = true;
    }

    // ================================================================== formato escolhido
    string CurrentFormat()
    {
        if (_kind == "audio")
        {
            var fmt = SelectedTag(PnlAudioFmt, "mp3");
            var kbps = fmt is "wav" or "flac" ? "0" : SelectedTag(PnlAudioKbps, "0");
            return $"a:{fmt}:{kbps}";
        }
        var q = SelectedTag(PnlQualities, "0:0").Split(':');
        var container = RbMkv.IsChecked == true ? "mkv" : "mp4";
        return $"v:{q[0]}:{(q.Length > 1 ? q[1] : "0")}:{container}";
    }

    // Descrição curta para o botão: "1080p • 60fps • MP4", "MP3 • 320 kbps"...
    string FormatDescription()
    {
        var p = CurrentFormat().Split(':');
        if (p[0] == "a")
        {
            var fmt = p[1].ToUpperInvariant();
            if (p[1] is "wav" or "flac") return fmt + " • sem perdas";
            return p[2] == "0" ? fmt + (p[1] is "m4a" or "opus" ? " • original" : " • melhor qualidade") : $"{fmt} • {p[2]} kbps";
        }
        int h = int.Parse(p[1]), f = int.Parse(p[2]);
        var cont = p[3].ToUpperInvariant();
        bool exact = _probe != null && _probe.Video.Count > 0;
        string q = h == 0 ? "Melhor qualidade"
                 : (exact ? "" : "até ") + (h >= 2160 ? "4K" : h >= 1440 ? "1440p" : $"{h}p") + (f == 60 ? " • 60fps" : "");
        return $"{q} • {cont}";
    }

    void UpdateButton()
    {
        if (!_ready) return;
        int n = Links().Count;
        if (_kind == "")
        {
            TxtBtnMain.Text = "Escolha: vídeo ou áudio";
            TxtBtnSub.Text = n > 0 ? (n == 1 ? "1 link" : $"{n} links") : "";
        }
        else
        {
            string what = _kind == "video" ? "vídeo" : "áudio";
            TxtBtnMain.Text = n <= 1 ? $"Baixar {what}" : $"Baixar {n} {what}s";
            TxtBtnSub.Text = n == 0 ? "cole um link acima" : FormatDescription();
        }
        BtnDownload.IsEnabled = _shell.IsFree && _kind != "";
        if (_shell.IsUpdating) TxtBtnSub.Text = "preparando o motor…";
    }

    // ================================================================== pasta
    void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Onde o Klipfy deve salvar?" };
        if (System.IO.Directory.Exists(Settings.DownloadFolder)) dlg.InitialDirectory = Settings.DownloadFolder;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
        {
            Settings.DownloadFolder = dlg.FolderName;
            OnShown();
            _shell.ShowToast("Pasta salva: " + dlg.FolderName, "success");
        }
    }

    void BtnResetFolder_Click(object sender, RoutedEventArgs e)
    {
        Settings.DownloadFolder = "";
        OnShown();
        _shell.ShowToast("Voltou para a pasta Downloads do Windows", "info");
    }

    // ================================================================== modo dev
    void TxtFlags_TextChanged(object sender, TextChangedEventArgs e) { if (_ready) UpdatePreview(); }

    void AddFlag_Click(object sender, RoutedEventArgs e)
    {
        var flag = (string)((Button)sender).Tag;
        if (!TxtFlags.Text.Contains(flag)) TxtFlags.Text = (TxtFlags.Text + " " + flag).Trim();
    }

    async void UpdatePreview()
    {
        if (!_ready || !_shell.IsDevMode) return;
        var link = Links().FirstOrDefault() ?? "[LINK]";
        var fmt = _kind == "" ? "v:0:0:mp4" : CurrentFormat();
        var folder = FolderText();
        var flags = TxtFlags.Text;
        // Montar a prévia procura o Deno no disco: fora da thread da tela para não travar a digitação.
        var cmd = await Task.Run(() => DownloadEngine.PreviewCommand(link, fmt, folder, flags));
        TxtPreview.Text = cmd;
    }

    void BtnCopyPreview_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(TxtPreview.Text); _shell.ShowToast("Comando copiado!", "success"); } catch { }
    }

    // ================================================================== baixar
    async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        if (!_shell.IsFree) return;
        if (_kind == "")
        {
            _shell.ShowToast("Escolha primeiro: vídeo ou só o áudio.", "warning");
            return;
        }
        if (Links().Count == 0)
        {
            TxtLinks.Focus();
            TxtLinkCount.Text = "Cole pelo menos um link válido 🙂";
            TxtLinkCount.Foreground = B("YellowBrush");
            _shell.ShowToast("Cole pelo menos um link válido antes de baixar.", "error");
            return;
        }
        var (dest, custom) = MyFolder();
        var extra = _shell.IsDevMode && TxtFlags.Text.Trim() != "" ? TxtFlags.Text.Trim() : null;
        var req = new RunRequest("web", TxtLinks.Text, CurrentFormat(), dest, custom, extra);
        bool ok = await _shell.RunAsync(new[] { req }, "Baixando: " + FormatDescription());
        if (ok) TxtLinks.Clear();   // deu tudo certo: limpa a caixa para a próxima leva
    }

    /// <summary>Usado pelo botão "Tentar os que falharam": coloca os links e já começa.</summary>
    internal void StartWith(string links)
    {
        TxtLinks.Text = links;
        if (_kind == "") RbVideo.IsChecked = true;
        BtnDownload_Click(this, new RoutedEventArgs());
    }
}
