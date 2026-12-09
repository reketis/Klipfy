// =====================================================================================
// App.xaml.cs  —  A "PORTA DE ENTRADA" DO PROGRAMA
// =====================================================================================
// É a primeira coisa que roda quando o Klipfy.exe abre. Faz três trabalhos:
//   1. Instala "redes de segurança" que capturam qualquer erro não tratado (construtor).
//   2. Decide se abre a JANELA (uso normal) ou roda SEM JANELA (modo Vex/automação) (OnStartup).
//   3. Registra erros num arquivo crash.log e mostra uma caixa de mensagem (Report).
//
// Este arquivo é a metade "código" da classe App. A outra metade é o App.xaml (cores e estilos).
// As duas se juntam por causa da palavra "partial" abaixo.
// =====================================================================================

using System;
using System.IO;
using System.Text;                  // Path, Directory, File: para gravar o crash.log
using System.Threading;           // CancellationTokenSource
using System.Threading.Tasks;     // Task, TaskScheduler
using System.Windows;             // Application, MessageBox (biblioteca de janelas do WPF)

namespace Klipfy;

// "partial" = a classe está dividida em vários arquivos. O compilador junta o App.xaml (gera código
// escondido) com este arquivo. ": Application" = herda de Application, a classe base de todo app WPF.
public partial class App : Application
{
    // Evita abrir várias caixas de erro ao mesmo tempo (se 10 erros acontecerem, mostra só uma).
    static bool _showing;

    // Construtor: roda uma vez, logo que o objeto App é criado.
    public App()
    {
        // Três "ganchos" (eventos) para pegar erros que ninguém tratou. Cada um é uma função lambda (s, e) => ...
        // "s" = quem disparou o evento; "e" = informações sobre o erro.

        // 1) Erro na thread da interface (um clique que quebrou algo). Mostra a caixa e marca como tratado (Handled = true),
        //    assim o programa NÃO fecha.
        DispatcherUnhandledException += (s, e) => { Report("Erro na interface", e.Exception, true); e.Handled = true; };
        // 2) Erro fatal em qualquer thread: o .NET vai encerrar o programa, mas pelo menos anotamos o que foi.
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Report("Erro fatal", e.ExceptionObject as Exception, true);
        // 3) Erro dentro de uma Task que ninguém esperou (await). Só grava no log (showBox = false) e marca como observado.
        TaskScheduler.UnobservedTaskException += (s, e) => { Report("Erro em segundo plano", e.Exception, false); e.SetObserved(); };
    }

