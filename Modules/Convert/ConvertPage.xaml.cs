// =====================================================================================
// ConvertPage.xaml.cs  —  PÁGINA DO MÓDULO "CONVERTER"
// =====================================================================================
// Só cuida da TELA: arrastar e soltar, cards dos arquivos, formato e destino. Para cada
// arquivo monta um RunRequest "local" e pede para a janela (IShell) rodar. Quem converte
// de verdade é o ConvertEngine (ffmpeg).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Klipfy;

public partial class ConvertPage : UserControl, IShellPage, IAcceptsFiles
{
    readonly IShell _shell;
    readonly bool _ready;
    readonly List<string> _files = new();
    string _otherFolder = "";   // pasta escolhida em "Outra pasta…"

    static readonly string[] MediaExt =
        { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv", ".m4v", ".ts", ".mp3", ".m4a", ".wav", ".aac", ".ogg", ".flac", ".opus" };

    internal ConvertPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _ready = true;
        _shell.StateChanged += UpdateState;
        UpdateState();
        UpdateDestPreview();
    }

    Brush B(string key) => (Brush)FindResource(key);

    // ================================================================== IShellPage
    public string? ActivityTitle => "Processamento";
    public void OnShown() => UpdateDestPreview();
    public void PrimaryAction() => BtnConvert_Click(this, new RoutedEventArgs());

    void UpdateState()
    {
        var dev = _shell.IsDevMode ? Visibility.Visible : Visibility.Collapsed;
        DevHintMp4.Visibility = dev;
        DevHintCompact.Visibility = dev;
        UpdateButton();
    }

    static string SelectedTag(Panel p, string fallback) =>
        p.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? fallback;

    void Opt_Changed(object sender, RoutedEventArgs e) { if (_ready) UpdateButton(); }

    void UpdateButton()
    {
        if (!_ready) return;
        int n = _files.Count;
        TxtBtnMain.Text = n <= 1 ? "Converter" : $"Converter {n} arquivos";
        TxtBtnSub.Text = SelectedTag(PnlConvFormat, "mp4") switch
        {
            "compact" => "Comprimir • MP4 até 1080p",
            "mp3" => "Áudio MP3 • 320 kbps",
            "m4a" => "Áudio M4A • sem perdas",
            _ => "MP4 universal (H.264)"
        };
        if (n == 0) TxtBtnSub.Text = "escolha um arquivo";
        BtnConvert.IsEnabled = _shell.IsFree;
    }

