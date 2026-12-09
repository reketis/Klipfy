// =====================================================================================
// ToolRegistry.cs  —  A LISTA DE FERRAMENTAS DO MENU LATERAL
// =====================================================================================
// O menu é montado A PARTIR DESTA LISTA. Para adicionar uma ferramenta nova:
//   1. crie a pasta Modules/NomeDaFerramenta com o motor (NomeEngine.cs) e a página (NomePage.xaml)
//   2. registre o "case" no Jobs.Execute (Core/Jobs.cs)
//   3. acrescente UMA linha aqui embaixo
// Nenhum outro arquivo precisa mudar.
//
// Ícones: caracteres da fonte de ícones do Windows (Segoe Fluent Icons / Segoe MDL2 Assets).
// Lista com os códigos: https://learn.microsoft.com/windows/apps/design/style/segoe-fluent-icons-font
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Windows.Controls;

namespace Klipfy;

/// <param name="Tag">Nome interno da página (usado em Navigate).</param>
/// <param name="Label">Texto do menu.</param>
/// <param name="Icon">Ícone (um caractere da fonte de ícones do Windows).</param>
/// <param name="Create">Cria a página. Recebe o IShell para a página conversar com a janela.</param>
/// <param name="DevLabel">Texto do menu no modo dev (null = o mesmo).</param>
record ToolInfo(string Tag, string Label, string Icon, Func<IShell, UserControl> Create, string? DevLabel = null);

static class ToolRegistry
{
    public static readonly IReadOnlyList<ToolInfo> All = new List<ToolInfo>
    {
        new("download", "Baixar",    "", shell => new DownloadPage(shell)),
        new("library",  "Biblioteca", "\uE8F1", shell => new LibraryPage(shell)),
        new("convert",  "Converter", "", shell => new ConvertPage(shell)),
        new("hub",      "Hub",       "\uE7F4", shell => new HubPage(shell)),
        // Futuras ferramentas entram aqui, ex.:
        // new("transcribe", "Transcrever", "", shell => new TranscribePage(shell)),
        new("settings", "Ajustes",   "", shell => new SettingsPage(shell), DevLabel: "Ferramentas"),
    };
}
