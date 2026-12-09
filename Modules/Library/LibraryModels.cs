// =====================================================================================
// LibraryModels.cs  —  AS "FICHAS" DA BIBLIOTECA
// =====================================================================================
// MediaItem = uma ficha de vídeo/música no banco. Repare que a ficha NÃO guarda o vídeo,
// só onde ele está (disco + caminho) e informações sobre ele. O vídeo continua na sua pasta.
//
// Onde o arquivo está é guardado em DUAS partes:
//   VolumeId = QUAL disco (pelo número de série do disco, que não muda)
//   RelPath  = o caminho DENTRO do disco, sem a letra (ex.: Users\Kazi\Videos\filme.mp4)
// Assim, se o HD externo era E: e hoje virou F:, o Klipfy continua achando tudo.
// =====================================================================================

using System;
using System.IO;

namespace Klipfy;

/// <summary>De onde veio o arquivo.</summary>
static class Origin
{
    public const string Klipfy = "klipfy";   // baixado pelo Klipfy (tem o ID da plataforma)
    public const string Local = "local";     // já estava no PC
}

/// <summary>Um disco (HD, SSD, pendrive, HD externo).</summary>
sealed class VolumeRow
{
    public long Id;
    public string Serial = "";   // número de série do disco, ex.: "A1B2-C3D4"
    public string Label = "";    // nome do disco, ex.: "HD Projetos"
    public string Root = "";     // letra de hoje, ex.: "D:\"
    public bool Online;          // está conectado agora?
}

/// <summary>Uma pasta que a biblioteca vigia.</summary>
sealed class FolderRow
{
    public long Id;
    public long VolumeId;
    public string RelPath = "";  // "" = o disco inteiro
    // Preenchidos na hora de ler (vêm da tabela de discos):
    public string VolumeLabel = "";
    public string Root = "";
    public bool Online;

    public string FullPath => Root == "" ? "" : Path.Combine(Root, RelPath);
    public string Display => RelPath == "" ? $"{Root.TrimEnd('\\')} (disco inteiro)" : FullPath;
}

/// <summary>Um vídeo ou música da biblioteca.</summary>
sealed class MediaItem
{
    public string Id = "";             // ex.: "youtube-dQw4w9WgXcQ", "tiktok-7711450944206081298", "local-9f2c..."
    public string Origin = "";         // Origin.Klipfy ou Origin.Local
    public string Platform = "";       // YouTube, TikTok... ou "Local"
    public string? RemoteId;           // o ID na plataforma (dQw4w9WgXcQ)
    public string? Url;                // link de origem (quando sabemos)
    public string Title = "";
    public string Kind = "video";      // "video" ou "audio"
    public string Ext = "";
    public long VolumeId;
    public string RelPath = "";
    public long Size;
    public long MTime;                 // data de modificação do arquivo (ticks UTC)
    public string Fingerprint = "";    // "impressão digital" do conteúdo
    public double Duration;            // segundos (0 = ainda não lido)
    public int Width, Height;
    public bool Probed;                // já leu duração/resolução com o ffprobe?
    public DateTime AddedAt;
    public double Position;            // onde parou de assistir (segundos)
    public bool Watched;
    public DateTime? LastPlayed;

    // Preenchidos na leitura (tabela de discos):
    public string Root = "";
    public bool Online;
    public string VolumeLabel = "";

    public string FullPath => Path.Combine(Root, RelPath);
    public bool IsAudio => Kind == "audio";
    public string ThumbPath => Library.ThumbFile(Id);
}
