// =====================================================================================
// LibraryPage.xaml.cs  —  PÁGINA "BIBLIOTECA"
// =====================================================================================
// Só cuida da TELA. Quem procura arquivos, faz miniaturas e guarda tudo é o Library.cs.
//
// ORGANIZAÇÃO POR PASTA (como séries e temporadas na Netflix):
//   Cada pasta da biblioteca vira uma "coleção" e as subpastas viram "temporadas".
//   A árvore é montada aqui na tela a partir do caminho de cada arquivo (LibNode).
//   Ex.: D:\Cursos\Um Realizando\Jogos multiplayer\Aula 01.mp4
//        Início -> [Um Realizando] -> [Jogos multiplayer • 12 vídeos] -> Aula 01, Aula 02...
//
// SELEÇÃO: Ctrl+clique (ou a bolinha no canto) marca vídeos. Com algo marcado, um clique simples
// também marca. Shift+clique marca um intervalo. A barra de baixo manda tudo para o Converter.
// ARRASTAR: dá para arrastar vídeos da Biblioteca para o Explorer, o WhatsApp, um editor...
//
// Por que montar "linhas de cards" em vez de uma grade simples? Porque a lista virtualizada
// do WPF só sabe virtualizar UMA coluna. Cada item da lista é uma linha inteira de cards.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Klipfy;

// ================================================================== itens da grade
/// <summary>Título de seção.</summary>
public sealed class LibHeaderRow
{
    public string Title { get; init; } = "";
    public string Sub { get; init; } = "";
    public string Right { get; init; } = "";
    public double Size { get; init; } = 16;
    public bool HasSub => Sub.Length > 0;
}

/// <summary>Uma linha com vários cards de vídeo/música.</summary>
public sealed class LibCardRow
{
    public List<LibCard> Cards { get; init; } = new();
}

/// <summary>Uma linha com várias pastas.</summary>
public sealed class LibFolderRow
{
    public List<LibFolderTile> Tiles { get; init; } = new();
}

/// <summary>Um nó da árvore de pastas (uma coleção ou uma subpasta).</summary>
sealed class LibNode
{
    public string Key = "";        // ex.: "f3/Jogos multiplayer/Parte 2"
    public string Name = "";
    public LibNode? Parent;
    public string? FullPath;       // caminho no disco (null = disco desconectado)
    public bool Offline;
    public readonly Dictionary<string, LibNode> Children = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<MediaItem> Files = new();
    public int Videos, Audios, Folders;
    public int Total => Videos + Audios;

    public IEnumerable<MediaItem> AllItems() => Files.Concat(Children.Values.SelectMany(c => c.AllItems()));

    public void Count()
    {
        Videos = Files.Count(f => !f.IsAudio);
        Audios = Files.Count(f => f.IsAudio);
        Folders = Children.Count;
        foreach (var c in Children.Values)
        {
            c.Count();
            Videos += c.Videos;
            Audios += c.Audios;
        }
    }

    public string CountText()
    {
        var parts = new List<string>();
        if (Videos > 0) parts.Add(Videos == 1 ? "1 vídeo" : $"{Videos} vídeos");
        if (Audios > 0) parts.Add(Audios == 1 ? "1 música" : $"{Audios} músicas");
        if (Folders > 0) parts.Add(Folders == 1 ? "1 pasta" : $"{Folders} pastas");
        return string.Join(" • ", parts);
    }
}

/// <summary>O card de uma pasta.</summary>
public sealed class LibFolderTile
{
    internal LibNode Node { get; }
    readonly List<MediaItem> _coverCandidates;

    internal LibFolderTile(LibNode node, double width)
    {
        Node = node;
        Width = width;
        // Capa = a miniatura do primeiro vídeo (na ordem dos episódios) que já tiver miniatura.
        _coverCandidates = node.AllItems().OrderBy(m => Path.GetFileName(m.RelPath), NaturalComparer.Instance).Take(40).ToList();
    }

    public double Width { get; }
    public double ThumbHeight => Math.Round(Width * 9 / 16) + 8;
    public string Name => Node.Name;
    public string Meta => Node.Offline ? "Disco desconectado • " + Node.CountText() : Node.CountText();
    public string Count => Node.Total.ToString();
    public bool IsOffline => Node.Offline;
    public double CardOpacity => Node.Offline ? 0.55 : 1;
    public string Tooltip => Node.FullPath ?? Node.Name;
    public string Key => Node.Key;

    public ImageSource? Thumb
    {
        get
        {
            foreach (var m in _coverCandidates)
                if (File.Exists(m.ThumbPath)) return LibCard.LoadThumb(m.ThumbPath);
            return null;
        }
    }
}

/// <summary>O "modelo de tela" de um card (o que a XAML mostra via {Binding}).</summary>
public sealed class LibCard : INotifyPropertyChanged
{
    internal MediaItem Item { get; private set; }
    bool _thumbKnown, _selected, _showCheck;

    internal LibCard(MediaItem item) { Item = item; _thumbKnown = File.Exists(item.ThumbPath); }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Recebe a ficha atualizada. Só redesenha o card se algo que aparece mudou.</summary>
    internal void Update(MediaItem m)
    {
        var old = Item;
        Item = m;
        bool thumbNow = _thumbKnown || File.Exists(m.ThumbPath);
        bool changed = thumbNow != _thumbKnown || old.Duration != m.Duration || old.Position != m.Position ||
                       old.Watched != m.Watched || old.Online != m.Online || old.Title != m.Title || old.Platform != m.Platform ||
                       old.Height != m.Height;
        _thumbKnown = thumbNow;
        if (changed) Notify(string.Empty);   // "" = todas as propriedades
    }

