// =====================================================================================
// PlayerWindow.Vexa.cs  —  O PLAYER OBEDECE À VOZ DO VEXA
// =====================================================================================
// Mais uma parte ("partial") da mesma classe PlayerWindow: usa os mesmos métodos dos botões e
// das teclas (TogglePlay, SeekBy, ToggleFull, SetVolume...), então o comportamento é idêntico.
// =====================================================================================

using System;
using LibVLCSharp.Shared;

namespace Klipfy;

internal partial class PlayerWindow
{
    /// <summary>Título do que está tocando (para o Vexa dizer "tocando X").</summary>
    internal string TituloVexa => _item.Title;

    /// <summary>Executa um comando do Vexa no player. Devolve a frase de resultado.</summary>
    internal string ComandoVexa(string comando, double? valor)
    {
        switch (comando)
        {
            case "pausar":
                if (_mp.IsPlaying) _mp.SetPause(true);
                return "Pausado.";

            case "continuar":
                if (!_mp.IsPlaying) TogglePlay();
                return "Continuando.";

            case "alternar":
                bool estava = _mp.IsPlaying;   // o VLC muda o estado um instante depois: lê antes
                TogglePlay();
                return estava ? "Pausado." : "Tocando.";

            case "avancar":
                SeekBy(valor is > 0 ? valor.Value : 10);
                return $"Avancei {(int)(valor is > 0 ? valor.Value : 10)} segundos.";

            case "voltar":
                SeekBy(-(valor is > 0 ? valor.Value : 10));
                return $"Voltei {(int)(valor is > 0 ? valor.Value : 10)} segundos.";

            case "ir_para":
                if (valor is not >= 0 || _mp.Length <= 0) return "Diga o minuto ou segundo para onde ir.";
                _mp.Time = Math.Clamp((long)(valor.Value * 1000), 0, Math.Max(0, _mp.Length - 500));
                ShowControls();
                return "Fui para " + LibraryPage.FormatTime(valor.Value) + ".";

            case "volume":
                if (valor is not >= 0) return $"O volume está em {_volume}%.";
                SetVolume((int)valor.Value);
                return $"Volume em {_volume}%.";

            case "mudo":
                _mp.Mute = !_mp.Mute;
                UpdateVolumeBar();
                return _mp.Mute ? "Som desligado." : "Som ligado.";

            case "tela_cheia":
                ToggleFull();
                return _full ? "Tela cheia." : "Saí da tela cheia.";

            case "fechar":
                Close();
                return "Fechei o player.";

            case "onde":
                if (_mp.Length <= 0) return $"Tocando \"{_item.Title}\".";
                return $"\"{_item.Title}\": {LibraryPage.FormatTime(_mp.Time / 1000.0)} de {LibraryPage.FormatTime(_mp.Length / 1000.0)}" +
                       (_mp.State == VLCState.Paused ? " (pausado)." : ".");

            default:
                return $"Não conheço o comando de player \"{comando}\". Use: pausar, continuar, avancar, voltar, ir_para, volume, mudo, tela_cheia, fechar ou onde.";
        }
    }
}
