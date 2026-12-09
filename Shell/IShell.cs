// =====================================================================================
// IShell.cs  —  O "CONTRATO" ENTRE A JANELA E AS PÁGINAS DOS MÓDULOS
// =====================================================================================
// A janela (UserWindow) é só a "casca": menu lateral, painel de fila, terminal do modo dev,
// avisos (toasts) e janelinhas de confirmação. Cada módulo (Baixar, Converter, e os futuros)
// tem a sua PÁGINA, e a página só conversa com a janela por esta interface.
//
// Por que uma interface? Porque assim a página não depende de COMO a janela é feita.
// Se a janela mudar inteira, as páginas continuam funcionando, desde que a janela
// continue cumprindo este contrato.
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Klipfy;

interface IShell
{
    /// <summary>Roda um ou mais pedidos no motor, mostrando o progresso no painel de fila.
    /// Devolve true se TODOS deram certo.</summary>
    Task<bool> RunAsync(RunRequest[] requests, string title);

    /// <summary>Nada rodando e o motor não está atualizando: pode iniciar tarefas.</summary>
    bool IsFree { get; }

    /// <summary>A atualização automática do motor está em andamento.</summary>
    bool IsUpdating { get; }

    /// <summary>Modo dev ligado (Ctrl+D): páginas mostram as partes técnicas.</summary>
    bool IsDevMode { get; }

    /// <summary>Texto do estado do motor ("Motor pronto ✓", "Faltam componentes...").</summary>
    string EngineText { get; }

    /// <summary>Avisa as páginas quando algo acima muda (ocupado/livre, modo dev, motor).</summary>
    event Action? StateChanged;

    /// <summary>Abre a página de um módulo pelo nome (Tag), ex.: "download".</summary>
    void Navigate(string tag);

    /// <summary>Atualiza o motor agora (botão em Ajustes).</summary>
    Task UpdateEngineNow();

    /// <summary>Mostra um aviso rápido no canto da tela. kind: "info", "success", "warning", "error".</summary>
    void ShowToast(string message, string kind = "info");

    /// <summary>Janelinha de confirmação dentro do app (sem a caixa cinza do Windows).</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>Entrega arquivos para outra ferramenta e abre ela (ex.: Biblioteca -> Converter).</summary>
    void SendFiles(string tag, IEnumerable<string> files);
}

/// <summary>Página que aceita receber arquivos de outra página (ex.: o Converter).</summary>
interface IAcceptsFiles
{
    void AcceptFiles(IEnumerable<string> files);
}

/// <summary>O que uma página pode (opcionalmente) dizer para a janela.</summary>
interface IShellPage
{
    /// <summary>A página acabou de aparecer (bom para recarregar dados).</summary>
    void OnShown();

    /// <summary>Título do painel de fila à direita, ou null para a página ocupar a largura toda.</summary>
    string? ActivityTitle { get; }

    /// <summary>A ação principal da página (o Ctrl+Enter chama isto).</summary>
    void PrimaryAction();
}