    public double Width { get; set; } = 220;
    /// <summary>Mostra o nome da pasta nos detalhes (nas visões "Tudo junto" e na busca).</summary>
    public bool ShowFolder { get; set; }

    public bool IsSelected { get => _selected; set { if (_selected != value) { _selected = value; Notify(nameof(IsSelected)); } } }
    public bool ShowCheck { get => _showCheck; set { if (_showCheck != value) { _showCheck = value; Notify(nameof(ShowCheck)); } } }

    public double ThumbHeight => Math.Round(Width * 9 / 16);
    public string Title => Item.Title;
    public string Platform => Item.Platform == "Local" ? (Item.IsAudio ? "Música" : "Vídeo") : Item.Platform;
    public string FallbackIcon => Item.IsAudio ? "\uE8D6" : "\uE714";
    public bool IsOffline => !Item.Online;
    public double CardOpacity => Item.Online ? 1 : 0.55;
    public bool Watched => Item.Watched;
    public bool HasDuration => Item.Duration > 0;
    public string DurationText => LibraryPage.FormatTime(Item.Duration);
    public bool ShowProgress => !Item.Watched && Item.Position > 5 && Item.Duration > 0;
    public double ProgressWidth => Item.Duration > 0 ? Math.Clamp(Item.Position / Item.Duration, 0, 1) * Width : 0;
    public string Tooltip => Item.Title + "\n" + (Item.Online ? Item.FullPath : $"{Item.RelPath}  (disco \"{Item.VolumeLabel}\" desconectado)");

    public Brush PlatformBrush => (Brush)Application.Current.FindResource(Item.Platform switch
    {
        "YouTube" => "YouTubeTextBrush",
        "TikTok" => "CyanBrush",
        "Instagram" => "InstagramTextBrush",
        "Facebook" => "AccentTextBrush",
        "Local" => "MutedBrush",
        _ => "TextBrush"
    });

    public string Meta
    {
        get
        {
            var parts = new List<string>();
            if (ShowFolder) parts.Add(LibraryPage.FolderOf(Item));
            if (!Item.Online) parts.Add("Offline • " + Item.VolumeLabel);
            if (Item.Height > 0) parts.Add(Item.Height >= 2160 ? "4K" : Item.Height + "p");
            else if (Item.IsAudio) parts.Add(Item.Ext.ToUpperInvariant());
            if (Item.Size > 0) parts.Add(Jobs.FormatBytes(Item.Size));
            return string.Join(" • ", parts.Where(p => p.Length > 0));
        }
    }

    /// <summary>Miniatura. Lida em segundo plano (IsAsync na XAML), por isso precisa do Freeze.</summary>
    public ImageSource? Thumb => File.Exists(Item.ThumbPath) ? LoadThumb(Item.ThumbPath) : null;

    internal static ImageSource? LoadThumb(string file)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;               // lê e solta o arquivo
            bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;  // pega a versão nova se mudou
            bi.DecodePixelWidth = 360;                                 // não precisa da imagem gigante
            bi.UriSource = new Uri(file);
            bi.EndInit();
            bi.Freeze();   // Freeze = pode ser usada por outra thread (a da tela)
            return bi;
        }
        catch { return null; }
    }
}

/// <summary>Ordena como uma pessoa ordenaria: "Ep 2" antes de "Ep 10".</summary>
sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                int c = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}

// ================================================================== a página
public partial class LibraryPage : UserControl, IShellPage
{
    readonly IShell _shell;
    readonly bool _ready;
    List<MediaItem> _all = new();
    List<FolderRow> _folders = new();
    readonly Dictionary<string, LibCard> _cards = new();
    readonly HashSet<string> _selected = new();
    List<MediaItem> _visible = new();      // os vídeos da tela, na ordem (para Shift+clique e "Todos")
    string? _path;                         // pasta aberta (Key do LibNode); null = início
    string _layoutKey = "";
    readonly DispatcherTimer _reloadTimer, _searchTimer;
    bool _dirty = true;

    // arrastar / clicar
    Point _downPos;
    LibCard? _downCard;
    bool _dragging;
    string? _lastClickedId;

    const double MinCard = 210, Gap = 14;

