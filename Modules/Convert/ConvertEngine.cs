using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Klipfy;

// =====================================================================================
// ConvertEngine.cs  —  MOTOR DO MÓDULO "CONVERTER"
// =====================================================================================
// Converte, comprime ou extrai o áudio de arquivos do PC usando o ffmpeg.
// Usa os serviços compartilhados de Jobs (EnsureDeps, RunProcess, ResolveDestination...).
// =====================================================================================

static class ConvertEngine
{
    // ------------------------------------------------------------------
    // Run = converter / comprimir / extrair áudio de um arquivo que já está no PC (usa ffmpeg)
    // ------------------------------------------------------------------
    public static async Task<bool> Run(RunRequest req, Emitter o, CancellationToken ct)
    {
        // Limpa o texto digitado: tira espaços e aspas (quem usa "Copiar como caminho" no Windows cola com aspas).
        var input = (req.Input ?? "").Trim().Trim('"');
        // Validações no começo ("guard clauses"): se algo está errado, sai logo.
        if (input == "") { await o.Send("ERR", "Escolha o arquivo que quer converter."); return false; }
        if (!File.Exists(input)) { await o.Send("ERR", "Arquivo não encontrado!"); return false; }
        if (!await Jobs.EnsureDeps(o, ct)) return false;

        var dest = Jobs.ResolveDestination(req, input);                     // pasta onde salvar
        var baseName = Path.GetFileNameWithoutExtension(input);        // nome sem extensão: "video.mp4" -> "video"
        var ffmpeg = Tools.Find("ffmpeg")!;                            // "!" = "garanto que não é null" (EnsureDeps já checou)
        await o.Send("FOLDER", dest);                                  // a janela guarda a pasta para o botão "Abrir pasta"
        await o.Send("STEP", "Salvando em: " + dest);

        // switch expression: escolhe a extensão do arquivo de saída. "_" = qualquer outro caso (mp4 e compact).
        string ext = req.Format switch { "mp3" => ".mp3", "m4a" => ".m4a", _ => ".mp4" };
        // Nome final sem sobrescrever nada: "compactado_video.mp4" ou "convertido_video.mp4" (com número se já existir).
        var outFile = Jobs.UniqueName(dest, req.Format == "compact" ? "compactado_" : "convertido_", baseName, ext);

        await o.Send("STEP", req.Format == "compact"
            ? "Comprimindo vídeo: " + Path.GetFileName(outFile)
            : "Convertendo: " + Path.GetFileName(outFile));

        // Argumentos do ffmpeg para cada formato. Cada texto é um item separado do array.
        // Opções comuns:
        //   -hide_banner  : não imprime o cabeçalho de versão do ffmpeg
        //   -y            : sobrescreve o arquivo de saída sem perguntar
        //   -i input      : arquivo de entrada
        string[] args = req.Format switch
        {
            // MP3: -vn = sem vídeo; -b:a 320k = áudio a 320 kbps (qualidade máxima do MP3)
            "mp3" => new[] { "-hide_banner", "-y", "-i", input, "-vn", "-b:a", "320k", outFile },
            // M4A: -c:a copy = copia o áudio SEM recodificar (rápido, sem perda).
            // Atenção: só funciona se o áudio original já for AAC; com outro codec o ffmpeg dá erro.
            "m4a" => new[] { "-hide_banner", "-y", "-i", input, "-vn", "-c:a", "copy", outFile },
            // COMPRIMIR vídeo:
            "compact" => new[] {
            "-hide_banner", "-y", "-i", input,
            // -vf scale=...: limita a resolução a no máx. 1920x1080 mantendo a proporção.
            //   min(1920,iw) -> nunca aumenta o vídeo (iw/ih = largura/altura originais)
            //   force_original_aspect_ratio=decrease -> encolhe sem distorcer
            //   force_divisible_by=2 -> largura/altura pares (o H.264 exige)
            "-vf", "scale=w='min(1920,iw)':h='min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
            // -c:v libx264 = codec H.264; -preset medium = equilíbrio velocidade x tamanho;
            // -crf 28 = qualidade (quanto MAIOR o número, menor o arquivo e pior a imagem; 18~23 é "bom", 28 é "comprimido");
            // -pix_fmt yuv420p = formato de cor compatível com qualquer player.
            "-c:v", "libx264", "-preset", "medium", "-crf", "28", "-pix_fmt", "yuv420p",
            // áudio em AAC 128 kbps; +faststart move os metadados para o início (vídeo começa a tocar antes de baixar tudo na web)
            "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", outFile
        },
            // CONVERTER para MP4 (caso padrão "_"): H.264 + AAC, crf 22 = boa qualidade, preset fast = mais rápido.
            _ => new[] {
            "-hide_banner", "-y", "-i", input,
            "-c:v", "libx264", "-preset", "fast", "-crf", "22",
            "-c:a", "aac", outFile
        }
        };

        // Roda o ffmpeg e espera terminar. code == 0 significa sucesso (convenção de todos os programas).
        int code = await Jobs.RunProcess(ffmpeg, args, o, ct);

        // Avisa quem estiver ouvindo (janela ou Vex) qual arquivo foi gerado.
        if (code == 0 && File.Exists(outFile)) await o.Send("FILE", outFile);

        // Só no modo "comprimir": mostra quanto o arquivo diminuiu.
        if (code == 0 && req.Format == "compact" && File.Exists(outFile))
        {
            long original = new FileInfo(input).Length;     // tamanho em bytes antes
            long final = new FileInfo(outFile).Length;      // tamanho em bytes depois
            // Percentual de redução = (1 - depois/antes) * 100. O "original > 0" evita divisão por zero.
            double reduction = original > 0 ? (1.0 - (double)final / original) * 100.0 : 0;

            string originalText = Jobs.FormatBytes(original);
            string finalText = Jobs.FormatBytes(final);
            // Se "reduction" for negativo, o arquivo cresceu (acontece ao comprimir um vídeo já muito comprimido).
            // {reduction:F1} = formata com 1 casa decimal.
            string message = reduction >= 0
                ? $"Tamanho: {originalText} → {finalText}. Redução de {reduction:F1}%."
                : $"Tamanho: {originalText} → {finalText}. O arquivo aumentou {Math.Abs(reduction):F1}%.";

            await o.Send("STEP", message);
        }

        return await Jobs.Finish(code, o);
    }
}
