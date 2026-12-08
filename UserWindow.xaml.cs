// =====================================================================================
// UserWindow.xaml.cs  —  A LÓGICA DA INTERFACE DO USUÁRIO (modo simples)
// =====================================================================================
// Usa o MESMO motor do modo dev (Jobs.Execute em Core.cs). A diferença é só como as
// mensagens são mostradas:
//   - modo dev:     tudo vira linha de log colorida (saída crua do yt-dlp/ffmpeg)
//   - modo usuário: só os eventos "estruturados" viram tela:
//        QUEUE  total            -> "Na fila: N"
//        ITEM   n|total|link     -> cria a linha do item ("Baixando…")
//        RESULT status|link|arq  -> atualiza a linha (✔ pronto, ✖ indisponível, ⏸ bloqueado…)
//        PROG   texto            -> barra de progresso e status ("45% • 3 MB/s • falta 00:20")
//        FILE / FOLDER / DONE    -> arquivos gerados, pasta, fim
//   O resto (LOG, STEP...) continua indo para o arquivo de log, mas não aparece aqui.
// =====================================================================================

using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Klipfy;

public partial class UserWindow : Window
{
    // ---- Estado ----
    bool _busy;                          // tem tarefa rodando?
    bool _updating;                      // atualização automática do motor em andamento?
    CancellationTokenSource? _cts;       // botão Cancelar
    string _lastFolder = "";             // pasta para o botão "Abrir pasta"
    readonly List<string> _convFiles = new();   // arquivos escolhidos na página Converter

    // Uma linha da lista de atividade: os 3 textos que mudam (ícone, nome, status).
    record Row(TextBlock Icon, TextBlock Name, TextBlock Status);
    readonly Dictionary<string, Row> _rows = new();   // chave = link (download) ou caminho (conversão)

    public UserWindow() => InitializeComponent();

    Brush B(string key) => (Brush)FindResource(key);

    // ================================================================== início
    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        NavDownload.IsChecked = true;
        ShowFolder();
        var cb = Settings.CookieBrowser;
        foreach (var rb in PnlCookies.Children.OfType<RadioButton>()) rb.IsChecked = (string)rb.Tag == cb;
        LogFile.Cleanup();
        await RefreshEngine();
        await AutoUpdate();
        RefreshRetry();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => _cts?.Cancel();

