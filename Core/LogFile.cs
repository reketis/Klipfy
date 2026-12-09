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
// LogFile = grava tudo que acontece num arquivo, um por dia.
// C:\Users\VOCÊ\AppData\Local\Klipfy\logs\klipfy-2026-12-08.log
// -------------------------------------------------------------------------------------
static class LogFile
{
    // "lock" precisa de um objeto qualquer para servir de "cadeado".
    // stdout e stderr do yt-dlp chegam AO MESMO TEMPO (Task.WhenAll no RunProcess);
    // sem o cadeado, duas threads escreveriam no arquivo juntas e embaralhariam as linhas (ou dariam erro).
    static readonly object _lock = new();

    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy", "logs");

    // Um arquivo por dia: fica fácil achar "o erro de ontem".
    public static string Today => Path.Combine(Dir, $"klipfy-{DateTime.Now:yyyy-MM-dd}.log");

    public static void Write(string kind, string text)
    {
        // PROG = linhas de progresso ("45.3% of ..."). Um vídeo gera centenas delas e
        // não ajudam a achar erro nenhum. Então não vão para o arquivo.
        if (kind == "PROG") return;
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Today, $"[{DateTime.Now:HH:mm:ss}] [{kind}] {text}\r\n");
            }
        }
        catch { }   // se não conseguir gravar o log, o download NÃO pode parar por isso
    }

    // Apaga logs com mais de 14 dias, para a pasta não crescer para sempre.
    public static void Cleanup(int days = 14)
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in new DirectoryInfo(Dir).EnumerateFiles("klipfy-*.log"))
                if (f.LastWriteTime < DateTime.Now.AddDays(-days)) f.Delete();
        }
        catch { }
    }
}
