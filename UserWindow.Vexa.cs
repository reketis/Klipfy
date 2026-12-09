// =====================================================================================
// UserWindow.Vexa.cs  —  O QUE A PONTE DO VEXA PODE PEDIR PARA A JANELA
// =====================================================================================
// A janela (UserWindow) é "partial": esta é mais uma parte da MESMA classe, só com o que o
// VexaBridge precisa (ver o estado da fila, cancelar, aparecer na tela). Assim a ponte não mexe
// nos campos privados da janela por fora, e o UserWindow.xaml.cs quase não mudou.
// =====================================================================================

using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace Klipfy;

internal partial class UserWindow
{
    /// <summary>Foto da fila agora: o que está rodando, contagem por estado e o item atual.</summary>
    internal FilaVexa SnapshotVexa()
    {
        var itens = _runItems.Values.ToList();
        int falhasSalvas = 0;
        try
        {
            var p = DownloadEngine.FailedPath();
            if (File.Exists(p)) falhasSalvas = File.ReadAllLines(p).Count(l => l.Trim().Length > 0);
        }
        catch { }

        return new FilaVexa(
            Ocupado: _busy,
            Atualizando: _updating,
            Pagina: _currentPage,
            Tarefa: _runPage,
            Total: itens.Count,
            Prontos: itens.Count(i => i.State == "ok"),
            Pulados: itens.Count(i => i.State == "skip"),
            Indisponiveis: itens.Count(i => i.State == "bad"),
            NaoBaixados: itens.Count(i => i.State is "retry" or "fail" or "cancel"),
            Atual: _current?.Title.Text,
            AtualPct: _current == null ? 0 : Math.Round(_current.Bar.Value, 1),
            AtualStatus: _current?.Status.Text,
            AtualVelocidade: _current?.Speed.Text,
            Aviso: TxtActStatus.Visibility == Visibility.Visible ? TxtActStatus.Text : "",
            UltimoErro: _lastError,
            UltimaPasta: _lastFolder,
            FalhasSalvas: falhasSalvas,
            Motor: _engineText);
    }

    /// <summary>Cancela a tarefa que está rodando (o mesmo que o botão Cancelar da fila).</summary>
    internal bool CancelarVexa()
    {
        if (_cts == null) return false;
        _cts.Cancel();
        return true;
    }

    /// <summary>Traz a janela para a frente (estava minimizada ou atrás de outras).</summary>
    internal void MostrarVexa()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;    // truque para furar o bloqueio de foco do Windows
        Topmost = false;
    }

    /// <summary>A página "Converter" recebe estes arquivos (o mesmo que "Enviar ao Converter" da Biblioteca).</summary>
    internal void EnviarParaConverterVexa(string[] arquivos) => SendFiles("convert", arquivos);

    /// <summary>Abre o player do Klipfy com este item (o mesmo que clicar na miniatura da Biblioteca).</summary>
    internal string TocarVexa(MediaItem m, bool doInicio)
    {
        if (!m.Online || !File.Exists(m.FullPath))
            return $"O arquivo \"{m.Title}\" não está disponível agora (disco desconectado ou arquivo movido).";

        if (!PlayerWindow.Available)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(m.FullPath) { UseShellExecute = true }); }
            catch (Exception ex) { return "Não consegui abrir o arquivo: " + ex.Message; }
            return $"Abri \"{m.Title}\" no player do Windows (o player do Klipfy não carregou).";
        }

        // Um player por vez: fecha o que estava tocando (ele salva onde parou ao fechar).
        foreach (var antigo in Application.Current.Windows.OfType<PlayerWindow>().ToList()) antigo.Close();

        var w = new PlayerWindow(m, doInicio) { Owner = this };
        w.Show();
        w.Activate();
        return doInicio || m.Position < 5
            ? $"Tocando \"{m.Title}\"."
            : $"Tocando \"{m.Title}\" de onde você parou ({LibraryPage.FormatTime(m.Position)}).";
    }
}

/// <summary>Estado da fila que a ponte manda para o Vexa.</summary>
internal record FilaVexa(
    bool Ocupado, bool Atualizando, string Pagina, string? Tarefa,
    int Total, int Prontos, int Pulados, int Indisponiveis, int NaoBaixados,
    string? Atual, double AtualPct, string? AtualStatus, string? AtualVelocidade,
    string Aviso, string UltimoErro, string UltimaPasta, int FalhasSalvas, string Motor);
