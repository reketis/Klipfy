using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Klipfy;

// -------------------------------------------------------------------------------------
// Settings = preferências que ficam salvas entre uma execução e outra.
// Cada uma é um arquivinho de texto em C:\Users\VOCÊ\AppData\Local\Klipfy
// (simples de ler, de apagar e de entender, e serve tanto para a janela quanto para o modo Vexa).
// -------------------------------------------------------------------------------------
static class Settings
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy");
    static string CookieFile => Path.Combine(Dir, "cookies-navegador.txt");

    // Navegadores que o yt-dlp sabe ler: "" (desligado), "firefox", "chrome", "edge", "brave", "opera".
    static readonly string[] Allowed = { "", "firefox", "chrome", "edge", "brave", "opera" };

    static string UiModeFile => Path.Combine(Dir, "modo-interface.txt");
    static string FolderFile => Path.Combine(Dir, "pasta-downloads.txt");
    static string UpdateFile => Path.Combine(Dir, "ultima-atualizacao.txt");

    static string Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; } catch { return ""; }
    }
    static void Write(string file, string value)
    {
        try { Directory.CreateDirectory(Dir); File.WriteAllText(file, value); } catch { }
    }

    /// <summary>Qual interface abre: "user" (padrão, simples) ou "dev" (completa, com log cru).</summary>
    public static string UiMode
    {
        get => Read(UiModeFile) == "dev" ? "dev" : "user";
        set => Write(UiModeFile, value == "dev" ? "dev" : "user");
    }

    /// <summary>Pasta escolhida para os downloads no modo usuário. "" = Downloads do Windows.</summary>
    public static string DownloadFolder
    {
        get => Read(FolderFile);
        set => Write(FolderFile, value ?? "");
    }

    /// <summary>O yt-dlp já foi atualizado hoje? (mesmo arquivo que o modo dev usa)</summary>
    public static bool UpdatedToday => Read(UpdateFile) == DateTime.Now.ToString("yyyy-MM-dd");
    public static void MarkUpdatedToday() => Write(UpdateFile, DateTime.Now.ToString("yyyy-MM-dd"));

    /// <summary>Navegador usado como "plano B" quando o YouTube bloqueia. "" = desligado.</summary>
    public static string CookieBrowser
    {
        get
        {
            try
            {
                var v = File.Exists(CookieFile) ? File.ReadAllText(CookieFile).Trim().ToLowerInvariant() : "";
                return Allowed.Contains(v) ? v : "";   // valor estranho no arquivo = desligado
            }
            catch { return ""; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(CookieFile, Allowed.Contains(value) ? value : "");
            }
            catch { }
        }
    }
}