    // ================================================================== navegação
    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        var page = (string)((RadioButton)sender).Tag;
        PageDownload.Visibility = page == "download" ? Visibility.Visible : Visibility.Collapsed;
        PageConvert.Visibility = page == "convert" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
    }

    void BtnDevMode_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _updating) { MessageBox.Show(this, "Espere a tarefa atual terminar (ou cancele) para trocar de modo.", "Klipfy"); return; }
        App.SwitchMode("dev", this);
    }

    // ================================================================== motor (yt-dlp / ffmpeg)
    async Task RefreshEngine()
    {
        var (yt, ff) = await Task.Run(() => (Tools.Find("yt-dlp") != null, Tools.Find("ffmpeg") != null));
        string text = (yt && ff) ? "Motor pronto ✓"
                    : "Faltam componentes: " + string.Join(", ", new[] { yt ? null : "yt-dlp", ff ? null : "FFmpeg" }.Where(x => x != null)) +
                      ". Eles são instalados sozinhos no primeiro download.";
        TxtEngine.Text = text;
        TxtEngine2.Text = text;
        TxtEngine.Foreground = (yt && ff) ? B("GreenBrush") : B("YellowBrush");
    }

    // Atualiza o yt-dlp uma vez por dia, em silêncio (só o texto do rodapé muda).
    // Enquanto atualiza, os botões de ação ficam travados: trocar o yt-dlp.exe durante
    // um download quebraria o download.
    async Task AutoUpdate()
    {
        if (Settings.UpdatedToday || Tools.Find("yt-dlp") == null) return;
        _updating = true;
        UpdateButtons();
        TxtEngine.Text = "Atualizando o motor…";
        var quiet = new Emitter((k, t) => Task.CompletedTask);
        bool ok = false;
        try { ok = await Task.Run(() => Jobs.Execute(new RunRequest("update", null, null, null, null), quiet, CancellationToken.None)); }
        catch { }
        if (ok) Settings.MarkUpdatedToday();
        _updating = false;
        UpdateButtons();
        await RefreshEngine();
        if (!ok) TxtEngine.Text += " (não consegui atualizar agora; tento de novo na próxima vez)";
    }

    async void BtnUpdate_Click(object sender, RoutedEventArgs e)
    {
        bool ok = await RunAsync(new[] { new RunRequest("update", null, null, null, null) }, "Atualizando o motor…");
        if (ok) Settings.MarkUpdatedToday();
    }

    async void BtnInstall_Click(object sender, RoutedEventArgs e) =>
        await RunAsync(new[] { new RunRequest("install", null, null, null, null) }, "Instalando componentes…");

    // ================================================================== pasta de destino
    void ShowFolder()
    {
        var f = Settings.DownloadFolder;
        var text = f == "" ? "Downloads (pasta padrão do Windows)" : f;
        TxtFolder.Text = text;
        TxtFolder2.Text = text;
    }

    void BtnPickFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Onde o Klipfy deve salvar?" };
        if (Directory.Exists(Settings.DownloadFolder)) dlg.InitialDirectory = Settings.DownloadFolder;
        if (dlg.ShowDialog(this) == true) { Settings.DownloadFolder = dlg.FolderName; ShowFolder(); }
    }

    void BtnResetFolder_Click(object sender, RoutedEventArgs e) { Settings.DownloadFolder = ""; ShowFolder(); }

    // Destino para o motor: pasta escolhida ("custom") ou Downloads do Windows ("downloads").
    (string dest, string custom) MyFolder()
    {
        var f = Settings.DownloadFolder;
        return f != "" ? ("custom", f) : ("downloads", "");
    }

    void Cookie_Click(object sender, RoutedEventArgs e) => Settings.CookieBrowser = (string)((RadioButton)sender).Tag;

    // ================================================================== página BAIXAR
    static string[] SplitLinks(string text) =>
        text.Split(new[] { '\r', '\n', ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);

    void TxtLinks_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtLinksHint.Visibility = TxtLinks.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        int n = SplitLinks(TxtLinks.Text).Length;
        TxtLinkCount.Text = n switch { 0 => "Nenhum link ainda", 1 => "1 link", _ => $"{n} links" };
    }

    void TxtLinks_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            BtnDownload_Click(sender, e);
        }
    }

    async void BtnDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _updating) return;
        if (SplitLinks(TxtLinks.Text).Length == 0) { TxtLinks.Focus(); TxtLinkCount.Text = "Cole pelo menos um link 🙂"; TxtLinkCount.Foreground = B("YellowBrush"); return; }
        TxtLinkCount.Foreground = B("MutedBrush");
        var fmt = PnlDlFormat.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "best";
        var (dest, custom) = MyFolder();
        bool ok = await RunAsync(new[] { new RunRequest("web", TxtLinks.Text, fmt, dest, custom) }, "Preparando a fila…");
        if (ok) TxtLinks.Clear();   // deu tudo certo: limpa a caixa para a próxima leva
    }

    void BtnRetry_Click(object sender, RoutedEventArgs e)
    {
        try { TxtLinks.Text = File.ReadAllText(Jobs.FailedPath()); } catch { RefreshRetry(); return; }
        NavDownload.IsChecked = true;
        BtnDownload_Click(sender, e);
    }

    void RefreshRetry()
    {
        int n = 0;
        try { var p = Jobs.FailedPath(); if (File.Exists(p)) n = File.ReadAllLines(p).Count(l => l.Trim().Length > 0); } catch { }
        BtnRetry.Content = $"↻  Tentar os que falharam ({n})";
        BtnRetry.Visibility = n > 0 && !_busy ? Visibility.Visible : Visibility.Collapsed;
        if (n > 0) ActivityCard.Visibility = Visibility.Visible;
    }

    // ================================================================== página CONVERTER
    static readonly string[] MediaExt =
        { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".flv", ".wmv", ".m4v", ".ts", ".mp3", ".m4a", ".wav", ".aac", ".ogg", ".flac", ".opus" };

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
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddConvFiles(files);
    }

    void DropZone_Click(object sender, MouseButtonEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Escolha os arquivos para converter",
            Multiselect = true,
            Filter = "Vídeo e áudio|" + string.Join(";", MediaExt.Select(x => "*" + x)) + "|Todos os arquivos|*.*"
        };
        if (dlg.ShowDialog(this) == true) AddConvFiles(dlg.FileNames);
    }

    void AddConvFiles(IEnumerable<string> files)
    {
        foreach (var f in files)
            if (File.Exists(f) && !_convFiles.Contains(f, System.StringComparer.OrdinalIgnoreCase)) _convFiles.Add(f);
        PnlConvFiles.Children.Clear();
        foreach (var f in _convFiles)
            PnlConvFiles.Children.Add(new TextBlock { Text = "🎞  " + Path.GetFileName(f), Margin = new Thickness(4, 2, 0, 2), TextTrimming = TextTrimming.CharacterEllipsis });
        BtnClearFiles.Visibility = _convFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void BtnClearFiles_Click(object sender, RoutedEventArgs e) { _convFiles.Clear(); AddConvFiles(System.Array.Empty<string>()); }

    async void BtnConvert_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _updating) return;
        if (_convFiles.Count == 0) { DropZone_Click(sender, null!); if (_convFiles.Count == 0) return; }
        var fmt = PnlConvFormat.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? "mp4";
        var (myDest, custom) = MyFolder();
        string dest = RdConvNext.IsChecked == true ? "app" : myDest;
        // Um pedido por arquivo: o motor de conversão trabalha com um arquivo de cada vez.
        var reqs = _convFiles.Select(f => new RunRequest("local", f, fmt, dest, custom)).ToArray();
        bool ok = await RunAsync(reqs, "Convertendo…");
        if (ok) BtnClearFiles_Click(sender, e);
    }

    // ================================================================== execução
    // Roda um ou mais pedidos em sequência, ligando o motor ao painel de atividade.
    async Task<bool> RunAsync(RunRequest[] reqs, string title)
    {
        if (_busy || _updating) return false;
        StartActivity(title);
        _busy = true;
        UpdateButtons();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var o = new Emitter((k, t) => Dispatcher.InvokeAsync(() => Handle(k, t)).Task);

        bool allOk = true;
        try
        {
            for (int i = 0; i < reqs.Length; i++)
            {
                var req = reqs[i];
                // Conversão: cada arquivo vira uma linha da lista.
                if (req.Operation == "local")
                {
                    _currentConv = req.Input ?? "";
                    AddRow(_currentConv, Path.GetFileName(_currentConv), "⏳", "Convertendo…", "MutedBrush");
                    TxtActTitle.Text = reqs.Length > 1 ? $"Convertendo {i + 1} de {reqs.Length}" : "Convertendo…";
                }
                bool ok = await Task.Run(() => Jobs.Execute(req, o, ct));
                if (req.Operation == "local") SetRow(_currentConv, ok ? "✔" : "✖", ok ? "Pronto" : "Falhou (detalhes no modo dev)", ok ? "GreenBrush" : "RedBrush");
                allOk &= ok;
            }
            FinishActivity(allOk);
        }
        catch (System.OperationCanceledException) { FinishActivity(false, cancelled: true); allOk = false; }
        catch (System.Exception ex) { _lastError = "Erro inesperado: " + ex.Message; FinishActivity(false); allOk = false; }
        finally
        {
            _busy = false;
            _cts?.Dispose();
            _cts = null;
            UpdateButtons();
            await RefreshEngine();
            RefreshRetry();
        }
        return allOk;
    }

    string _currentConv = "";
    int _queueTotal;
    string _lastError = "";   // último erro "de usuário" (link inválido etc.), mostrado no fim

    void UpdateButtons()
    {
        bool free = !_busy && !_updating;
        BtnDownload.IsEnabled = free;
        BtnConvert.IsEnabled = free;
        BtnUpdate.IsEnabled = free;
        BtnInstall.IsEnabled = free;
        BtnDevMode.IsEnabled = free;
        BtnDownload.Content = _updating ? "Preparando o motor…" : "⬇   Baixar";
        BtnCancel.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        BtnCloseActivity.Visibility = _busy ? Visibility.Collapsed : Visibility.Visible;
    }

    void StartActivity(string title)
    {
        ActivityCard.Visibility = Visibility.Visible;
        TxtActTitle.Text = title;
        TxtActStatus.Text = "";
        TxtActStatus.Foreground = B("MutedBrush");
        TxtSummary.Visibility = Visibility.Collapsed;
        BtnOpen.Visibility = Visibility.Collapsed;
        BtnRetry.Visibility = Visibility.Collapsed;
        PbAct.Value = 0;
        PbAct.IsIndeterminate = true;
        PnlItems.Children.Clear();
        _rows.Clear();
        _lastFolder = "";
        _queueTotal = 0;
        _lastError = "";
    }

    void FinishActivity(bool ok, bool cancelled = false)
    {
        PbAct.IsIndeterminate = false;
        PbAct.Value = ok ? 100 : PbAct.Value;
        // Se houve um erro "de usuário", ele fica na tela; senão limpa o status.
        TxtActStatus.Text = _lastError;
        TxtActStatus.Foreground = B("RedBrush");

        // Conta os resultados pelos ícones das linhas.
        int done = 0, skipped = 0, bad = 0, retry = 0;
        foreach (var r in _rows.Values)
            switch (r.Icon.Text)
            {
                case "✔": done++; break;
                case "↷": skipped++; break;
                case "✖": bad++; break;
                default: retry++; break;   // ⏸, ! ou ⏳ (não terminou)
            }

        if (cancelled) TxtActTitle.Text = "Cancelado";
        else if (_rows.Count == 0) TxtActTitle.Text = ok ? "Pronto ✔" : "Não deu certo";
        else TxtActTitle.Text = (bad + retry) == 0 ? "Tudo pronto ✔" : "Terminou com alguns problemas";

        if (_rows.Count > 0)
        {
            var parts = new List<string>();
            if (done > 0) parts.Add($"✔ {done} pronto(s)");
            if (skipped > 0) parts.Add($"↷ {skipped} já existia(m)");
            if (bad > 0) parts.Add($"✖ {bad} indisponível(is)");
            if (retry > 0) parts.Add($"⏸ {retry} para tentar mais tarde");
            TxtSummary.Text = string.Join("     ", parts);
            TxtSummary.Visibility = Visibility.Visible;
        }
        if (Directory.Exists(_lastFolder)) BtnOpen.Visibility = Visibility.Visible;
    }

    void BtnCancel_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    void BtnCloseActivity_Click(object sender, RoutedEventArgs e) => ActivityCard.Visibility = Visibility.Collapsed;

    void BtnOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_lastFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastFolder}\"") { UseShellExecute = true });
    }

    // ================================================================== linhas da lista
    void AddRow(string key, string name, string icon, string status, string brush)
    {
        if (_rows.ContainsKey(key)) { SetRow(key, icon, status, brush); return; }
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ti = new TextBlock { Text = icon, Foreground = B(brush) };
        var tn = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
        var ts = new TextBlock { Text = status, Foreground = B(brush), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tn, 1);
        Grid.SetColumn(ts, 2);
        g.Children.Add(ti); g.Children.Add(tn); g.Children.Add(ts);
        PnlItems.Children.Add(g);
        _rows[key] = new Row(ti, tn, ts);
        g.BringIntoView();
    }

    void SetRow(string key, string icon, string status, string brush, string? name = null)
    {
        if (!_rows.TryGetValue(key, out var r)) return;
        r.Icon.Text = icon;
        r.Icon.Foreground = B(brush);
        r.Status.Text = status;
        r.Status.Foreground = B(brush);
        if (name != null) r.Name.Text = name;
    }

    // Nome amigável para um link antes de saber o título: "YouTube • youtu.be/abc".
    static string Pretty(string url)
    {
        var shortUrl = Regex.Replace(url, @"^https?://(www\.)?", "");
        if (shortUrl.Length > 70) shortUrl = shortUrl[..70] + "…";
        return $"{Jobs.Platform(url)}  •  {shortUrl}";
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

    void Handle(string kind, string text)
    {
        switch (kind)
        {
            case "QUEUE":
                int.TryParse(text, out _queueTotal);
                TxtActTitle.Text = _queueTotal == 1 ? "Baixando 1 vídeo" : $"Na fila: {_queueTotal} vídeos";
                break;

            case "ITEM":
            {
                var p = text.Split('|', 3);
                if (p.Length < 3) break;
                TxtActTitle.Text = p[1] == "1" ? "Baixando…" : $"Baixando {p[0]} de {p[1]}";
                AddRow(p[2], Pretty(p[2]), "⏳", "Baixando…", "CyanBrush");
                PbAct.IsIndeterminate = true;
                break;
            }

            case "RESULT":
            {
                var p = text.Split('|', 3);
                if (p.Length < 3) break;
                string? name = p[2] != "" ? TitleFromFile(p[2]) : null;
                switch (p[0])
                {
                    case "Ok": SetRow(p[1], "✔", "Pronto", "GreenBrush", name); break;
                    case "Skipped": SetRow(p[1], "↷", "Já tinha baixado", "MutedBrush", name); break;
                    case "Unavailable": SetRow(p[1], "✖", "Indisponível", "RedBrush"); break;
                    case "Blocked": SetRow(p[1], "⏸", "Bloqueado • vou tentar de novo", "YellowBrush"); break;
                    default: SetRow(p[1], "!", "Falhou • vou tentar de novo", "YellowBrush"); break;
                }
                break;
            }

            case "PROG":
                if (text.StartsWith("⏸"))
                {
                    // Pausa anti-bloqueio: mostra a contagem.
                    TxtActStatus.Text = text;
                    TxtActStatus.Foreground = B("YellowBrush");
                    PbAct.IsIndeterminate = true;
                    break;
                }
                TxtActStatus.Foreground = B("MutedBrush");
                var m = PctRx.Match(text);
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                                                 System.Globalization.CultureInfo.InvariantCulture, out var pct))
                {
                    PbAct.IsIndeterminate = false;
                    PbAct.Value = pct;
                    var parts = new List<string> { $"{pct:0}%" };
                    var sp = SpeedRx.Match(text); if (sp.Success && !sp.Groups[1].Value.StartsWith("Unknown")) parts.Add(sp.Groups[1].Value.Replace("iB", "B"));
                    var eta = EtaRx.Match(text); if (eta.Success && !eta.Groups[1].Value.StartsWith("Unknown")) parts.Add("falta " + eta.Groups[1].Value);
                    TxtActStatus.Text = string.Join("  •  ", parts);
                }
                else TxtActStatus.Text = "Processando…";   // linhas do ffmpeg (frame=..., size=...)
                break;

            case "STEP":
                // Só algumas etapas interessam ao usuário.
                if (text.StartsWith("Lendo a playlist")) TxtActStatus.Text = "Lendo a playlist…";
                else if (text.StartsWith("Convertendo para H.264")) TxtActStatus.Text = "Ajustando o vídeo para abrir em qualquer aparelho…";
                else if (text.StartsWith("Repescagem")) TxtActTitle.Text = "Tentando de novo os que falharam…";
                else if (text.StartsWith("Pausa encerrada")) TxtActStatus.Text = "Continuando…";
                break;

            case "ERR":
                // Erros "de usuário" (link inválido, arquivo não encontrado...). Erros técnicos ficam no log.
                if (!text.StartsWith("O processo terminou")) { _lastError = text; TxtActStatus.Text = text; TxtActStatus.Foreground = B("RedBrush"); }
                break;

            case "FOLDER": _lastFolder = text; break;
            case "DONE": break;
            // LOG, OK, WARN, FILE: só no log/arquivo. (FILE já vem dentro do RESULT nos downloads.)
        }
    }
}
