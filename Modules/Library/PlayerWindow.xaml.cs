// =====================================================================================
// PlayerWindow.xaml.cs  —  O PLAYER DA BIBLIOTECA (VLC dentro do Klipfy)
// =====================================================================================
// LibVLCSharp = o "motor" do VLC embutido no programa. O pacote VideoLAN.LibVLC.Windows
// traz as DLLs do VLC (por isso o Klipfy ficou maior), e ele toca quase qualquer formato.
//
// Atalhos: espaço/K = play/pausa • ←/→ = 10 s • ↑/↓ = volume • F ou duplo clique = tela cheia
//          M = mudo • Esc = sai da tela cheia / fecha
//
// Ele lembra onde você parou (salva a cada 5 s e ao fechar). Passou de 92% = "assistido".
//
// CUIDADO com o VLC: os eventos dele chegam em OUTRA thread, e chamar o player de dentro de
// um evento dele trava tudo. Por isso aqui quase tudo é feito por um timer da tela (a cada
// 200 ms ele olha o tempo, o estado etc.), que roda na thread da janela.
// =====================================================================================

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace Klipfy;

internal partial class PlayerWindow : Window
{
    // ------------------------------------------------------------------ VLC (um só para o app inteiro)
    static bool? _available;
    static LibVLC? _vlc;
    static int _volume = 100;

    /// <summary>O VLC carregou? Se não (DLLs faltando), a Biblioteca abre no player do Windows.</summary>
    public static bool Available
    {
        get
        {
            if (_available == null)
            {
                try
                {
                    InitCore();
                    // --no-video-title-show = não escreve o nome do arquivo por cima do vídeo.
                    _vlc = new LibVLC("--no-video-title-show", "--quiet");
                    _available = true;
                }
                catch { _available = false; }
            }
            return _available.Value;
        }
    }

    static void InitCore()
    {
        // Procura as DLLs do VLC ao lado do Klipfy.exe (edição publicada) ou na pasta de execução.
        foreach (var dir in new[]
                 {
                     Path.Combine(Tools.AppDir, "libvlc", "win-x64"),
                     Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64")
                 })
            if (File.Exists(Path.Combine(dir, "libvlc.dll"))) { Core.Initialize(dir); return; }
        Core.Initialize();
    }

    // ------------------------------------------------------------------ esta janela
    readonly MediaItem _item;
    readonly bool _fromStart;
    readonly MediaPlayer _mp;
    readonly DispatcherTimer _tick, _hide;
    DateTime _lastSave = DateTime.Now;
    bool _seeking, _volDragging, _ended, _started;
    WindowState _prevState;
    WindowStyle _prevStyle;
    bool _full;

