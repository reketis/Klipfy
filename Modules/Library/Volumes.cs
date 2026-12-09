// =====================================================================================
// Volumes.cs  —  QUAIS DISCOS ESTÃO CONECTADOS AGORA?
// =====================================================================================
// Cada disco formatado tem um NÚMERO DE SÉRIE (ex.: A1B2-C3D4). A letra (C:, D:, E:...)
// pode mudar quando você pluga o HD em outra porta, mas o número de série não.
// Por isso a biblioteca guarda os arquivos por (número de série + caminho sem a letra).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Klipfy;

/// <summary>Um disco conectado agora.</summary>
record LiveVolume(string Serial, string Label, string Root, DriveType Type);

static class Volumes
{
    // Função do próprio Windows (kernel32.dll) que lê o número de série do disco.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string rootPathName, StringBuilder? volumeNameBuffer, int volumeNameSize,
        out uint volumeSerialNumber, out uint maximumComponentLength, out uint fileSystemFlags,
        StringBuilder? fileSystemNameBuffer, int fileSystemNameSize);

    /// <summary>Lista os discos conectados (internos, externos e pendrives). Rede e CD ficam de fora.</summary>
    public static List<LiveVolume> Live()
    {
        var list = new List<LiveVolume>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                if (!d.IsReady) continue;
                var serial = Serial(d.RootDirectory.FullName);
                if (serial == null) continue;
                var label = string.IsNullOrWhiteSpace(d.VolumeLabel)
                    ? (d.DriveType == DriveType.Removable ? "Disco removível" : "Disco local")
                    : d.VolumeLabel;
                list.Add(new LiveVolume(serial, label, d.RootDirectory.FullName, d.DriveType));
            }
            catch { }   // disco sumiu no meio da leitura: ignora
        }
        return list;
    }

    /// <summary>Número de série do disco onde fica "root" (ex.: "D:\"), ou null.</summary>
    public static string? Serial(string root)
    {
        if (!OperatingSystem.IsWindows()) return "LINUX-" + root;   // só para testes fora do Windows
        if (!GetVolumeInformationW(root, null, 0, out var serial, out _, out _, null, 0)) return null;
        return $"{serial >> 16:X4}-{serial & 0xFFFF:X4}";
    }

    /// <summary>Separa um caminho completo em (raiz do disco, caminho dentro do disco).
    /// Ex.: "D:\Vídeos\a.mp4" -> ("D:\", "Vídeos\a.mp4").</summary>
    public static (string root, string rel) Split(string fullPath)
    {
        var full = Path.GetFullPath(fullPath);
        var root = Path.GetPathRoot(full) ?? "";
        var rel = full.Substring(root.Length).TrimEnd('\\', '/');
        return (root, rel);
    }
}
