// =====================================================================================
// SettingsPage.xaml.cs  —  PÁGINA "AJUSTES" / "FERRAMENTAS & DIAGNÓSTICO" (modo dev)
// =====================================================================================
// Preferências gerais (valem para todos os módulos): pasta dos downloads, plano B com
// cookies e o motor (yt-dlp/ffmpeg/deno). Tudo é salvo na hora em Settings (Core/Settings.cs).
// No modo dev o card do motor vira três cards: atualizar, instalar e desinstalar.
// =====================================================================================

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Klipfy;

public partial class SettingsPage : UserControl, IShellPage
{
    readonly IShell _shell;

    internal SettingsPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _shell.StateChanged += UpdateState;
        var cb = Settings.CookieBrowser;
        foreach (var rb in PnlCookies.Children.OfType<RadioButton>()) rb.IsChecked = (string)rb.Tag == cb;
        UpdateState();
        OnShown();
    }

    Brush B(string key) => (Brush)FindResource(key);

    // ================================================================== IShellPage
    public string? ActivityTitle => null;   // ocupa a largura toda (sem painel de fila)
    public void PrimaryAction() { }

    public void OnShown()
    {
        TxtFolder.Text = DownloadPage.FolderText();
        BadgeDefault.Visibility = Settings.DownloadFolder == "" ? Visibility.Visible : Visibility.Collapsed;
        if (_shell.IsDevMode) _ = LoadVersion();
    }

    void UpdateState()
    {
        bool dev = _shell.IsDevMode;
        TxtTitle.Text = dev ? "Ferramentas & Diagnóstico" : "Ajustes";
        TxtSub.Text = dev ? "Controle técnico das dependências, dos cookies e do comportamento do motor." : "Preferências do Klipfy. Tudo é salvo na hora.";
        UserEngine.Visibility = dev ? Visibility.Collapsed : Visibility.Visible;
        DevEngine.Visibility = dev ? Visibility.Visible : Visibility.Collapsed;
        DevCookieTip.Visibility = dev ? Visibility.Visible : Visibility.Collapsed;

        TxtEngine.Text = _shell.EngineText;
        bool ok = _shell.EngineText.StartsWith("Motor pronto");
        TxtEngineBadge.Text = _shell.IsUpdating ? "Atualizando…" : ok ? "Motor pronto ✓" : "Incompleto";
        TxtEngineBadge.Foreground = ok ? B("GreenBrush") : B("YellowBrush");
        EngineBadge.Background = ok ? B("GreenSoftBrush") : B("AmberSoftBrush");

        foreach (var b in new[] { BtnUpdate, BtnInstall, BtnUpdate2, BtnInstall2, BtnUninstall }) b.IsEnabled = _shell.IsFree;
        if (dev && IsVisible) _ = LoadVersion();
    }

    // Versão do yt-dlp (só modo dev).
    bool _loadingVersion;
    async Task LoadVersion()
    {
        if (_loadingVersion || !_shell.IsFree) return;
        var yt = Tools.Find("yt-dlp");
        if (yt == null) { TxtYtVersion.Text = "não instalado"; return; }
        _loadingVersion = true;
        try
        {
            var (code, outp, _) = await Jobs.RunCapture(yt, new[] { "--version" }, CancellationToken.None);
            TxtYtVersion.Text = code == 0 ? "v" + outp.Trim() : "";
        }
        catch { }
        _loadingVersion = false;
    }

    void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Onde o Klipfy deve salvar?" };
        if (System.IO.Directory.Exists(Settings.DownloadFolder)) dlg.InitialDirectory = Settings.DownloadFolder;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
        {
            Settings.DownloadFolder = dlg.FolderName;
            OnShown();
            _shell.ShowToast("Pasta padrão alterada", "success");
        }
    }

    void BtnResetFolder_Click(object sender, RoutedEventArgs e)
    {
        Settings.DownloadFolder = "";
        OnShown();
        _shell.ShowToast("Voltou para a pasta Downloads do Windows", "info");
    }

    void Cookie_Click(object sender, RoutedEventArgs e)
    {
        var browser = (string)((RadioButton)sender).Tag;
        Settings.CookieBrowser = browser;
        _shell.ShowToast(browser == "" ? "Plano B desligado" : $"Plano B: cookies do {char.ToUpper(browser[0]) + browser[1..]}", "info");
    }

    async void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        await _shell.UpdateEngineNow();
        if (_shell.IsDevMode) await LoadVersion();
    }

    async void BtnInstall_Click(object sender, RoutedEventArgs e) =>
        await _shell.RunAsync(new[] { new RunRequest("install", null, null, null, null) }, "Instalando componentes…");

    async void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        bool yes = await _shell.ConfirmAsync("Desinstalar dependências?",
            "Isso roda \"winget uninstall\" para o yt-dlp e o FFmpeg. O Klipfy não vai conseguir baixar nem converter até você instalar de novo.",
            "Sim, desinstalar tudo");
        if (yes) await _shell.RunAsync(new[] { new RunRequest("uninstall", null, null, null, null) }, "Desinstalando…");
    }
}