    // ================================================================== arrastar e soltar
    void DropZone_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        DropRect.Stroke = B("AccentLineBrush");
        DropRect.Fill = B("AccentSoftBrush");
        e.Handled = true;
    }

    void DropZone_DragLeave(object sender, DragEventArgs e) { DropRect.Stroke = B("Line2Brush"); DropRect.Fill = B("PanelBrush"); }

    void DropZone_Drop(object sender, DragEventArgs e)
    {
        DropZone_DragLeave(sender, e);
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

    static string Size(long bytes)
    {
        double mb = bytes / 1024d / 1024d;
        return mb >= 1024 ? $"{mb / 1024:0.0} GB" : mb >= 1 ? $"{mb:0.0} MB" : $"{bytes / 1024d:0} KB";
    }

    /// <summary>Arquivos mandados por outra página (ex.: "Enviar para Converter" na Biblioteca).</summary>
    public void AcceptFiles(IEnumerable<string> files) => AddFiles(files);

    void AddFiles(IEnumerable<string> files)
    {
        foreach (var f in files)
            if (File.Exists(f) && !_files.Contains(f, StringComparer.OrdinalIgnoreCase)) _files.Add(f);
        RenderFiles();
    }

    // Um card por arquivo: ícone, nome, tamanho, extensão e botão de remover.
    void RenderFiles()
    {
        PnlConvFiles.Children.Clear();
        foreach (var f in _files)
        {
            var path = f;
            long len = 0;
            try { len = new FileInfo(f).Length; } catch { }
            bool audio = new[] { ".mp3", ".m4a", ".wav", ".aac", ".ogg", ".flac", ".opus" }.Contains(Path.GetExtension(f).ToLowerInvariant());

            var icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = B("Panel2Brush"), BorderBrush = B("Line2Brush"), BorderThickness = new Thickness(1) };
            icon.Child = new TextBlock { Text = audio ? "" : "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16, Foreground = B("AccentLineBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(icon, Dock.Left);

            var remove = new Button { Style = (Style)FindResource("SmallBtn"), Margin = new Thickness(0), Padding = new Thickness(9, 6, 9, 6), ToolTip = "Remover", VerticalAlignment = VerticalAlignment.Center };
            remove.Content = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12, Foreground = B("MutedBrush") };
            remove.Click += (s, e) => { _files.Remove(path); RenderFiles(); };
            DockPanel.SetDock(remove, Dock.Right);

            Border Pill(string text) => new()
            {
                Background = B("Panel2Brush"), BorderBrush = B("Line2Brush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(0, 0, 6, 0),
                Child = new TextBlock { Text = text, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 10.5, Foreground = B("MutedBrush") }
            };
            var pills = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            pills.Children.Add(Pill(Size(len)));
            pills.Children.Add(Pill(Path.GetExtension(f).TrimStart('.').ToUpperInvariant()));
            var info = new StackPanel { Margin = new Thickness(12, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = Path.GetFileName(f), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f });
            info.Children.Add(pills);

            var dock = new DockPanel();
            dock.Children.Add(icon);
            dock.Children.Add(remove);
            dock.Children.Add(info);
            PnlConvFiles.Children.Add(new Border
            {
                Background = B("PanelBrush"), BorderBrush = (Brush)new BrushConverter().ConvertFrom("#803B82F6")!, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), Child = dock
            });
        }
        BtnClearFiles.Visibility = _files.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton();
    }

    void BtnClearFiles_Click(object sender, RoutedEventArgs e) { _files.Clear(); RenderFiles(); }

    // ================================================================== destino
    void Dest_Changed(object sender, RoutedEventArgs e) { if (_ready) UpdateDestPreview(); }

    void RbOther_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Onde salvar os arquivos convertidos?" };
        if (Directory.Exists(_otherFolder)) dlg.InitialDirectory = _otherFolder;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true)
        {
            _otherFolder = dlg.FolderName;
            TxtOther.Text = Path.GetFileName(_otherFolder.TrimEnd('\\')) is { Length: > 0 } name ? name : _otherFolder;
        }
        else if (_otherFolder == "")
        {
            // Cancelou sem nunca ter escolhido: volta para "Junto do arquivo".
            PnlDest.Children.OfType<RadioButton>().First().IsChecked = true;
        }
        UpdateDestPreview();
    }

    (string dest, string custom) Destination() => SelectedTag(PnlDest, "next") switch
    {
        "mine" => DownloadPage.MyFolder(),
        "desktop" => ("desktop", ""),
        "other" when _otherFolder != "" => ("custom", _otherFolder),
        _ => ("app", "")
    };

    void UpdateDestPreview()
    {
        if (!_ready) return;
        TxtDestPreview.Text = SelectedTag(PnlDest, "next") switch
        {
            "mine" => DownloadPage.FolderText(),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "other" when _otherFolder != "" => _otherFolder,
            _ => "<pasta do arquivo>\\Downloads"
        };
    }

    // ================================================================== converter
    async void BtnConvert_Click(object sender, RoutedEventArgs e)
    {
        if (!_shell.IsFree) return;
        if (_files.Count == 0) { PickFiles(); if (_files.Count == 0) return; }
        var fmt = SelectedTag(PnlConvFormat, "mp4");
        var (dest, custom) = Destination();
        // Um pedido por arquivo: o motor de conversão trabalha com um arquivo de cada vez.
        var reqs = _files.Select(f => new RunRequest("local", f, fmt, dest, custom)).ToArray();
        bool ok = await _shell.RunAsync(reqs, "Convertendo…");
        if (ok) { _files.Clear(); RenderFiles(); }
    }
}
