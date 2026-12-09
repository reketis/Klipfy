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
// Tools = "onde estão o yt-dlp e o ffmpeg?"
// -------------------------------------------------------------------------------------
// "static class" = não dá para criar objetos dela; só tem membros estáticos (usados direto: Tools.Find(...)).
static class Tools
{
    // Extensão dos executáveis: ".exe" no Windows, vazio em outros sistemas.
    // "readonly" = só pode receber valor aqui na declaração (ou no construtor).
    static readonly string Ext = OperatingSystem.IsWindows() ? ".exe" : "";

    /// <summary>Pasta onde o Klipfy.exe está (funciona também no .exe de arquivo único).</summary>
    // Environment.ProcessPath = caminho real do .exe em execução.
    // Usamos isso (e não só AppContext.BaseDirectory) porque, num .exe de arquivo único,
    // BaseDirectory aponta para uma pasta temporária de extração.
    // "??" = se o lado esquerdo for null, usa o direito.
    public static string AppDir =>
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    // Lista (em ordem de prioridade) de pastas onde procurar os programas.
    // "yield return" transforma o método num "gerador": devolve um item de cada vez, sob demanda,
    // sem montar uma lista inteira na memória.
    public static IEnumerable<string> SearchDirs()
    {
        // Modo portátil: yt-dlp.exe e ffmpeg.exe dentro de "tools" ao lado do programa
        // 1ª prioridade: pasta "tools" ao lado do Klipfy.exe
        yield return Path.Combine(AppDir, "tools");
        // 2ª prioridade: a própria pasta do Klipfy.exe
        yield return AppDir;

        // 3ª: todas as pastas da variável de ambiente PATH do Windows.
        // PATH é uma lista de pastas separadas por ";" onde o Windows procura programas.
        // StringSplitOptions.RemoveEmptyEntries descarta pedaços vazios.
        // Trim('"') tira aspas que algumas entradas do PATH têm.
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return d.Trim('"');

        // LOCALAPPDATA = C:\Users\VOCÊ\AppData\Local
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(local))
        {
            // O winget cria "atalhos" para programas instalados nesta pasta (Links).
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links");
            yield return Path.Combine(local, "Microsoft", "WindowsApps");   // onde o próprio winget.exe costuma ficar
        }
        // ProgramFiles = C:\Program Files
        var pf = Environment.GetEnvironmentVariable("ProgramFiles");
        if (!string.IsNullOrEmpty(pf)) yield return Path.Combine(pf, "yt-dlp");
    }

    // Monta o valor de um PATH novo juntando só as pastas que existem, sem repetir.
    // Esse PATH é entregue aos processos filhos (veja RunProcess), assim o yt-dlp acha o ffmpeg.
    // Where(Directory.Exists) filtra; Distinct() remove duplicatas; string.Join une com ";".
    public static string BuildPath() => string.Join(Path.PathSeparator, SearchDirs().Where(Directory.Exists).Distinct());

    // Procura um programa pelo nome (ex.: "ffmpeg") e devolve o caminho completo, ou null se não achar.
    public static string? Find(string name)
    {
        // Passo 1: varre as pastas conhecidas, na ordem de prioridade.
        foreach (var dir in SearchDirs())
        {
            try
            {
                var f = Path.Combine(dir, name + Ext);   // ex.: C:\tools\ffmpeg.exe
                if (File.Exists(f)) return f;
            }
            catch { }   // pasta inválida / sem permissão: ignora e segue para a próxima
        }
        // Último recurso: pacotes instalados pelo winget
        // Passo 2: o winget guarda cada pacote numa subpasta de ...\WinGet\Packages.
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (!string.IsNullOrEmpty(local))
        {
            var pk = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(pk))
            {
                // Procura o arquivo em TODAS as subpastas (AllDirectories). Pode ser lento, por isso é o último recurso.
                try { return Directory.EnumerateFiles(pk, name + Ext, SearchOption.AllDirectories).FirstOrDefault(); }
                catch { }
            }
        }
        return null;   // não achou em lugar nenhum
    }
}
