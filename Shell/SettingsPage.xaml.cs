// =====================================================================================
// SettingsPage.xaml.cs  —  PÁGINA "AJUSTES"
// =====================================================================================
// Preferências gerais (valem para todos os módulos): pasta dos downloads, plano B com
// cookies e o motor (yt-dlp/ffmpeg). Tudo é salvo na hora em Settings (Core/Settings.cs).
// =====================================================================================

using System.Linq;
using System.Windows;
using System.Windows.Controls;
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

    public void OnShown() => TxtFolder.Text = DownloadPage.FolderText();

    void UpdateState()
    {
        TxtEngine.Text = _shell.EngineText;
        BtnUpdate.IsEnabled = _shell.IsFree;
        BtnInstall.IsEnabled = _shell.IsFree;
    }

    void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Onde o Klipfy deve salvar?" };
        if (System.IO.Directory.Exists(Settings.DownloadFolder)) dlg.InitialDirectory = Settings.DownloadFolder;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) { Settings.DownloadFolder = dlg.FolderName; OnShown(); }
    }

    void BtnResetFolder_Click(object sender, RoutedEventArgs e) { Settings.DownloadFolder = ""; OnShown(); }

    void Cookie_Click(object sender, RoutedEventArgs e) => Settings.CookieBrowser = (string)((RadioButton)sender).Tag;

    async void BtnUpdate_Click(object sender, RoutedEventArgs e) => await _shell.UpdateEngineNow();

    async void BtnInstall_Click(object sender, RoutedEventArgs e) =>
        await _shell.RunAsync(new[] { new RunRequest("install", null, null, null, null) }, "Instalando componentes…");
}
