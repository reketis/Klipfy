// =====================================================================================
// UserWindow.xaml.cs  —  A "CASCA" DO MODO USUÁRIO
// =====================================================================================
// Responsabilidades (só estas):
//   1. Montar o menu lateral a partir do ToolRegistry e trocar a página mostrada.
//   2. Rodar os pedidos das páginas no motor (RunAsync) e mostrar o PAINEL DE ATIVIDADE.
//   3. Cuidar do motor: verificar, atualizar uma vez por dia, avisar as páginas (StateChanged).
// As páginas (Baixar, Converter, Ajustes...) falam com esta janela só pelo IShell.
//
// Mensagens do motor que viram tela aqui:
//   QUEUE  total            -> "Na fila: N"
//   ITEM   n|total|link     -> cria a linha do item ("Baixando…")
//   RESULT status|link|arq  -> atualiza a linha (✔ pronto, ✖ indisponível, ⏸ bloqueado…)
//   PROG   texto            -> barra e status ("45% • 3 MB/s • falta 00:20")
//   STEP/ERR (alguns)       -> status amigável
//   FOLDER                  -> pasta do botão "Abrir pasta"
// O resto (LOG, OK, WARN...) vai só para o arquivo de log.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Klipfy;

internal partial class UserWindow : Window, IShell
{
    // ---- Estado ----
    bool _busy;                          // tem tarefa rodando?
    bool _updating;                      // atualização automática do motor em andamento?
    string _engineText = "Verificando motor…";
    CancellationTokenSource? _cts;       // botão Cancelar
    string _lastFolder = "";             // pasta para o botão "Abrir pasta"
    string _lastError = "";              // último erro "de usuário" (link inválido etc.)
    string _currentConv = "";            // arquivo sendo convertido (linha da lista)

    // Páginas já criadas (cada página é criada uma vez e reaproveitada: mantém o que você digitou).
    readonly Dictionary<string, UserControl> _pages = new();
    readonly Dictionary<string, RadioButton> _navButtons = new();

    // Uma linha da lista de atividade: os 3 textos que mudam (ícone, nome, status).
    record Row(TextBlock Icon, TextBlock Name, TextBlock Status);
    readonly Dictionary<string, Row> _rows = new();   // chave = link (download) ou caminho (conversão)

    public UserWindow()
    {
        InitializeComponent();
        BuildMenu();
    }

    Brush B(string key) => (Brush)FindResource(key);

    // ================================================================== IShell (o contrato com as páginas)
    public bool IsFree => !_busy && !_updating;
    public bool IsUpdating => _updating;
    public string EngineText => _engineText;
    public event Action? StateChanged;

    void RaiseState()
    {
        BtnDevMode.IsEnabled = IsFree;
        BtnCancel.Visibility = _busy ? Visibility.Visible : Visibility.Collapsed;
        BtnCloseActivity.Visibility = _busy ? Visibility.Collapsed : Visibility.Visible;
        TxtEngine.Text = _engineText;
        StateChanged?.Invoke();
    }

    public void Navigate(string tag)
    {
        if (_navButtons.TryGetValue(tag, out var rb)) rb.IsChecked = true;   // dispara Nav_Checked
    }

    public async Task UpdateEngineNow()
    {
        bool ok = await RunAsync(new[] { new RunRequest("update", null, null, null, null) }, "Atualizando o motor…");
        if (ok) Settings.MarkUpdatedToday();
    }

