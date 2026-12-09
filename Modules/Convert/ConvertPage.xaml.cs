// =====================================================================================
// ConvertPage.xaml.cs  —  PÁGINA DO MÓDULO "CONVERTER"
// =====================================================================================
// Só cuida da TELA: arrastar e soltar, escolha de formato e destino. Para cada arquivo
// monta um RunRequest "local" e pede para a janela (IShell) rodar. Quem converte de
// verdade é o ConvertEngine (ffmpeg).
// =====================================================================================

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Klipfy;

public partial class ConvertPage : UserControl
{
    readonly IShell _shell;
    readonly List<string> _files = new();

    static readonly string[] MediaExt =
        { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv", ".m4v", ".ts", ".mp3", ".m4a", ".wav", ".aac", ".ogg", ".flac", ".opus" };

    internal ConvertPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _shell.StateChanged += UpdateState;
        UpdateState();
    }

    Brush B(string key) => (Brush)FindResource(key);

    void UpdateState() => BtnConvert.IsEnabled = _shell.IsFree;

    // ---------- arrastar e soltar ----------
    void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DropRect.Stroke = B("CyanBrush");
        e.Handled = true;
    }

    void DropZone_DragLeave(object sender, DragEventArgs e) => DropRect.Stroke = B("LineBrush");

    void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropRect.Stroke = B("LineBrush");
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddFiles(files);
    }

    void DropZone_Click(object sender, MouseButtonEventArgs e) => PickFiles();

    void PickFiles()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Escolha os arquivos para converter",
            Multiselect = true,
            Filter = "Vídeo e áudio|" + string.Join(";", MediaExt.Select(x => "*" + x)) + "|Todos os arquivos|*.*"
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) AddFiles(dlg.FileNames);
    }

    void AddFiles(IEnumerable<string> files)
    {
        foreach (var f in files)
            if (File.Exists(f) && !_files.Contains(f, System.StringComparer.OrdinalIgnoreCase)) _files.Add(f);
        PnlConvFiles.Children.Clear();
        foreach (var f in _files)
            PnlConvFiles.Children.Add(new TextBlock { Text = "🎞  " + Path.GetFileName(f), Margin = new Thickness(4, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis });
        BtnClearFiles.Visibility = _files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void BtnClearFiles_Click(object sender, RoutedEventArgs e) { _files.Clear(); AddFiles(System.Array.Empty<string>()); }

    // ---------- converter ----------
    async void BtnConvert_Click(object sender, RoutedEventArgs e)
    {
        if (!_shell.IsFree) return;
        if (_files.Count == 0) { PickFiles(); if (_files.Count == 0) return; }
        var fmt = PnlConvFormat.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "mp4";
        var (myDest, custom) = DownloadPage.MyFolder();
        string dest = RdConvNext.IsChecked == true ? "app" : myDest;
        // Um pedido por arquivo: o motor de conversão trabalha com um arquivo de cada vez.
        var reqs = _files.Select(f => new RunRequest("local", f, fmt, dest, custom)).ToArray();
        bool ok = await _shell.RunAsync(reqs, "Convertendo…");
        if (ok) BtnClearFiles_Click(sender, e);
    }
}
