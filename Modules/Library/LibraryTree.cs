// =====================================================================================
// LibraryTree.cs  —  A ÁRVORE DE PASTAS DA BIBLIOTECA (coleções e "temporadas")
// =====================================================================================
// Monta, a partir do caminho de cada arquivo, a árvore que a tela mostra:
//   pasta da biblioteca (coleção)  ->  subpastas ("temporadas")  ->  vídeos
// Fica separada da tela porque DOIS lugares usam: a página Biblioteca (WPF) e o Hub
// (o servidor que manda a mesma organização para o celular/TV).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Klipfy;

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


static class LibraryTree
{
    /// <summary>"child" está dentro de "parent"? (caminhos sem a letra do disco; "" = disco inteiro)</summary>
    static bool IsInside(string child, string parent)
    {
        // Compara com "\" sempre (o caminho pode vir com / ou \).
        child = child.Replace('/', '\\');
        parent = parent.Replace('/', '\\').TrimEnd('\\');
        return parent == "" ||
               child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
               child.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase);
    }

    static readonly char[] Seps = { '\\', '/' };

    /// <summary>Nome da pasta onde o arquivo está (ex.: "Jogos multiplayer").</summary>
    public static string FolderOf(MediaItem m)
    {
        var parts = m.RelPath.Split(Seps, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[^2] : m.VolumeLabel;
    }

    /// <summary>Monta as coleções (uma por pasta da biblioteca) com as subpastas dentro.</summary>
    public static List<LibNode> Build(IEnumerable<MediaItem> items, IEnumerable<FolderRow> watched)
    {
        var roots = new Dictionary<string, LibNode>();
        // As pastas mais "fundas" primeiro: um arquivo pertence à pasta vigiada mais específica.
        var folders = watched.OrderByDescending(f => f.RelPath.Length).ToList();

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

    public static LibNode? Find(List<LibNode> roots, string? key)
    {
        if (key == null) return null;
        var parts = key.Split('/');
        var node = roots.FirstOrDefault(r => r.Key == parts[0]);
        for (int i = 1; node != null && i < parts.Length; i++)
            node = node.Children.TryGetValue(parts[i], out var c) ? c : null;
        return node;
    }
}