    // ================================================================== menu e páginas
    void BuildMenu()
    {
        foreach (var tool in ToolRegistry.All)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("NavItem"),
                GroupName = "nav",
                Tag = tool.Tag,
                Content = tool.Label
            };
            rb.Checked += Nav_Checked;
            (tool.Bottom ? PnlNavBottom : PnlNav).Children.Add(rb);
            _navButtons[tool.Tag] = rb;
        }
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        var tag = (string)((RadioButton)sender).Tag;
        PageHost.Content = GetPage(tag);
        if (PageHost.Content is IShellPage p) p.OnShown();
    }

    UserControl GetPage(string tag)
    {
        if (!_pages.TryGetValue(tag, out var page))
        {
            var tool = ToolRegistry.All.First(t => t.Tag == tag);
            page = tool.Create(this);   // a página recebe a janela como IShell
            _pages[tag] = page;
        }
        return page;
    }

    // ================================================================== início / fim
    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Navigate(ToolRegistry.All[0].Tag);
        LogFile.Cleanup();
        await RefreshEngine();
        await AutoUpdate();
        RefreshRetry();
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => _cts?.Cancel();

    void BtnDevMode_Click(object sender, RoutedEventArgs e)
    {
        if (!IsFree) { MessageBox.Show(this, "Espere a tarefa atual terminar (ou cancele) para trocar de modo.", "Klipfy"); return; }
        App.SwitchMode("dev", this);
    }

    // ================================================================== motor (yt-dlp / ffmpeg)
    async Task RefreshEngine()
    {
        var (yt, ff) = await Task.Run(() => (Tools.Find("yt-dlp") != null, Tools.Find("ffmpeg") != null));
        _engineText = (yt && ff) ? "Motor pronto ✓"
                    : "Faltam componentes: " + string.Join(", ", new[] { yt ? null : "yt-dlp", ff ? null : "FFmpeg" }.Where(x => x != null)) +
                      ". Eles são instalados sozinhos no primeiro uso.";
        TxtEngine.Foreground = (yt && ff) ? B("GreenBrush") : B("YellowBrush");
        RaiseState();
    }

    // Atualiza o yt-dlp uma vez por dia, em silêncio. Enquanto atualiza, as páginas travam os
    // botões de ação (IsFree = false): trocar o yt-dlp.exe durante um download o quebraria.
    async Task AutoUpdate()
    {
        if (Settings.UpdatedToday || Tools.Find("yt-dlp") == null) return;
        _updating = true;
        _engineText = "Atualizando o motor…";
        RaiseState();
        var quiet = new Emitter((k, t) => Task.CompletedTask);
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
        if (!IsFree) return false;
        StartActivity(title);
        _busy = true;
        RaiseState();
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
                if (req.Operation == "local")
                    SetRow(_currentConv, ok ? "✔" : "✖", ok ? "Pronto" : "Falhou (detalhes no modo dev)", ok ? "GreenBrush" : "RedBrush");
                allOk &= ok;
            }
            FinishActivity(allOk);
        }
        catch (OperationCanceledException) { FinishActivity(false, cancelled: true); allOk = false; }
        catch (Exception ex) { _lastError = "Erro inesperado: " + ex.Message; FinishActivity(false); allOk = false; }
        finally
        {
            _busy = false;
            _cts?.Dispose();
            _cts = null;
            await RefreshEngine();   // também chama RaiseState
            RefreshRetry();
        }
        return allOk;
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
        _lastError = "";
    }

    void FinishActivity(bool ok, bool cancelled = false)
    {
        PbAct.IsIndeterminate = false;
        if (ok) PbAct.Value = 100;
        // Se houve um erro "de usuário", ele continua na tela; senão o status fica limpo.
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
        BtnRetry.Content = $"↻  Tentar os que falharam ({n})";
        BtnRetry.Visibility = n > 0 && !_busy ? Visibility.Visible : Visibility.Collapsed;
        if (n > 0) ActivityCard.Visibility = Visibility.Visible;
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
        return $"{DownloadEngine.Platform(url)}  •  {shortUrl}";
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
                int.TryParse(text, out var total);
                TxtActTitle.Text = total == 1 ? "Baixando 1 vídeo" : $"Na fila: {total} vídeos";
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
            // LOG, OK, WARN, FILE, DONE: só no log/arquivo. (FILE já vem dentro do RESULT nos downloads.)
        }
    }
}