    public PlayerWindow(MediaItem item, bool fromStart)
    {
        InitializeComponent();
        _item = item;
        _fromStart = fromStart;
        _mp = new MediaPlayer(_vlc!) { Volume = _volume };

        Title = item.Title + " — Klipfy";
        TxtTitle.Text = item.Title;
        TxtSub.Text = item.Platform == "Local" ? item.FullPath : $"{item.Platform} • {item.FullPath}";

        if (item.IsAudio)
        {
            var thumb = item.ThumbPath;
            if (File.Exists(thumb))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(thumb);
                    bi.EndInit();
                    Cover.Source = bi;
                    Cover.Visibility = Visibility.Visible;
                }
                catch { AudioIcon.Visibility = Visibility.Visible; }
            }
            else AudioIcon.Visibility = Visibility.Visible;
        }

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _tick.Tick += (_, _) => Tick();
        _hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _hide.Tick += (_, _) => { _hide.Stop(); HideControls(); };

        // O VideoView só aceita o player depois de aparecer na tela.
        Video.Loaded += (_, _) =>
        {
            Video.MediaPlayer = _mp;
            Start();
        };
        UpdateVolumeBar();
    }

    void Start()
    {
        if (_started) return;
        _started = true;
        try
        {
            using var media = new Media(_vlc!, _item.FullPath, FromType.FromPath);
            // Continua de onde parou (menos se pediu "do começo" ou já tinha terminado).
            if (!_fromStart && !_item.Watched && _item.Position > 5)
                media.AddOption(":start-time=" + _item.Position.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            if (!_mp.Play(media)) ShowMessage("Não consegui abrir este arquivo.");
        }
        catch (Exception ex)
        {
            ShowMessage("Não consegui abrir este arquivo: " + ex.Message);
        }
        _tick.Start();
        ShowControls();
        Overlay.Focus();
    }

    // ================================================================== atualização da tela
    void Tick()
    {
        long len = _mp.Length, time = _mp.Time;
        var state = _mp.State;

        if (state == VLCState.Error) ShowMessage("O VLC não conseguiu tocar este arquivo. Tente \"Abrir no player do Windows\".");
        if (state == VLCState.Ended && !_ended)
        {
            _ended = true;
            Library.SavePosition(_item.Id, len / 1000.0, len / 1000.0);   // terminou = assistido
            CenterIcon.Text = "";   // ícone de "de novo"
            CenterBadge.Visibility = Visibility.Visible;
            ShowControls();
        }

        bool playing = _mp.IsPlaying;
        PlayIcon.Text = playing ? "" : "";
        if (!_ended) CenterBadge.Visibility = !playing && state == VLCState.Paused ? Visibility.Visible : Visibility.Collapsed;
        if (!_ended && CenterBadge.Visibility == Visibility.Visible) CenterIcon.Text = "";

        if (len > 0 && !_seeking)
        {
            double f = _ended ? 1 : Math.Clamp((double)time / len, 0, 1);
            SetSeekVisual(f);
            TxtTime.Text = $"{LibraryPage.FormatTime(_ended ? len / 1000.0 : time / 1000.0)} / {LibraryPage.FormatTime(len / 1000.0)}";
        }

        if (playing && (DateTime.Now - _lastSave).TotalSeconds >= 5) SavePosition();
    }

    void SavePosition()
    {
        _lastSave = DateTime.Now;
        long len = _mp.Length, time = _mp.Time;
        if (len > 0 && time >= 0 && !_ended) Library.SavePosition(_item.Id, time / 1000.0, len / 1000.0);
    }

    void ShowMessage(string text)
    {
        TxtMessage.Text = text;
        TxtMessage.Visibility = Visibility.Visible;
    }

    // ================================================================== controles aparecem / somem
    void ShowControls()
    {
        TopBar.Opacity = 1;
        BottomBar.Opacity = 1;
        Overlay.Cursor = null;
        _hide.Stop();
        _hide.Start();
    }

    void HideControls()
    {
        // Pausado, arrastando ou com o mouse em cima dos controles: deixa aparecendo.
        if (!_mp.IsPlaying || _seeking || BottomBar.IsMouseOver || TopBar.IsMouseOver) return;
        TopBar.Opacity = 0;
        BottomBar.Opacity = 0;
        Overlay.Cursor = Cursors.None;
    }

    void Overlay_MouseMove(object sender, MouseEventArgs e) => ShowControls();

    void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Overlay.Focus();
        if (e.ClickCount == 2) { ToggleFull(); TogglePlay(); }   // o 1º clique pausou; desfaz
        else TogglePlay();
        ShowControls();
    }

    // ================================================================== ações
    void TogglePlay()
    {
        if (_ended)
        {
            // Terminou: começa de novo.
            _ended = false;
            CenterBadge.Visibility = Visibility.Collapsed;
            _mp.Stop();
            _mp.Play();
            return;
        }
        if (_mp.IsPlaying) _mp.SetPause(true);
        else
        {
            if (_mp.State == VLCState.Paused) _mp.SetPause(false);
            else _mp.Play();
        }
    }

    void SeekBy(double seconds)
    {
        long len = _mp.Length;
        if (len <= 0) return;
        if (_ended) { _ended = false; CenterBadge.Visibility = Visibility.Collapsed; }
        _mp.Time = Math.Clamp(_mp.Time + (long)(seconds * 1000), 0, Math.Max(0, len - 500));
        ShowControls();
    }

    void ToggleFull()
    {
        if (!_full)
        {
            _prevState = WindowState;
            _prevStyle = WindowStyle;
            WindowStyle = WindowStyle.None;
            // Precisa sair do "maximizado" antes, senão a barra de tarefas continua aparecendo.
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            FullIcon.Text = "";
            _full = true;
        }
        else
        {
            WindowStyle = _prevStyle;
            WindowState = _prevState;
            FullIcon.Text = "";
            _full = false;
        }
    }

    void SetVolume(int v)
    {
        _volume = Math.Clamp(v, 0, 100);
        _mp.Volume = _volume;
        if (_mp.Mute && _volume > 0) _mp.Mute = false;
        UpdateVolumeBar();
    }

    void UpdateVolumeBar()
    {
        bool muted = _mp.Mute || _volume == 0;
        VolFill.Width = muted ? 0 : VolBar.Width * _volume / 100.0;
        MuteIcon.Text = muted ? "" : "";
    }

    void AnyKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space: case Key.K: TogglePlay(); break;
            case Key.Left: case Key.J: SeekBy(-10); break;
            case Key.Right: case Key.L: SeekBy(10); break;
            case Key.Up: SetVolume(_volume + 5); break;
            case Key.Down: SetVolume(_volume - 5); break;
            case Key.F: case Key.F11: ToggleFull(); break;
            case Key.M: _mp.Mute = !_mp.Mute; UpdateVolumeBar(); break;
            case Key.Escape:
                if (_full) ToggleFull();
                else Close();
                break;
            default: return;
        }
        e.Handled = true;
        ShowControls();
    }

    void BtnPlay_Click(object sender, RoutedEventArgs e) => TogglePlay();
    void BtnBack_Click(object sender, RoutedEventArgs e) => SeekBy(-10);
    void BtnFwd_Click(object sender, RoutedEventArgs e) => SeekBy(10);
    void BtnFull_Click(object sender, RoutedEventArgs e) => ToggleFull();
    void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    void BtnMute_Click(object sender, RoutedEventArgs e) { _mp.Mute = !_mp.Mute; UpdateVolumeBar(); }

    // ================================================================== linha do tempo
    double SeekFraction(MouseEventArgs e) =>
        SeekBar.ActualWidth <= 0 ? 0 : Math.Clamp(e.GetPosition(SeekBar).X / SeekBar.ActualWidth, 0, 1);

    void SetSeekVisual(double f)
    {
        var w = SeekBar.ActualWidth * f;
        SeekFill.Width = w;
        SeekThumb.Margin = new Thickness(w - 7, 0, 0, 0);
    }

    void SeekBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_mp.Length <= 0) return;
        _seeking = true;
        SeekBar.CaptureMouse();
        PreviewSeek(e);
        e.Handled = true;
    }

    void SeekBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (_mp.Length <= 0) return;
        if (_seeking) PreviewSeek(e);
        else
        {
            // Só passando o mouse: mostra o tempo daquele ponto.
            var f = SeekFraction(e);
            TxtSeekTip.Text = LibraryPage.FormatTime(f * _mp.Length / 1000.0);
            SeekTip.Margin = new Thickness(Math.Max(0, e.GetPosition(SeekBar).X - 22), 0, 0, 22);
            SeekTip.Visibility = Visibility.Visible;
        }
        ShowControls();
    }

    void PreviewSeek(MouseEventArgs e)
    {
        var f = SeekFraction(e);
        SetSeekVisual(f);
        TxtSeekTip.Text = LibraryPage.FormatTime(f * _mp.Length / 1000.0);
        SeekTip.Margin = new Thickness(Math.Max(0, e.GetPosition(SeekBar).X - 22), 0, 0, 22);
        SeekTip.Visibility = Visibility.Visible;
    }

    void SeekBar_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        var f = SeekFraction(e);
        SeekBar.ReleaseMouseCapture();
        _seeking = false;
        SeekTip.Visibility = Visibility.Collapsed;
        if (_ended) { _ended = false; CenterBadge.Visibility = Visibility.Collapsed; _mp.Play(); }
        _mp.Time = (long)(f * _mp.Length);
        e.Handled = true;
    }

    // ================================================================== volume
    void VolFromMouse(MouseEventArgs e) =>
        SetVolume((int)Math.Round(Math.Clamp(e.GetPosition(VolBar).X / VolBar.ActualWidth, 0, 1) * 100));

    void VolBar_MouseDown(object sender, MouseButtonEventArgs e) { _volDragging = true; VolBar.CaptureMouse(); VolFromMouse(e); e.Handled = true; }
    void VolBar_MouseMove(object sender, MouseEventArgs e) { if (_volDragging) VolFromMouse(e); ShowControls(); }
    void VolBar_MouseUp(object sender, MouseButtonEventArgs e) { _volDragging = false; VolBar.ReleaseMouseCapture(); e.Handled = true; }

    // ================================================================== janela
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void Window_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int caption = 0x00000000;   // barra de título preta
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
        }
        catch { }
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _tick.Stop();
        _hide.Stop();
        try { SavePosition(); } catch { }
        // Parar o VLC pode demorar um pouquinho: faz fora da thread da tela para a janela fechar na hora.
        var mp = _mp;
        Video.MediaPlayer = null;
        Task.Run(() =>
        {
            try { mp.Stop(); } catch { }
            try { mp.Dispose(); } catch { }
        });
    }
}
