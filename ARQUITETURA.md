# Arquitetura do Klipfy

O Klipfy é organizado em **módulos**. Cada ferramenta (Baixar, Converter, e as futuras) vive na sua própria pasta, com um **motor** (a lógica) e uma **página** (a tela do modo usuário).

```
KlipfyVexa/
├─ Core/                      ← o que TODOS os módulos usam
│  ├─ Models.cs               RunRequest: o "pedido de trabalho"
│  ├─ Jobs.cs                 Porta de entrada (Jobs.Execute) + serviços compartilhados
│  ├─ Emitter.cs              O "megafone": motor -> tela (ou console, no modo Vexa)
│  ├─ Tools.cs                Acha o yt-dlp, o ffmpeg e o Deno no PC
│  ├─ Settings.cs             Preferências salvas (pasta, cookies, modo da interface...)
│  └─ LogFile.cs              Log diário em %LOCALAPPDATA%\Klipfy\logs
│
├─ Modules/
│  ├─ Download/
│  │  ├─ DownloadEngine.cs    A fila: playlists, pausas anti-bloqueio, histórico, repescagem...
│  │  └─ DownloadPage.xaml    Página "Baixar" do modo usuário
│  └─ Convert/
│     ├─ ConvertEngine.cs     Converter / comprimir / extrair áudio (ffmpeg)
│     └─ ConvertPage.xaml     Página "Converter" do modo usuário
│
├─ Shell/                     ← a "casca" do modo usuário
│  ├─ IShell.cs               Contrato entre a janela e as páginas
│  ├─ ToolRegistry.cs         A lista de ferramentas do menu lateral
│  └─ SettingsPage.xaml       Página "Ajustes"
│
├─ UserWindow.xaml            A janela: menu lateral + página + fila à direita + terminal do modo dev (Ctrl+D)
├─ MainWindow.xaml            (antiga, não é mais aberta: pode apagar com git rm)
└─ App.xaml(.cs)              Início: abre o modo salvo, ou roda sem janela (modo Vexa)
```

## Como uma tarefa anda

```
Página (ex.: DownloadPage)
   │  monta um RunRequest("web", links, formato, destino)
   ▼
IShell.RunAsync  (UserWindow)  ──► mostra o painel de atividade
   │
   ▼
Jobs.Execute  ──► "web" ──► DownloadEngine.Run
                  "local" ─► ConvertEngine.Run
   │
   │  o motor fala pelo Emitter: QUEUE, ITEM, RESULT, PROG, LOG, ERR...
   ▼
UserWindow.Handle  ──► atualiza a lista, a barra e o resumo
(no modo dev, o terminal embaixo mostra tudo como log; no modo Vexa, vira texto no console)
```

## Como adicionar uma ferramenta nova (ex.: Transcrever)

1. Crie a pasta `Modules/Transcribe/`.
2. Motor: `TranscribeEngine.cs` com
   `public static async Task<bool> Run(RunRequest req, Emitter o, CancellationToken ct)`.
   Use os serviços de `Jobs` (`Jobs.RunProcess`, `Jobs.EnsureDeps`, `Jobs.ResolveDestination`...).
3. Em `Core/Jobs.cs`, no `Execute`, acrescente: `case "transcribe": return await TranscribeEngine.Run(req, o, ct);`
4. Página: `TranscribePage.xaml` (um `UserControl`) com um construtor que recebe o `IShell`.
   Para rodar algo: `await _shell.RunAsync(new[] { new RunRequest("transcribe", ...) }, "Transcrevendo…");`
5. Em `Shell/ToolRegistry.cs`, acrescente uma linha:
   `new("transcribe", "📝   Transcrever", shell => new TranscribePage(shell)),`

Pronto: a ferramenta aparece no menu, usa o mesmo painel de atividade, funciona no modo Vexa
e nada do que já existia foi mexido.

## Regras da casa

- **Motor não conhece tela.** Nada em `Core/` ou `*Engine.cs` usa WPF. É isso que permite o modo Vexa (sem janela).
- **Página não conhece a janela.** Página fala só com o `IShell`. Trocar o design da janela não quebra as páginas.
- **Uma ferramenta = uma pasta.** Se um arquivo precisa ser mexido por duas ferramentas diferentes, ele provavelmente pertence a `Core/`.