    internal LibraryPage(IShell shell)
    {
        _shell = shell;
        InitializeComponent();
        _ready = true;

        // Library avisa de outra thread: o Dispatcher traz o aviso para a thread da tela.
        _reloadTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _reloadTimer.Tick += (_, _) => { _reloadTimer.Stop(); _ = Reload(); };
        _searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); BuildRows(keepScroll: false); };

        Library.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible) { _reloadTimer.Stop(); _reloadTimer.Start(); }
            else _dirty = true;
        });
        Library.StatusChanged += () => Dispatcher.InvokeAsync(UpdateStatus);
        IsVisibleChanged += (_, _) => { if (IsVisible && _dirty) _ = Reload(); };
    }

    // ================================================================== IShellPage
    public string? ActivityTitle => null;   // página larga, sem o painel de fila
    public void OnShown() { _ = Reload(); UpdateStatus(); }
    public void PrimaryAction() { TxtSearch.Focus(); }

    // ================================================================== dados
    async Task Reload()
    {
        _dirty = false;
        var (items, folders) = await Task.Run(() =>
        {
            try { return (Library.Items(), Library.IsStarted ? Library.Db.Folders() : new List<FolderRow>()); }
            catch { return (new List<MediaItem>(), new List<FolderRow>()); }
        });
        _all = items;
        _folders = folders;
        // Some da seleção o que não existe mais
        var ids = _all.Select(m => m.Id).ToHashSet();
        _selected.RemoveWhere(id => !ids.Contains(id));
        BuildRows(keepScroll: true);
        UpdateStats();
        UpdateSelectionUI();
    }

    void UpdateStats()
    {
        if (!Library.IsStarted) return;
        try
        {
            var s = Library.Db.Stats();
            TxtStats.Text = s.total == 0
                ? "Tudo o que você baixou e os vídeos do seu PC, organizados por pasta."
                : $"{s.videos} vídeos • {s.audios} músicas • {Jobs.FormatBytes(s.bytes)}";
        }
        catch { }
    }

    void UpdateStatus()
    {
        var busy = Library.IsScanning || Library.Status.StartsWith("Preparando");
        PnlScanning.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TxtStatus.Text = Library.Status;
        BtnRescan.IsEnabled = !Library.IsScanning;
    }

    static string Selected(Panel p, string fallback) =>
        p.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string ?? fallback;

    void Filter_Changed(object sender, RoutedEventArgs e) { if (_ready) BuildRows(keepScroll: false); }
    void View_Changed(object sender, RoutedEventArgs e) { if (_ready) { _path = null; BuildRows(keepScroll: false); } }

    void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        TxtSearchHint.Visibility = TxtSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    void GridHost_SizeChanged(object sender, SizeChangedEventArgs e) { if (_ready && e.WidthChanged) BuildRows(keepScroll: true); }

    // ================================================================== árvore de pastas
    /// <summary>"child" está dentro de "parent"? (caminhos sem a letra do disco; "" = disco inteiro)</summary>
    static bool IsInside(string child, string parent) =>
        parent == "" ||
        child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    static readonly char[] Seps = { '\\', '/' };

    /// <summary>Nome da pasta onde o arquivo está (ex.: "Jogos multiplayer").</summary>
    internal static string FolderOf(MediaItem m)
    {
        var parts = m.RelPath.Split(Seps, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[^2] : m.VolumeLabel;
    }

    /// <summary>Monta as coleções (uma por pasta da biblioteca) com as subpastas dentro.</summary>
    List<LibNode> BuildTree(IEnumerable<MediaItem> items)
    {
        var roots = new Dictionary<string, LibNode>();
        // As pastas mais "fundas" primeiro: um arquivo pertence à pasta vigiada mais específica.
        var folders = _folders.OrderByDescending(f => f.RelPath.Length).ToList();

        foreach (var m in items)
        {
            var f = folders.FirstOrDefault(x => x.VolumeId == m.VolumeId && IsInside(m.RelPath, x.RelPath));
            LibNode root;
            string[] segs;
            if (f != null)
            {
                var key = "f" + f.Id;
                if (roots.TryGetValue(key, out var existing)) root = existing;
                else
                {
                    var name = f.RelPath == "" ? $"Disco {f.Root.TrimEnd('\\')} ({f.VolumeLabel})" : f.RelPath.Split(Seps, StringSplitOptions.RemoveEmptyEntries).Last();
                    roots[key] = root = new LibNode { Key = key, Name = name, FullPath = f.Online ? f.FullPath : null, Offline = !f.Online };
                }
                var sub = m.RelPath.Substring(Math.Min(f.RelPath.Length, m.RelPath.Length)).TrimStart(Seps);
                var parts = sub.Split(Seps, StringSplitOptions.RemoveEmptyEntries);
                segs = parts.Take(Math.Max(0, parts.Length - 1)).ToArray();   // tira o nome do arquivo
            }
            else
            {
                // Fora das pastas vigiadas (ex.: baixado para outro lugar): a própria pasta do arquivo vira a coleção.
                var parts = m.RelPath.Split(Seps, StringSplitOptions.RemoveEmptyEntries);
                var parentRel = string.Join("\\", parts.Take(Math.Max(0, parts.Length - 1)));
                var key = $"d{m.VolumeId}:{parentRel}";
                if (roots.TryGetValue(key, out var existing)) root = existing;
                else
                {
                    var name = parentRel == "" ? m.VolumeLabel : parentRel.Split('\\').Last();
                    roots[key] = root = new LibNode { Key = key, Name = name, FullPath = m.Online ? Path.Combine(m.Root, parentRel) : null, Offline = !m.Online };
                }
                segs = Array.Empty<string>();
            }

            var node = root;
            foreach (var s in segs)
            {
                if (!node.Children.TryGetValue(s, out var child))
                {
                    node.Children[s] = child = new LibNode
                    {
                        Key = node.Key + "/" + s, Name = s, Parent = node, Offline = node.Offline,
                        FullPath = node.FullPath == null ? null : Path.Combine(node.FullPath, s)
                    };
                }
                node = child;
            }
            node.Files.Add(m);
        }

        foreach (var r in roots.Values) r.Count();
        return roots.Values.Where(r => r.Total > 0).OrderBy(r => r.Name, NaturalComparer.Instance).ToList();
    }

    static LibNode? FindNode(List<LibNode> roots, string? key)
    {
        if (key == null) return null;
        var parts = key.Split('/');
        var node = roots.FirstOrDefault(r => r.Key == parts[0]);
        for (int i = 1; node != null && i < parts.Length; i++)
            node = node.Children.TryGetValue(parts[i], out var c) ? c : null;
        return node;
    }

    // ================================================================== grade
    IEnumerable<MediaItem> Sort(IEnumerable<MediaItem> list, string sort) => sort switch
    {
        "recent" => list.OrderByDescending(m => m.Online).ThenByDescending(m => m.AddedAt),
        "size" => list.OrderByDescending(m => m.Size),
        "long" => list.OrderByDescending(m => m.Duration),
        _ => list.OrderBy(m => Path.GetFileName(m.RelPath), NaturalComparer.Instance)   // "Por nome"
    };

    void BuildRows(bool keepScroll)
    {
        if (!_ready) return;
        var view = Selected(PnlView, "folders");
        var kind = Selected(PnlKind, "all");
        var origin = Selected(PnlOrigin, "all");
        var sort = Selected(PnlSort, "auto");
        var q = TxtSearch.Text.Trim();

        IEnumerable<MediaItem> filtered = _all;
        if (kind != "all") filtered = filtered.Where(m => m.Kind == kind);
        if (origin != "all") filtered = filtered.Where(m => m.Origin == origin);
        var pool = filtered.ToList();

        // Quantos cards cabem por linha
        double avail = Math.Max(200, GridHost.ActualWidth - 22);   // tira a barra de rolagem
        int cols = Math.Max(1, (int)((avail + Gap) / (MinCard + Gap)));
        double width = Math.Floor((avail + Gap) / cols - Gap);

        var rows = new List<object>();
        var keyParts = new List<string> { $"{cols}|{width}" };
        var visible = new List<MediaItem>();
        var alive = new HashSet<string>();
        LibNode? node = null;

        LibCard Card(MediaItem m, bool showFolder)
        {
            alive.Add(m.Id);
            if (_cards.TryGetValue(m.Id, out var c)) c.Update(m);
            else _cards[m.Id] = c = new LibCard(m);
            c.Width = width;
            c.ShowFolder = showFolder;
            c.IsSelected = _selected.Contains(m.Id);
            c.ShowCheck = _selected.Count > 0;
            return c;
        }
        void Header(string title, string sub = "", string right = "", double size = 16)
        {
            rows.Add(new LibHeaderRow { Title = title, Sub = sub, Right = right, Size = size });
            keyParts.Add("H" + title + sub + right);
        }
        void Cards(List<MediaItem> items, bool showFolder, bool countAsVisible = true)
        {
            for (int i = 0; i < items.Count; i += cols)
                rows.Add(new LibCardRow { Cards = items.Skip(i).Take(cols).Select(m => Card(m, showFolder)).ToList() });
            keyParts.Add("C" + string.Join(",", items.Select(m => m.Id)));
            if (countAsVisible) visible.AddRange(items);
        }
        void Tiles(IEnumerable<LibNode> nodes)
        {
            var list = nodes.ToList();
            for (int i = 0; i < list.Count; i += cols)
                rows.Add(new LibFolderRow { Tiles = list.Skip(i).Take(cols).Select(n => new LibFolderTile(n, width)).ToList() });
            keyParts.Add("F" + string.Join(",", list.Select(n => n.Key + ":" + n.Total + ":" + n.Offline)));
        }
        List<MediaItem> Resume() => _all.Where(m => m.Online && !m.Watched && m.Position > 5 && m.Duration > 0)
                                        .OrderByDescending(m => m.LastPlayed ?? DateTime.MinValue).Take(cols).ToList();

        if (q.Length > 0)
        {
            // ---------- Busca: procura em tudo, inclusive no nome das pastas ----------
            var found = Sort(pool.Where(m => m.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                                             m.Platform.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                                             m.RelPath.Contains(q, StringComparison.CurrentCultureIgnoreCase)), sort).ToList();
            if (found.Count > 0) Header($"Resultados para \"{q}\"", right: Count(found));
            Cards(found, showFolder: true);
        }
        else if (view == "all")
        {
            // ---------- Tudo junto ----------
            var resume = Resume();
            if (resume.Count > 0) { Header("Continuar assistindo"); Cards(resume, true, countAsVisible: false); }
            var items = Sort(pool, sort).ToList();
            if (items.Count > 0) Header("Tudo", right: Count(items));
            Cards(items, showFolder: true);
        }
        else
        {
            // ---------- Por pasta ----------
            var roots = BuildTree(pool);
            node = FindNode(roots, _path);
            if (node == null) _path = null;

            if (node == null)
            {
                // Início: continuar assistindo + as coleções + os mais recentes
                var resume = Resume();
                if (resume.Count > 0) { Header("Continuar assistindo"); Cards(resume, true, countAsVisible: false); }
                if (roots.Count > 0)
                {
                    Header("Suas pastas", right: roots.Count == 1 ? "1 coleção" : $"{roots.Count} coleções");
                    Tiles(roots);
                    var recent = pool.OrderByDescending(m => m.AddedAt).Take(cols).ToList();
                    if (recent.Count > 0) { Header("Adicionados recentemente"); Cards(recent, true); }
                }
            }
            else
            {
                // Dentro de uma pasta: as subpastas ("temporadas") e depois os vídeos soltos
                Header(node.Name, sub: node.CountText(), size: 22);
                var subs = node.Children.Values.Where(c => c.Total > 0).OrderBy(c => c.Name, NaturalComparer.Instance).ToList();
                if (subs.Count > 0)
                {
                    Header("Pastas", right: subs.Count == 1 ? "1 pasta" : $"{subs.Count} pastas");
                    Tiles(subs);
                }
                var files = Sort(node.Files, sort).ToList();
                if (files.Count > 0)
                {
                    Header(subs.Count > 0 ? "Soltos nesta pasta" : (files.All(f => f.IsAudio) ? "Músicas" : "Vídeos"), right: Count(files));
                    Cards(files, showFolder: false);
                }
            }
        }

        _visible = visible;
        UpdateCrumbs(node);

        // Esquece os cards que não aparecem mais
        foreach (var dead in _cards.Keys.Where(k => !alive.Contains(k)).ToList()) _cards.Remove(dead);

        // Mesma composição de antes? Os cards já foram atualizados acima: não precisa remontar a lista.
        var key = string.Join("|", keyParts) + "|" + _path;
        if (key == _layoutKey && Rows.ItemsSource != null) return;
        _layoutKey = key;

        var sv = Rows.Template.FindName("Sv", Rows) as ScrollViewer;
        double offset = keepScroll ? sv?.VerticalOffset ?? 0 : 0;
        Rows.ItemsSource = rows;
        if (sv != null) Dispatcher.InvokeAsync(() => sv.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);

        // Estado vazio
        bool empty = rows.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            bool filtered2 = _all.Count > 0;
            TxtEmptyTitle.Text = filtered2 ? "Nada encontrado" : Library.IsScanning ? "Procurando seus vídeos…" : "Sua biblioteca está vazia";
            TxtEmptySub.Text = filtered2
                ? "Tente outra busca ou mude os filtros."
                : "Baixe vídeos na aba Baixar ou adicione as pastas onde você guarda seus vídeos e músicas.";
            BtnEmptyFolders.Visibility = filtered2 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    static string Count(List<MediaItem> items) => items.Count == 1 ? "1 item" : $"{items.Count} itens";

    internal static string FormatTime(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds)) return "0:00";
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    // ================================================================== caminho (Biblioteca › Pasta › Subpasta)
    void UpdateCrumbs(LibNode? node)
    {
        PnlCrumbs.Children.Clear();
        if (node == null || TxtSearch.Text.Trim().Length > 0) { PnlCrumbs.Visibility = Visibility.Collapsed; return; }
        PnlCrumbs.Visibility = Visibility.Visible;

        var chain = new List<LibNode>();
        for (var n = node; n != null; n = n.Parent) chain.Insert(0, n);

        // Botão "voltar"
        var back = new Button { Style = (Style)FindResource("SmallBtn"), Margin = new Thickness(0, 0, 12, 0), ToolTip = "Voltar (Backspace)" };
        back.Content = new TextBlock { Text = "\uE72B", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 12 };
        back.Click += (_, _) => GoUp();
        PnlCrumbs.Children.Add(back);

        void Crumb(string text, string? key, bool last)
        {
            if (last)
            {
                PnlCrumbs.Children.Add(new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = B("TextBrush"), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
                return;
            }
            var b = new Button { Style = (Style)FindResource("LinkBtn"), Content = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            b.Click += (_, _) => OpenNode(key);
            PnlCrumbs.Children.Add(b);
            PnlCrumbs.Children.Add(new TextBlock
            {
                Text = "\uE76C", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9, Foreground = B("FaintBrush"),
                Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center
            });
        }
        Crumb("Biblioteca", null, false);
        for (int i = 0; i < chain.Count; i++) Crumb(chain[i].Name, chain[i].Key, i == chain.Count - 1);
    }

    void OpenNode(string? key)
    {
        _path = key;
        BuildRows(keepScroll: false);
        Focus();
    }

    void GoUp()
    {
        if (_path == null) return;
        var i = _path.LastIndexOf('/');
        OpenNode(i < 0 ? null : _path[..i]);
    }

    // ================================================================== teclado e mouse da página
    void Page_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool inText = e.OriginalSource is TextBox;
        if (e.Key == Key.Escape)
        {
            if (FoldersLayer.Visibility == Visibility.Visible) FoldersLayer.Visibility = Visibility.Collapsed;
            else if (_selected.Count > 0) ClearSelection();
            else if (!inText) GoUp();
            e.Handled = true;
        }
        else if (!inText && e.Key == Key.Back) { GoUp(); e.Handled = true; }
        else if (!inText && e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { SelectAllVisible(); e.Handled = true; }
    }

    // Botão "voltar" do mouse (o lateral) também sobe uma pasta.
    void Page_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) { GoUp(); e.Handled = true; }
    }

    // ================================================================== pastas
    void Folder_Click(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LibFolderTile t) OpenNode(t.Key);
    }

    void Folder_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not LibFolderTile t) return;
        e.Handled = true;
        var node = t.Node;
        var items = node.AllItems().ToList();
        var online = items.Where(m => m.Online).ToList();
        var menu = NewMenu(fe);
        AddItem(menu, "\uE8B7", "Abrir", () => OpenNode(t.Key));
        if (node.FullPath != null && !node.Offline)
            AddItem(menu, "\uE838", "Mostrar no Explorer", () =>
            {
                try { Process.Start("explorer.exe", $"\"{node.FullPath}\""); } catch { }
            });
        AddSep(menu);
        AddItem(menu, "\uE895", $"Enviar tudo para Converter ({online.Count})", () => SendToConvert(online), enabled: online.Count > 0);
        AddItem(menu, "\uE8B3", "Selecionar tudo desta pasta", () => { foreach (var m in items) _selected.Add(m.Id); RefreshSelection(); });
        AddItem(menu, "\uE73E", "Marcar tudo como assistido", () => { foreach (var m in items) Library.SetWatched(m.Id, true); });
        menu.IsOpen = true;
    }

    // ================================================================== cards: clique, seleção, arrastar
    void Card_Down(object sender, MouseButtonEventArgs e)
    {
        Focus();
        _downCard = (sender as FrameworkElement)?.Tag as LibCard;
        _downPos = e.GetPosition(this);
        _dragging = false;
    }

    void Card_Move(object sender, MouseEventArgs e)
    {
        if (_downCard == null || _dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _downPos.X) < 10 && Math.Abs(p.Y - _downPos.Y) < 10) return;

        // Arrastou: leva o arquivo (ou todos os selecionados) para fora do Klipfy.
        _dragging = true;
        var card = _downCard;
        var items = card.IsSelected && _selected.Count > 1 ? SelectedItems() : new List<MediaItem> { card.Item };
        var files = items.Where(m => m.Online && File.Exists(m.FullPath)).Select(m => m.FullPath).ToArray();
        if (files.Length > 0)
        {
            try { DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(DataFormats.FileDrop, files), DragDropEffects.Copy); }
            catch { }
        }
        _downCard = null;
    }

    void Card_Click(object sender, MouseButtonEventArgs e)
    {
        var card = (sender as FrameworkElement)?.Tag as LibCard;
        var down = _downCard;
        _downCard = null;
        if (_dragging) { _dragging = false; return; }
        if (card == null || card != down) return;

        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Shift) != 0 && _lastClickedId != null) SelectRange(_lastClickedId, card.Item.Id);
        else if ((mods & ModifierKeys.Control) != 0 || _selected.Count > 0) Toggle(card.Item.Id);
        else Play(card.Item, fromStart: false);
        _lastClickedId = card.Item.Id;
    }

    // A bolinha do canto: marca/desmarca sem abrir o vídeo.
    void Check_Down(object sender, MouseButtonEventArgs e) { e.Handled = true; Focus(); }

    void Check_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is LibCard c)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _lastClickedId != null) SelectRange(_lastClickedId, c.Item.Id);
            else Toggle(c.Item.Id);
            _lastClickedId = c.Item.Id;
        }
    }

    void Toggle(string id)
    {
        if (!_selected.Remove(id)) _selected.Add(id);
        RefreshSelection();
    }

    void SelectRange(string fromId, string toId)
    {
        int a = _visible.FindIndex(m => m.Id == fromId), b = _visible.FindIndex(m => m.Id == toId);
        if (a < 0 || b < 0) { Toggle(toId); return; }
        for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) _selected.Add(_visible[i].Id);
        RefreshSelection();
    }

    void SelectAllVisible()
    {
        foreach (var m in _visible) _selected.Add(m.Id);
        RefreshSelection();
    }

    void ClearSelection()
    {
        _selected.Clear();
        RefreshSelection();
    }

    /// <summary>Atualiza as bolinhas dos cards e a barra de seleção.</summary>
    void RefreshSelection()
    {
        bool any = _selected.Count > 0;
        foreach (var c in _cards.Values)
        {
            c.IsSelected = _selected.Contains(c.Item.Id);
            c.ShowCheck = any;
        }
        UpdateSelectionUI();
    }

    void UpdateSelectionUI()
    {
        int n = _selected.Count;
        SelectionBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtSelCount.Text = n == 1 ? "1 selecionado" : $"{n} selecionados";
    }

    List<MediaItem> SelectedItems() => _all.Where(m => _selected.Contains(m.Id)).ToList();

    // ---------- barra de seleção ----------
    void SelConvert_Click(object sender, RoutedEventArgs e) { SendToConvert(SelectedItems()); ClearSelection(); }
    void SelAll_Click(object sender, RoutedEventArgs e) => SelectAllVisible();
    void SelClear_Click(object sender, RoutedEventArgs e) => ClearSelection();

    void SelWatched_Click(object sender, RoutedEventArgs e)
    {
        foreach (var m in SelectedItems()) Library.SetWatched(m.Id, true);
        ClearSelection();
    }

    async void SelDelete_Click(object sender, RoutedEventArgs e) => await DeleteMany(SelectedItems());

    // ================================================================== ações
    /// <summary>Manda os arquivos para a aba Converter (lá dá para converter, comprimir ou tirar o áudio).</summary>
    void SendToConvert(List<MediaItem> items)
    {
        var files = items.Where(m => m.Online && File.Exists(m.FullPath)).Select(m => m.FullPath).ToList();
        int offline = items.Count - files.Count;
        if (files.Count == 0)
        {
            _shell.ShowToast("Nenhum desses arquivos está disponível agora (disco desconectado?).", "warning");
            return;
        }
        _shell.SendFiles("convert", files);
        _shell.ShowToast((files.Count == 1 ? "1 arquivo enviado" : $"{files.Count} arquivos enviados") + " para o Converter" +
                         (offline > 0 ? $" • {offline} ficaram de fora (offline)" : ""), "success");
    }

    async Task DeleteMany(List<MediaItem> items)
    {
        var online = items.Where(m => m.Online).ToList();
        if (online.Count == 0) return;
        var title = online.Count == 1 ? "Excluir este arquivo?" : $"Excluir {online.Count} arquivos?";
        var msg = online.Count == 1
            ? $"\"{online[0].Title}\" vai para a Lixeira do Windows e sai da biblioteca."
            : $"Os {online.Count} arquivos vão para a Lixeira do Windows e saem da biblioteca.";
        if (!await _shell.ConfirmAsync(title, msg, "Excluir")) return;
        int ok = 0;
        foreach (var m in online) if (Library.DeleteFile(m)) ok++;
        foreach (var m in online) _selected.Remove(m.Id);
        RefreshSelection();
        if (ok == online.Count) _shell.ShowToast(ok == 1 ? "Arquivo enviado para a lixeira" : $"{ok} arquivos enviados para a lixeira", "success");
        else _shell.ShowToast($"{online.Count - ok} não puderam ser excluídos (abertos em outro programa?)", "error");
    }

    void Play(MediaItem m, bool fromStart)
    {
        if (!m.Online)
        {
            _shell.ShowToast($"Esse arquivo está no disco \"{m.VolumeLabel}\", que está desconectado. Conecte o disco e tente de novo.", "warning");
            return;
        }
        if (!File.Exists(m.FullPath))
        {
            _shell.ShowToast("O arquivo não está mais aí. Atualizando a biblioteca…", "warning");
            _ = Library.RescanAll();
            return;
        }
        if (!PlayerWindow.Available)
        {
            OpenExternal(m);
            return;
        }
        var w = new PlayerWindow(m, fromStart) { Owner = Window.GetWindow(this) };
        w.Closed += (_, _) => _ = Reload();
        w.Show();
    }

    void OpenExternal(MediaItem m)
    {
        try { Process.Start(new ProcessStartInfo(m.FullPath) { UseShellExecute = true }); }
        catch { _shell.ShowToast("Não consegui abrir o arquivo.", "error"); }
    }

    static void CopyFiles(IEnumerable<MediaItem> items)
    {
        var list = new StringCollection();
        foreach (var m in items.Where(m => m.Online && File.Exists(m.FullPath))) list.Add(m.FullPath);
        if (list.Count > 0) try { Clipboard.SetFileDropList(list); } catch { }
    }

    // ---------- menu do botão direito ----------
    ContextMenu NewMenu(FrameworkElement target) => new()
    {
        Style = (Style)FindResource("LibMenu"), PlacementTarget = target,
        Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint
    };

    void AddItem(ContextMenu menu, string icon, string text, Action act, bool enabled = true, string? brush = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13, Width = 22, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var mi = new MenuItem { Style = (Style)FindResource("LibMenuItem"), Header = sp, IsEnabled = enabled };
        if (brush != null) mi.Foreground = (Brush)FindResource(brush);
        mi.Click += (_, _) => act();
        menu.Items.Add(mi);
    }

    void AddSep(ContextMenu menu) => menu.Items.Add(new Separator { Style = (Style)FindResource("LibSep") });

    void Card_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not LibCard c) return;
        e.Handled = true;
        var menu = NewMenu(fe);

        // Clicou num card que faz parte de uma seleção: o menu vale para TODOS os selecionados.
        if (c.IsSelected && _selected.Count > 1)
        {
            var sel = SelectedItems();
            AddItem(menu, "\uE895", $"Enviar {sel.Count} para Converter", () => { SendToConvert(sel); ClearSelection(); });
            AddItem(menu, "\uE8C8", $"Copiar {sel.Count} arquivos", () => CopyFiles(sel));
            AddItem(menu, "\uE73E", $"Marcar {sel.Count} como assistidos", () => { foreach (var m in sel) Library.SetWatched(m.Id, true); ClearSelection(); });
            AddSep(menu);
            AddItem(menu, "\uE711", "Limpar seleção", ClearSelection);
            AddItem(menu, "\uE74D", $"Excluir {sel.Count} arquivos (lixeira)", async () => await DeleteMany(sel), brush: "RedBrush");
            menu.IsOpen = true;
            return;
        }

        var m = c.Item;
        if (!m.Online)
        {
            AddItem(menu, "\uEDA2", $"Disco \"{m.VolumeLabel}\" desconectado", () => { }, enabled: false);
        }
        else
        {
            bool resume = !m.Watched && m.Position > 5;
            AddItem(menu, "\uE768", resume ? $"Continuar de {FormatTime(m.Position)}" : "Assistir", () => Play(m, false));
            if (resume) AddItem(menu, "\uE72C", "Assistir do começo", () => Play(m, true));
            AddItem(menu, "\uE895", "Enviar para Converter", () => SendToConvert(new List<MediaItem> { m }));
            AddItem(menu, "\uE8A7", "Abrir no player do Windows", () => OpenExternal(m));
            AddItem(menu, "\uE838", "Mostrar na pasta", () =>
            {
                try { Process.Start("explorer.exe", $"/select,\"{m.FullPath}\""); } catch { }
            });
            AddItem(menu, "\uE8C8", "Copiar arquivo", () => CopyFiles(new[] { m }));
            AddSep(menu);
            AddItem(menu, "\uE73A", c.IsSelected ? "Desmarcar" : "Selecionar", () => Toggle(m.Id));
            if (m.Watched) AddItem(menu, "\uE7A7", "Marcar como não assistido", () => Library.SetWatched(m.Id, false));
            else AddItem(menu, "\uE73E", "Marcar como assistido", () => Library.SetWatched(m.Id, true));
        }
        if (!string.IsNullOrEmpty(m.Url))
        {
            AddItem(menu, "\uE774", "Abrir no site", () =>
            {
                try { Process.Start(new ProcessStartInfo(m.Url!) { UseShellExecute = true }); } catch { }
            });
            AddItem(menu, "\uE71B", "Copiar link", () =>
            {
                try { Clipboard.SetText(m.Url!); _shell.ShowToast("Link copiado", "success"); } catch { }
            });
        }
        if (m.Online)
        {
            AddSep(menu);
            AddItem(menu, "\uE74D", "Excluir arquivo (lixeira)", async () => await DeleteMany(new List<MediaItem> { m }), brush: "RedBrush");
        }
        menu.IsOpen = true;
    }

    // ================================================================== botões
    void BtnRescan_Click(object sender, RoutedEventArgs e)
    {
        _ = Library.RescanAll();
        _shell.ShowToast("Procurando vídeos novos…", "info");
    }

    // ---------- Pastas ----------
    void BtnFolders_Click(object sender, RoutedEventArgs e)
    {
        BuildFolders();
        FoldersLayer.Visibility = Visibility.Visible;
    }

    void BtnCloseFolders_Click(object sender, RoutedEventArgs e) => FoldersLayer.Visibility = Visibility.Collapsed;
    void FoldersLayer_MouseDown(object sender, MouseButtonEventArgs e) => FoldersLayer.Visibility = Visibility.Collapsed;
    void FoldersBox_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;   // clique dentro da caixa não fecha

    Brush B(string key) => (Brush)FindResource(key);

    void BuildFolders()
    {
        PnlFolders.Children.Clear();
        if (!Library.IsStarted) return;
        var folders = Library.Db.Folders();
        if (folders.Count == 0)
            PnlFolders.Children.Add(new TextBlock { Text = "Nenhuma pasta ainda.", Foreground = B("FaintBrush"), Margin = new Thickness(2, 4, 0, 4) });

        foreach (var f in folders)
        {
            var row = new Border { Style = (Style)FindResource("Inset"), Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(12, 10, 10, 10) };
            var dock = new DockPanel();
            var remove = new Button { Style = (Style)FindResource("SmallBtn"), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Parar de vigiar esta pasta" };
            remove.Content = new TextBlock { Text = "\uE711", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 10 };
            var folder = f;
            remove.Click += (_, _) =>
            {
                Library.RemoveFolder(folder);
                BuildFolders();
                _shell.ShowToast("Pasta removida da biblioteca (os arquivos não foram apagados)", "info");
            };
            DockPanel.SetDock(remove, Dock.Right);
            dock.Children.Add(remove);

            var icon = new TextBlock
            {
                Text = f.RelPath == "" ? "\uEDA2" : "\uE8B7", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16,
                Foreground = f.Online ? B("AccentLineBrush") : B("FaintBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
            };
            DockPanel.SetDock(icon, Dock.Left);
            dock.Children.Add(icon);

            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = f.Online ? f.Display : f.RelPath, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = B("TextBrush"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.FullPath });
            texts.Children.Add(new TextBlock
            {
                Text = f.Online ? $"{f.VolumeLabel} • conectado" : $"{f.VolumeLabel} • desconectado (a lista fica guardada)",
                FontSize = 11, Foreground = f.Online ? B("FaintBrush") : B("YellowBrush"), Margin = new Thickness(0, 2, 0, 0)
            });
            dock.Children.Add(texts);
            row.Child = dock;
            PnlFolders.Children.Add(row);
        }

        // Discos conectados (para varrer o disco inteiro)
        PnlDrives.Children.Clear();
        foreach (var v in Volumes.Live())
        {
            var btn = new Button { Style = (Style)FindResource("SmallBtn"), Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 7, 12, 7) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = v.Type == DriveType.Removable ? "\uE88E" : "\uEDA2", FontFamily = (FontFamily)FindResource("IconFont"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = $"{v.Root.TrimEnd('\\')}  {v.Label}", Margin = new Thickness(8, 0, 0, 0) });
            btn.Content = sp;
            var vol = v;
            btn.Click += async (_, _) =>
            {
                if (!await _shell.ConfirmAsync($"Procurar no disco {vol.Root.TrimEnd('\\')} inteiro?",
                        "O Klipfy vai olhar todas as pastas do disco (menos as do Windows, programas e jogos). Na primeira vez pode levar alguns minutos.",
                        "Procurar")) return;
                AddFolders(new[] { vol.Root });
            };
            PnlDrives.Children.Add(btn);
        }
    }

    void BtnAddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Escolha as pastas com seus vídeos e músicas", Multiselect = true };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        AddFolders(dlg.FolderNames);
    }

    void AddFolders(IEnumerable<string> paths)
    {
        int ok = 0;
        foreach (var p in paths)
        {
            var err = Library.AddFolder(p);
            if (err != null) _shell.ShowToast(err, "warning");
            else ok++;
        }
        BuildFolders();
        if (ok > 0) _shell.ShowToast(ok == 1 ? "Pasta adicionada • procurando vídeos…" : $"{ok} pastas adicionadas • procurando vídeos…", "success");
    }
}
