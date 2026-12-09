// =====================================================================================
// DownloadPage.xaml.cs  —  PÁGINA DO MÓDULO "BAIXAR"
// =====================================================================================
// Só cuida da TELA: lê os links, o formato e a pasta, e pede para a janela (IShell)
// rodar um RunRequest "web". Quem baixa de verdade é o DownloadEngine.
// =====================================================================================

using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Klipfy;

public partial class DownloadPage : UserControl, IShellPage
{
    readonly IShell _shell;

    internal DownloadPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _shell.StateChanged += UpdateState;   // a janela avisa quando fica ocupada/livre
        UpdateState();
        OnShown();
    }

    Brush B(string key) => (Brush)FindResource(key);

    public void OnShown() => TxtFolder.Text = FolderText();

    internal static string FolderText()
    {
        var f = Settings.DownloadFolder;
        return f == "" ? "Downloads (pasta padrão do Windows)" : f;
    }

    // Destino para o motor: pasta escolhida ("custom") ou Downloads do Windows ("downloads").
    internal static (string dest, string custom) MyFolder()
    {
        var f = Settings.DownloadFolder;
        return f != "" ? ("custom", f) : ("downloads", "");
    }

    void UpdateState()
    {
        BtnDownload.IsEnabled = _shell.IsFree;
        BtnDownload.Content = _shell.IsUpdating ? "Preparando o motor…" : "⬇   Baixar";
    }

    static string[] SplitLinks(string text) =>
        text.Split(new[] { '\r', '\n', ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);

    void TxtLinks_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtLinksHint.Visibility = TxtLinks.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        int n = SplitLinks(TxtLinks.Text).Length;
        TxtLinkCount.Text = n switch { 0 => "Nenhum link ainda", 1 => "1 link", _ => $"{n} links" };
        TxtLinkCount.Foreground = B("MutedBrush");
    }

    void TxtLinks_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            BtnDownload_Click(sender, e);
        }
    }

    void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Onde o Klipfy deve salvar?" };
        if (System.IO.Directory.Exists(Settings.DownloadFolder)) dlg.InitialDirectory = Settings.DownloadFolder;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) { Settings.DownloadFolder = dlg.FolderName; OnShown(); }
    }

    async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        if (!_shell.IsFree) return;
        if (SplitLinks(TxtLinks.Text).Length == 0)
        {
            TxtLinks.Focus();
            TxtLinkCount.Text = "Cole pelo menos um link 🙂";
            TxtLinkCount.Foreground = B("YellowBrush");
            return;
        }
        var fmt = PnlDlFormat.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "best";
        var (dest, custom) = MyFolder();
        bool ok = await _shell.RunAsync(new[] { new RunRequest("web", TxtLinks.Text, fmt, dest, custom) }, "Preparando a fila…");
        if (ok) TxtLinks.Clear();   // deu tudo certo: limpa a caixa para a próxima leva
    }

    /// <summary>Usado pelo botão "Tentar os que falharam": coloca os links e já começa.</summary>
    internal void StartWith(string links)
    {
        TxtLinks.Text = links;
        BtnDownload_Click(this, new RoutedEventArgs());
    }
}
