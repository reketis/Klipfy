// =====================================================================================
// ToolRegistry.cs  —  A LISTA DE FERRAMENTAS DO MENU LATERAL
// =====================================================================================
// O menu do modo usuário é montado A PARTIR DESTA LISTA. Para adicionar uma ferramenta nova:
//   1. crie a pasta Modules/NomeDaFerramenta com o motor (NomeEngine.cs) e a página (NomePage.xaml)
//   2. registre o "case" no Jobs.Execute (Core/Jobs.cs)
//   3. acrescente UMA linha aqui embaixo
// Nenhum outro arquivo precisa mudar.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Windows.Controls;

namespace Klipfy;

/// <param name="Tag">Nome interno da página (usado em Navigate).</param>
/// <param name="Label">Texto do menu (com o ícone na frente).</param>
/// <param name="Create">Cria a página. Recebe o IShell para a página conversar com a janela.</param>
/// <param name="Bottom">true = fica no grupo de baixo do menu (ex.: Ajustes).</param>
record ToolInfo(string Tag, string Label, Func<IShell, UserControl> Create, bool Bottom = false);

static class ToolRegistry
{
    public static readonly IReadOnlyList<ToolInfo> All = new List<ToolInfo>
    {
        new("download", "⬇   Baixar",    shell => new DownloadPage(shell)),
        new("convert",  "🔄   Converter", shell => new ConvertPage(shell)),
        // Futuras ferramentas entram aqui, ex.:
        // new("library",    "📚   Biblioteca",  shell => new LibraryPage(shell)),
        // new("transcribe", "📝   Transcrever", shell => new TranscribePage(shell)),

        new("settings", "⚙   Ajustes",   shell => new SettingsPage(shell), Bottom: true),
    };
}
