// =====================================================================================
// IShell.cs  —  O "CONTRATO" ENTRE A JANELA E AS PÁGINAS DOS MÓDULOS
// =====================================================================================
// A janela do modo usuário (UserWindow) é só a "casca": menu lateral + painel de atividade.
// Cada módulo (Baixar, Converter, e os futuros) tem a sua PÁGINA, e a página não conhece
// a janela por dentro: ela só conversa com ela por esta interface.
//
// Por que uma interface? Porque assim a página não depende de COMO a janela é feita.
// Se amanhã a janela mudar inteira (o novo design), as páginas continuam funcionando,
// desde que a janela continue cumprindo este contrato.
// =====================================================================================

using System;
using System.Threading.Tasks;

namespace Klipfy;

interface IShell
{
    /// <summary>Roda um ou mais pedidos no motor, mostrando o progresso no painel de atividade.
    /// Devolve true se TODOS deram certo.</summary>
    Task<bool> RunAsync(RunRequest[] requests, string title);

    /// <summary>Nada rodando e o motor não está atualizando: pode iniciar tarefas.</summary>
    bool IsFree { get; }

    /// <summary>A atualização automática do motor está em andamento.</summary>
    bool IsUpdating { get; }

    /// <summary>Texto do estado do motor ("Motor pronto ✓", "Faltam componentes...").</summary>
    string EngineText { get; }

    /// <summary>Avisa as páginas quando IsFree/IsUpdating/EngineText mudam (para habilitar botões etc.).</summary>
    event Action? StateChanged;

    /// <summary>Abre a página de um módulo pelo nome (Tag), ex.: "download".</summary>
    void Navigate(string tag);

    /// <summary>Atualiza o motor agora (botão em Ajustes).</summary>
    Task UpdateEngineNow();
}

/// <summary>Opcional: páginas que querem saber quando aparecem na tela (para recarregar dados).</summary>
interface IShellPage
{
    void OnShown();
}
