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
// Emitter = o "megafone" do motor
// -------------------------------------------------------------------------------------
/// <summary>Entrega mensagens "TIPO" + texto para a tela (LOG, STEP, OK, ERR, WARN, PROG, FOLDER, FILE, DONE).</summary>
// "class Emitter(Func<string, string, Task> sink)" usa construtor primário (C# 12):
// o parâmetro "sink" fica disponível dentro da classe inteira.
// Func<string, string, Task> = uma função que recebe (string, string) e devolve Task.
// Ou seja: quem cria o Emitter decide O QUE FAZER com cada mensagem.
//   - Na janela: escreve no log colorido.
//   - No modo Vex: escreve no console como "[TIPO] texto".
// O motor (Jobs) nunca sabe quem está ouvindo. Isso é desacoplamento.
class Emitter(Func<string, string, Task> sink)
{
    // "=>" aqui é um método de uma linha (expression-bodied).
    // Troca quebras de linha por espaço, porque cada mensagem precisa caber em UMA linha.
    // "kind" é o tipo da mensagem: LOG, STEP, OK, ERR, WARN, PROG, FOLDER ou DONE.
    public Task Send(string kind, string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ");
        LogFile.Write(kind, text);   // NOVO: toda mensagem também vai para o arquivo
        return sink(kind, text);
    }

    // Tap = "grampo": cria um Emitter NOVO que deixa alguém espiar cada mensagem
    // e depois entrega ela normalmente para o mesmo destino (janela ou console).
    // Chama "sink" direto, e não "Send": assim a mensagem não é gravada duas vezes no log
    // (o Send do Emitter novo já grava uma vez).
    public Emitter Tap(Action<string, string> spy) => new((k, t) =>
    {
        spy(k, t);
        return sink(k, t);
    });
}