    // OnStartup roda quando o WPF está iniciando o app. "override" = substituímos o comportamento padrão.
    // "async void" é aceitável aqui porque é um manipulador de evento (não dá para devolver Task).
    // "e.Args" = os argumentos de linha de comando: Klipfy.exe arg0 arg1 arg2 ...
    protected override async void OnStartup(StartupEventArgs e)
    {
        // 1. MODO NORMAL (com janela): abre a UserWindow (modo usuário ou dev, o último usado).
        // Sem argumentos = você deu duplo-clique no .exe.
        // "--vexa" = o Vexa abriu o Klipfy para controlar: abre a janela MINIMIZADA (a ponte do Vexa liga junto).
        bool peloVexa = e.Args.Length == 1 && e.Args[0].Equals("--vexa", StringComparison.OrdinalIgnoreCase);
        if (peloVexa)
        {
            base.OnStartup(e);
            Window wv = new UserWindow { WindowState = WindowState.Minimized, ShowActivated = false };
            MainWindow = wv;
            wv.Show();
            return;
        }
        if (e.Args.Length == 0)
        {
            base.OnStartup(e);
            // Uma janela só: o modo dev agora é ligado DENTRO dela (Ctrl+D), e ela lembra o último modo.
            // (A MainWindow antiga não é mais aberta; pode ser apagada do projeto.)
            Window w = new UserWindow();
            MainWindow = w;
            w.Show();
            return;
        }

        // 2. MODO VEX (BACKEND / HEADLESS): Impede a abertura da janela (não chama base.OnStartup)
        // Com argumentos: o programa funciona como ferramenta de linha de comando, sem janela.
        // Como não há janela, o WPF fecharia o app logo. OnExplicitShutdown = "só fecha quando eu mandar" (Shutdown).
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Lê cada argumento por POSIÇÃO. A palavra "none" significa "não informado" e vira o valor padrão.
        // Formato:  Klipfy.exe <operação> <link-ou-arquivo> <formato> <destino> <pasta-custom>
        // Exemplo:  Klipfy.exe web https://youtu.be/xxxx mp3 desktop none
        // A construção "condição ? A : B" é o operador ternário (um if/else de uma linha).
        string op = e.Args.Length > 0 && e.Args[0] != "none" ? e.Args[0] : "web";           // padrão: web
        string input = e.Args.Length > 1 && e.Args[1] != "none" ? e.Args[1] : "";            // padrão: vazio
        string format = e.Args.Length > 2 && e.Args[2] != "none" ? e.Args[2] : "best";       // padrão: best
        string dest = e.Args.Length > 3 && e.Args[3] != "none" ? e.Args[3] : "downloads";    // padrão: Downloads
        string customPath = e.Args.Length > 4 && e.Args[4] != "none" ? e.Args[4] : "";       // padrão: vazio

        // Monta o mesmo "pedido" que a janela monta quando você clica em Iniciar.
        var req = new RunRequest(op, input, format, dest, customPath);

        // Aqui o Emitter escreve no CONSOLE em vez de numa caixa de texto.
        // Cada linha sai assim:  [STEP] Baixando...   /   [OK] Concluído com sucesso!   /   [ERR] ...
        // É esse formato que o programa chamador (Vex) lê e interpreta.
        // Escreve SEMPRE em UTF-8 (o console padrão usa outra codificação e estraga acentos nos caminhos,
        // o que impediria o Vexa de encontrar o arquivo informado em [FILE]).
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var emitter = new Emitter(async (kind, text) =>
        {
            await stdout.WriteLineAsync($"[{kind}] {text}");
        });

        // Fonte de cancelamento que nunca é acionada neste modo (não há botão Cancelar).
        // "using var" libera o objeto no fim do método.
        using var cts = new CancellationTokenSource();
        // Executa o trabalho e espera acabar. Mesmo motor (Jobs) que a janela usa.
        bool sucesso = await Jobs.Execute(req, emitter, cts.Token);

        // Encerra o app devolvendo o "código de saída": 0 = sucesso, 1 = falha.
        // Quem chamou o Klipfy.exe pode ler esse número para saber se deu certo.
        Shutdown(sucesso ? 0 : 1);
    }

    /// <summary>
    /// Troca entre o modo usuário e o modo dev: salva a escolha, abre a outra janela e fecha a atual.
    /// A nova janela é aberta ANTES de fechar a antiga: se fechasse primeiro, o app ficaria sem
    /// nenhuma janela e o WPF encerraria o programa.
    /// </summary>
    public static void SwitchMode(string mode, Window from)
    {
        Settings.UiMode = mode;
        Window w = new UserWindow();
        Current.MainWindow = w;
        w.Show();
        from.Close();
    }

    // Grava o erro no crash.log e (opcionalmente) mostra uma caixa de mensagem.
    //   title   -> título do erro; ex.: "Erro na interface"
    //   ex      -> a exceção (pode ser null, por isso "Exception?")
    //   showBox -> true = mostra MessageBox; false = só grava no arquivo
    static void Report(string title, Exception? ex, bool showBox)
    {
        try
        {
            // Pasta: C:\Users\VOCÊ\AppData\Local\Klipfy
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Klipfy");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "crash.log");
            // AppendAllText = acrescenta no fim do arquivo (não apaga o que já tem).
            // {DateTime.Now:yyyy-MM-dd HH:mm:ss} = data e hora formatadas. \r\n = quebra de linha do Windows.
            File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {title}\r\n{ex}\r\n\r\n");

            // Se não é para mostrar caixa, ou já tem uma aberta, termina aqui.
            if (!showBox || _showing) return;
            _showing = true;
            // MessageBox.Show bloqueia até o usuário clicar em OK.
            MessageBox.Show($"{title}:\r\n\r\n{ex?.Message}\r\n\r\nDetalhes salvos em:\r\n{file}",
                            "Klipfy", MessageBoxButton.OK, MessageBoxImage.Error);
            _showing = false;
        }
        // Se até o ato de registrar o erro falhar, engole em silêncio: não faz sentido lançar um erro dentro do tratador de erros.
        catch { }
    }
}