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
│  ├─ Convert/
│  │  ├─ ConvertEngine.cs     Converter / comprimir / extrair áudio (ffmpeg)
│  │  └─ ConvertPage.xaml     Página "Converter" do modo usuário
│  ├─ Library/                ← a Biblioteca
│  │  ├─ Library.cs           O cérebro: varredura, movidos/apagados, discos, vigias de pasta, miniaturas
│  │  ├─ LibraryDb.cs         Banco SQLite (%LOCALAPPDATA%\Klipfy\biblioteca.db)
│  │  ├─ LibraryModels.cs     As fichas: MediaItem, VolumeRow, FolderRow
│  │  ├─ MediaIdentity.cs     O "RG" de cada arquivo (ID do Klipfy ou impressão digital)
│  │  ├─ Volumes.cs           Discos conectados, pelo número de série
│  │  ├─ FileProbe.cs         ffprobe (duração/resolução/link gravado) e miniaturas (ffmpeg)
│  │  ├─ LibraryPage.xaml     Página "Biblioteca" (grade virtualizada)
│  │  ├─ LibraryTree.cs       A árvore de pastas (coleções e "temporadas"), usada pela página e pelo Hub
│  │  └─ PlayerWindow.xaml    Player com VLC (LibVLCSharp)
│  └─ Hub/                    ← streaming na rede de casa
│     ├─ HubServer.cs         Servidor (Kestrel): API da biblioteca, streaming, conversão ao vivo
│     ├─ HubPage.xaml         Página "Hub": liga/desliga, endereço, código de acesso
│     └─ web/                 O app do Hub (HTML/CSS/JS), embutido no Klipfy.exe
│
├─ Shell/                     ← a "casca" do modo usuário
│  ├─ IShell.cs               Contrato entre a janela e as páginas
│  ├─ ToolRegistry.cs         A lista de ferramentas do menu lateral
│  └─ SettingsPage.xaml       Página "Ajustes"
│
├─ UserWindow.xaml            A janela: menu lateral + página + fila à direita + terminal do modo dev (Ctrl+D)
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

## Biblioteca

- **O arquivo nunca vai para o banco.** O banco guarda só a ficha: ID, título, disco (número de série) e caminho sem a letra.
- **ID que não muda:** baixado pelo Klipfy = `plataforma-ID` (ex.: `youtube-dQw4w9WgXcQ`, lido do `[ID]` no nome ou do link
  gravado dentro do arquivo); do PC = `local-` + impressão digital (tamanho + começo + fim do arquivo).
- **Movido/renomeado** = mesma impressão digital em outro lugar: só atualiza o caminho. **Apagado** = some da lista.
- **Disco desconectado** = as fichas ficam (offline). Quando ele volta, a pasta é relida.
- O Baixar avisa a Biblioteca a cada arquivo pronto (`Library.RegisterDownload`).
- O **Hub** (próxima etapa) vai ler este mesmo banco para transmitir pela rede de casa.

## Hub (streaming na rede de casa)

- O **Klipfy do PC é o servidor** (`HubServer`, Kestrel na porta 8090). O **Hub é só quem assiste**: hoje o app web
  (abre em qualquer navegador da casa); depois, o app Android, usando a MESMA API.
- A API entrega a biblioteca já organizada (`LibraryTree`), as miniaturas e o vídeo com Range (dá para pular).
- Formatos que o navegador não abre (MKV, AVI, HEVC...) são convertidos ao vivo pelo ffmpeg (`/api/transcode`);
  vídeo que já é H.264 só troca de "caixa" (quase não usa o PC). `/api/seekpoint` diz onde o vídeo vai começar de verdade.
- O progresso volta para o mesmo banco: "continuar assistindo" funciona entre PC, celular e TV.
- Código de acesso opcional (cookie `kcode`).

## Vexa (controle por voz e chat)

- O Vexa controla o Klipfy **aberto** por um *named pipe* local (`Klipfy.Vexa.v1`, só do seu usuário do Windows, sem rede).
- `Shell/VexaBridge.cs` recebe uma linha JSON (`{"acao":"baixar","links":"..."}`) e responde outra (`{"ok":true,"mensagem":"..."}`).
  Tudo passa pelos mesmos caminhos dos botões (`RunAsync`, Biblioteca, player, Hub): o que o Vexa pede aparece na janela.
- Klipfy ocupado? O pedido do Vexa espera numa fila própria da ponte e começa sozinho quando a tarefa atual termina.
- `UserWindow.Vexa.cs` e `Modules/Library/PlayerWindow.Vexa.cs` são partes extras (partial) das classes, só com o que a ponte precisa.
- `Klipfy.exe --vexa` abre a janela minimizada (é assim que o Vexa abre o Klipfy quando ele está fechado).
- A ponte só existe na SUA edição. A pública (`-p:PublicBuild=true`) não abre o canal.
- Ações: ping, status, baixar, converter, cancelar, tentar_falhas, motor, sondar, buscar_biblioteca, recentes,
  continuar_assistindo, pastas_biblioteca, adicionar_pasta, reescanear, tocar, player, abrir_pasta, marcar_assistido,
  enviar_para_converter, abrir, hub, configurar, historico.
