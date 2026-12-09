// =====================================================================================
// HubPage.xaml.cs  —  PÁGINA "HUB"
// =====================================================================================
// Liga/desliga o HubServer, mostra o endereço para digitar no celular/TV e cuida do código.
// =====================================================================================

using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace Klipfy;

public partial class HubPage : UserControl, IShellPage
{
    readonly IShell _shell;
    readonly bool _ready;
    bool _busy;

    internal HubPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _ready = true;
        HubServer.StateChanged += () => Dispatcher.InvokeAsync(Refresh);
        // De 5 em 5 segundos atualiza o "assistindo agora".
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_, _) => { if (IsVisible) Refresh(); };
        t.Start();
        Refresh();
    }

    public string? ActivityTitle => null;
    public void OnShown() => Refresh();
    public void PrimaryAction() => BtnToggle_Click(this, new RoutedEventArgs());

    Brush B(string key) => (Brush)FindResource(key);

    void Refresh()
    {
        bool on = HubServer.IsRunning;
        Dot.Fill = on ? B("GreenBrush") : B("FaintBrush");
        StateGlyph.Foreground = on ? B("GreenBrush") : B("FaintBrush");
        StateIcon.Background = on ? B("GreenSoftBrush") : B("Panel2Brush");
        int watching = HubServer.Watching;
        TxtState.Text = !on ? "Desligado" : watching == 0 ? "Ligado" : watching == 1 ? "Ligado • 1 aparelho assistindo" : $"Ligado • {watching} aparelhos assistindo";
        TxtStateSub.Text = on
            ? "Os aparelhos da sua casa já podem assistir. Ele liga sozinho quando o Klipfy abre."
            : HubServer.LastError != null ? "Não consegui ligar: " + HubServer.LastError
            : "Ligue para os aparelhos da sua casa poderem assistir. Ele liga sozinho das próximas vezes.";
        BtnToggle.Style = (Style)FindResource(on ? "RedBtn" : "GreenBtn");
        ToggleText.Text = on ? "Desligar" : "Ligar o Hub";
        BtnToggle.IsEnabled = !_busy;
        BoxAddress.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) BuildAddresses();

        var code = Settings.HubCode;
        TxtCode.Text = code;
        BtnNewCode.Visibility = code == "" ? Visibility.Collapsed : Visibility.Visible;
        foreach (var rb in PnlCode.Children.OfType<RadioButton>())
            rb.IsChecked = (rb.Tag as string) == (code == "" ? "off" : "on");
    }

    void BuildAddresses()
    {
        PnlAddresses.Children.Clear();
        var list = HubServer.Addresses();
        if (list.Count == 0)
        {
            PnlAddresses.Children.Add(new TextBlock { Text = "Este PC não está conectado a nenhuma rede.", Foreground = B("YellowBrush") });
            QrImage.Source = null;
            return;
        }
        QrImage.Source = Qr(list[0]);
        for (int i = 0; i < list.Count; i++)
        {
            var url = list[i];
            var row = new Border { Style = (Style)FindResource("Inset"), Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(14, 10, 10, 10) };
            var dock = new DockPanel();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var copy = new Button { Style = (Style)FindResource("SmallBtn"), Content = "Copiar" };
            copy.Click += (_, _) => { try { Clipboard.SetText(url); _shell.ShowToast("Endereço copiado", "success"); } catch { } };
            var open = new Button { Style = (Style)FindResource("SmallBtn"), Content = "Abrir aqui", Margin = new Thickness(0) };
            open.Click += (_, _) => { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } };
            buttons.Children.Add(copy);
            buttons.Children.Add(open);
            DockPanel.SetDock(buttons, Dock.Right);
            dock.Children.Add(buttons);
            dock.Children.Add(new TextBlock
            {
                Text = url, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = i == 0 ? 20 : 14, FontWeight = i == 0 ? FontWeights.Bold : FontWeights.Normal,
                Foreground = i == 0 ? B("TextBrush") : B("MutedBrush"), VerticalAlignment = VerticalAlignment.Center
            });
            row.Child = dock;
            PnlAddresses.Children.Add(row);
        }
        if (list.Count > 1)
            PnlAddresses.Children.Add(new TextBlock { Text = "Tem mais de uma rede: normalmente o primeiro endereço é o do Wi-Fi de casa.", Style = (Style)FindResource("Hint"), Margin = new Thickness(2, 0, 0, 4) });
    }

    string _qrFor = "";
    ImageSource? _qr;

    /// <summary>QR Code do endereço (gera uma vez e guarda).</summary>
    ImageSource? Qr(string url)
    {
        if (url == _qrFor && _qr != null) return _qr;
        try
        {
            using var gen = new QRCodeGenerator();
            using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(10);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = new System.IO.MemoryStream(png);
            bi.EndInit();
            bi.Freeze();
            _qrFor = url;
            _qr = bi;
        }
        catch { _qr = null; }
        return _qr;
    }

    async void BtnToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        Refresh();
        if (HubServer.IsRunning)
        {
            await HubServer.StopAsync();
            Settings.HubEnabled = false;
            _shell.ShowToast("Hub desligado", "info");
        }
        else
        {
            if (!Library.IsStarted) Library.Start();
            if (await HubServer.StartAsync())
            {
                Settings.HubEnabled = true;
                _shell.ShowToast("Hub ligado! Abra o endereço no celular ou na TV.", "success");
            }
            else _shell.ShowToast("Não consegui ligar o Hub: " + HubServer.LastError, "error");
        }
        _busy = false;
        Refresh();
    }

    void Code_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton rb) return;
        var want = rb.Tag as string == "on";
        if (want && Settings.HubCode == "") Settings.HubCode = NewCode();
        if (!want && Settings.HubCode != "") Settings.HubCode = "";
        Refresh();
    }

    void BtnNewCode_Click(object sender, RoutedEventArgs e)
    {
        Settings.HubCode = NewCode();
        Refresh();
        _shell.ShowToast("Código novo: os aparelhos vão pedir o código de novo.", "info");
    }

    static string NewCode() => RandomNumberGenerator.GetInt32(1000, 10000).ToString();

    void BtnFirewall_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("control.exe", "firewall.cpl") { UseShellExecute = true }); } catch { }
    }
}
