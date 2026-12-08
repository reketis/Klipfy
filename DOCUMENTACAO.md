# Klipfy 2.0 — Documentação técnica e guia para refazer do zero

> Esta documentação descreve o projeto enviado em `KlipfyVexa.zip`.
> Entendi que "Flipify" no seu áudio é o **Klipfy** (o nome que está em todo o código).
> Todos os arquivos desta pasta têm o código **idêntico ao original**, apenas com comentários adicionados.

---

## 1. O que o Klipfy é

O Klipfy é um aplicativo **Windows desktop** (C# + WPF + .NET 8) que funciona como uma **interface gráfica para dois programas de linha de comando**:

| Programa | Para que serve | Quem fornece |
|---|---|---|
| **yt-dlp** | Baixar vídeo/áudio de YouTube, TikTok, Instagram, X, Facebook e centenas de sites | projeto open source separado |
| **ffmpeg** | Converter, comprimir e extrair áudio de arquivos | projeto open source separado |

**O Klipfy não baixa nem converte nada por conta própria.** Ele monta os argumentos certos, abre esses programas escondidos, lê o que eles escrevem e mostra numa tela bonita. Entender essa ideia é entender 80% do projeto.

---

## 2. Tudo que ele pode fazer (funcionalidades)

### Aba "YouTube / Instagram" (operação `web`)
- Baixa de qualquer site que o yt-dlp suporte, inclusive **playlists** (arquivos numerados `001 - Título [id].mp4`).
- 4 formatos: MP4 melhor qualidade, MP4 até 1080p, MP3 (qualidade máxima), M4A.

### Aba "TikTok" (operação `tiktok`)
- **Vídeo**: baixa para um arquivo temporário e **reconverte para H.264 + AAC**, para abrir em qualquer aparelho/editor. Apaga o temporário no final.
- **Áudio**: extrai MP3 direto.

### Aba "Converter arquivo" (operação `local`)
- Converter para MP4 (H.264, crf 22).
- **Comprimir** vídeo: limita a 1080p, crf 28, e mostra o quanto reduziu (ou aumentou).
- Extrair áudio em MP3 (320 kbps) ou M4A (sem reencodar).
- Botão "Procurar…" abre o seletor de arquivos do Windows.

### Aba "Ferramentas"
- **Atualizar motor** (`update`): atualiza o yt-dlp (`yt-dlp -U`, com plano B via winget).
- **Instalar dependências** (`install`): instala yt-dlp e FFmpeg via winget.
- **Desinstalar** (`uninstall`): remove os dois (com confirmação).

### Recursos transversais
- **Destino configurável**: Downloads, Área de Trabalho, pasta ao lado do programa/arquivo, ou pasta personalizada.
- **Nunca sobrescreve** conversões locais (cria `1_convertido_...`, `2_...`).
- **Detecção automática** das ferramentas (pasta `tools`, PATH, winget) e selos ✓/✗ no cabeçalho.
- **Log colorido** com barra de progresso, botão **Cancelar** (mata o processo e seus filhos) e botão **Abrir pasta**.
- **Tela cheia** com F11 / sair com Esc.
- **Registro de falhas** em `%LocalAppData%\Klipfy\crash.log`.
- **Modo Vex (sem janela)**: o mesmo .exe roda como ferramenta de linha de comando (seção 6).

---

## 3. Estrutura do projeto

```
KlipfyVexa/
├── Klipfy.csproj          Configuração do projeto (como compilar)
├── App.xaml               Cores e estilos globais + qual janela abrir
├── App.xaml.cs            Ponto de entrada: modo janela x modo Vex, captura de erros
├── MainWindow.xaml        Desenho da tela
├── MainWindow.xaml.cs     Lógica da tela (cliques, abas, log)
├── Core.cs                O MOTOR: achar ferramentas, rodar processos, baixar, converter
├── klipfy.ico             Ícone
└── README.md              Como rodar e publicar
```

Pastas `bin/`, `obj/` e `.vs/` são geradas automaticamente. Ficam de fora desta análise (veja a dica na seção 8).

### Mapa de dependências entre os arquivos

```
        App.xaml.cs ───────────┐          (modo Vex: cria RunRequest e Emitter -> console)
                               ▼
MainWindow.xaml ⇄ MainWindow.xaml.cs ──► Core.cs  (Jobs.Execute)
 (desenho)          (lógica da tela)        │
                                            ├─► Tools   (acha yt-dlp / ffmpeg / winget)
                                            └─► RunProcess ──► yt-dlp / ffmpeg / winget
```

A **regra de ouro** do projeto: `Core.cs` não conhece a tela. Ele só recebe um `RunRequest` e fala com o mundo por um `Emitter`. Por isso o mesmo motor serve para a janela e para o modo Vex.

---

## 4. Cada arquivo em detalhe

### 4.1 `Klipfy.csproj`
Receita de compilação. Pontos importantes: `OutputType=WinExe` (app com janela, sem console), `net8.0-windows` + `UseWPF` (habilita WPF), `Nullable` (o compilador vigia `null`), `ImplicitUsings` (usings automáticos) e `Resource Include="klipfy.ico"` (embute o ícone no .exe).

### 4.2 `App.xaml` (+ `App.xaml.cs`)
- **App.xaml**: `StartupUri="MainWindow.xaml"` diz qual janela abrir. Em `Application.Resources` fica o "CSS" do app: 13 pincéis de cor (`BgBrush`, `CyanBrush`...) e estilos de `Button` (`Btn`, `GhostBtn`, `GreenBtn`, `RedBtn`), `TextBox`, `RadioButton` como cartão (`Card`) e como aba (`Tab`), e o rótulo `Cap`.
- **App.xaml.cs**:
  - *Construtor*: pendura 3 tratadores de erro global (interface, fatal, tarefas em segundo plano).
  - `OnStartup`: **bifurca o programa**. Sem argumentos → abre a janela. Com argumentos → modo Vex (sem janela).
  - `Report`: grava o erro em `crash.log` e mostra uma caixa de mensagem (uma por vez).

### 4.3 `MainWindow.xaml`
Layout em um `Grid` de 4 linhas: cabeçalho (nome + selos + botão Instalar), abas, conteúdo (painel principal ou painel de ferramentas) e card de log/progresso. Os controles importantes têm `x:Name` para o C# enxergá-los: `TxtInput`, `PnlFormats`, `RdDownloads/RdDesktop/RdApp/RdCustom`, `BtnGo`, `BtnCancel`, `BtnOpen`, `Pb`, `TxtLog`, `TxtProg`, `TxtYt`, `TxtFf`, `MainPane`, `ToolsPane`, `LogCard`.

### 4.4 `MainWindow.xaml.cs`
| Trecho | O que faz |
|---|---|
| `Tabs` (dicionário) | Descreve cada aba (título, dica, rótulo, formatos). A tela é **guiada por dados**. |
| `SetTab` | Reconfigura a tela quando troca de aba; cria os cartões de formato em código. |
| `RefreshDeps` | Procura yt-dlp/ffmpeg em outra thread e pinta os selos. |
| `BtnGo_Click` | Lê a tela, monta o `RunRequest` e chama `RunAsync`. |
| `RunAsync` | Prepara a tela, cria o `Emitter`, roda `Jobs.Execute` em segundo plano, trata cancelamento/erro e destrava a tela no `finally`. |
| `Handle` | Recebe cada mensagem do motor (`LOG`, `STEP`, `OK`, `ERR`, `WARN`, `PROG`, `FOLDER`, `DONE`) e atualiza log/barra/botões. |
| `SetBusy` | Desabilita botões e liga a barra "indeterminada" durante uma tarefa. |
| `ToggleFullScreen` | F11/Esc. |

### 4.5 `Core.cs` (o motor)

**`RunRequest`**: o "pedido de trabalho" (`Operation`, `Input`, `Format`, `Destination`, `CustomPath`).

**`Emitter`**: o "megafone". Quem cria decide o destino das mensagens (caixa de log na janela, ou `Console` no modo Vex).

**`Tools`** (achar programas): ordem de busca → `tools\` ao lado do .exe → pasta do .exe → `PATH` → pastas do winget → busca recursiva em `WinGet\Packages`. `BuildPath()` monta o PATH que será entregue aos processos filhos.

**`Jobs`** (as tarefas):

| Método | Operação | Resumo |
|---|---|---|
| `Execute` | — | `switch` que escolhe a tarefa |
| `EnsureDeps` | `install` | Instala o que falta via winget; confere no disco depois |
| `Update` | `update` | `yt-dlp -U`; se falhar, `winget upgrade` |
| `Uninstall` | `uninstall` | `winget uninstall` dos dois |
| `Local` | `local` | Monta args do ffmpeg por formato; mostra redução de tamanho |
| `Web` | `web` | Monta args do yt-dlp por formato; template de nome com autonumber |
| `TikTok` | `tiktok` | yt-dlp → temporário → ffmpeg → apaga temporário |
| `ResolveDestination` | — | Texto ("desktop", "app"...) → pasta real que existe |
| `UniqueName` | — | Gera nome que não existe ainda |
| `FormatBytes` | — | `1536` → `1.5 KB` |
| **`RunProcess`** | — | **Abre o programa, lê stdout+stderr em paralelo, devolve o código de saída** |
| `Pump` | — | Lê o fluxo separando linhas por `\n` **e** `\r` |

#### Receitas de ffmpeg usadas

| Formato | Argumentos principais | Significado |
|---|---|---|
| MP4 | `-c:v libx264 -preset fast -crf 22 -c:a aac` | H.264 boa qualidade + AAC |
| Comprimir | `-vf scale=...1920x1080... -crf 28 -preset medium -pix_fmt yuv420p -b:a 128k -movflags +faststart` | Reduz resolução (máx. 1080p) e qualidade |
| MP3 | `-vn -b:a 320k` | Só áudio, 320 kbps |
| M4A | `-vn -c:a copy` | Só áudio, copiando o fluxo (sem perda) |

> **crf**: quanto **maior**, menor o arquivo e pior a imagem. ~18–23 = ótima, 28 = comprimida.

#### Receitas de yt-dlp usadas

| Formato | Argumentos | Significado |
|---|---|---|
| best | `-f "bv*+ba[ext=m4a]/bv*+ba/best" --merge-output-format mp4` | Melhor vídeo + melhor áudio, juntos em MP4 |
| 1080 | idem com `[height<=1080]` | Limita a 1080p |
| mp3 | `-x --audio-format mp3 --audio-quality 0` | Extrai áudio |
| m4a | `-x --audio-format m4a` | Extrai áudio |
| comuns | `--newline --windows-filenames --force-overwrites -o <template> <link>` | Uma linha por progresso; nomes válidos no Windows; template de nome |

---

## 5. Fluxo completo de uma execução (exemplo: baixar MP3 do YouTube)

```
1. Você cola o link, escolhe "Áudio MP3" e clica Iniciar
2. BtnGo_Click  -> new RunRequest("web", link, "mp3", "downloads", "")
3. RunAsync     -> cria Emitter (aponta para Handle), liga SetBusy(true)
4. Task.Run(Jobs.Execute)  [thread de fundo]
5. Execute      -> Web(req, ...)
6. Web          -> EnsureDeps (achou yt-dlp e ffmpeg) -> ResolveDestination -> monta args
7. RunProcess   -> abre yt-dlp.exe escondido, lê a saída linha a linha
8. Cada linha   -> Emit -> "PROG" ou "LOG" -> Emitter -> Dispatcher -> Handle (thread da interface)
9. Handle       -> pinta log / atualiza a barra com o % extraído por regex
10. yt-dlp sai com código 0 -> Finish -> "OK Concluído com sucesso!"
11. RunAsync    -> "DONE" -> barra 100% e aparece "Abrir pasta"; finally -> SetBusy(false)
```

---

## 6. Modo Vex (sem janela)

Se o `Klipfy.exe` for aberto **com argumentos**, ele não mostra janela e funciona como linha de comando:

```
Klipfy.exe <operação> <link-ou-arquivo> <formato> <destino> <pasta-custom>
```

Use a palavra `none` para "padrão" em qualquer posição.

| Posição | Nome | Padrão | Valores |
|---|---|---|---|
| 0 | operação | `web` | `web`, `tiktok`, `local`, `update`, `install`, `uninstall` |
| 1 | input | vazio | link ou caminho do arquivo |
| 2 | formato | `best` | `best`, `1080`, `mp3`, `m4a`, `mp4`, `compact` |
| 3 | destino | `downloads` | `downloads`, `desktop`, `app`, `custom` |
| 4 | pasta | vazio | usado só com `custom` |

**Saída**: uma linha por mensagem no formato `[TIPO] texto`, onde TIPO ∈ `LOG, STEP, OK, ERR, WARN, PROG, FOLDER`.
**Código de saída do processo**: `0` = sucesso, `1` = falha.

Exemplo:
```
Klipfy.exe web "https://youtu.be/XXXX" mp3 desktop none
```

> Observação técnica: o projeto é `WinExe` (sem console). A saída só chega a quem chamou se **quem chamou redirecionar a saída do processo** (o que programas como o Vex fazem). Se você der duplo clique com argumentos, não vai ver texto nenhum.

---

## 7. Como rodar e publicar

```powershell
# rodar em modo de teste (na pasta do projeto)
dotnet run

# gerar um .exe único, sem precisar instalar o .NET
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Modo portátil: coloque `yt-dlp.exe` e `ffmpeg.exe` numa pasta `tools\` ao lado do `Klipfy.exe`.

---

## 8. Como refazer o Klipfy do zero (roteiro de estudo)

A ordem importa: **comece pelo motor, no console, e só depois faça a tela.** Assim você testa cada peça isolada e nunca fica perdido num erro de interface sem saber se o problema é o motor.

### Etapa 0 — Preparação
- Instale o **.NET 8 SDK** e o **Visual Studio 2022** (carga de trabalho "Desenvolvimento para desktop com .NET") ou VS Code.
- Instale yt-dlp e ffmpeg à mão e teste no terminal: `yt-dlp "LINK"` e `ffmpeg -i entrada.mp4 saida.mp3`. **Entenda os programas antes de automatizá-los.**
- Pasta de estudo: `dotnet new console -n KlipfyMotor`.

### Etapa 1 — Abrir um programa externo (console)
Meta: rodar `yt-dlp --version` pelo C# e imprimir o resultado.
- Estude: `Process`, `ProcessStartInfo`, `RedirectStandardOutput`, `ExitCode`.
- Desafio: passar um argumento com espaço (um caminho) usando `ArgumentList`.

### Etapa 2 — `Tools.Find`
Meta: achar `ffmpeg.exe` olhando pasta `tools`, depois PATH.
- Estude: `Environment.GetEnvironmentVariable`, `Path.Combine`, `File.Exists`, `yield return`.

### Etapa 3 — `RunProcess` completo
Meta: mostrar a saída do yt-dlp **linha a linha, em tempo real**, e aceitar cancelamento.
- Estude: `async/await`, `Task.WhenAll`, `CancellationToken`, `StreamReader.ReadAsync`.
- Entenda **por que** ler stdout e stderr ao mesmo tempo (deadlock) e **por que** cortar também em `\r`.

### Etapa 4 — `RunRequest`, `Emitter` e `Jobs.Execute`
Meta: um `switch` que chama `Web` e `Local` e imprime mensagens `[TIPO] texto` no console.
- Estude: `record`, `Func<>` / delegates, `switch`.
- Neste ponto você já tem o **modo Vex** funcionando: falta só ler `args`.

### Etapa 5 — As tarefas
Faça nesta ordem (cada uma sobre a anterior): `Web` (só "best") → formatos MP3/M4A/1080 → `Local` (MP4, MP3, M4A) → "comprimir" + `FormatBytes` → `TikTok` (2 passos) → `ResolveDestination` + `UniqueName`.

### Etapa 6 — Instalar via winget
`EnsureDeps`, `Update`, `Uninstall`. Teste `winget install --help` no terminal antes.

### Etapa 7 — A janela (agora sim)
`dotnet new wpf -n Klipfy`. Vá em passos pequenos:
1. Janela com **um** `TextBox` e **um** `Button` ("Iniciar").
2. Ao clicar, montar o `RunRequest` e chamar o motor (copie `Core.cs` para o projeto).
3. Um `RichTextBox` para o log e o **`Dispatcher.InvokeAsync`** (aprenda *por que* só a thread da interface pode mexer nos controles).
4. Barra de progresso + regex do `%`.
5. Botão Cancelar (`CancellationTokenSource`).
6. `RadioButton`s de formato e destino.
7. Abas (`RadioButton` + dicionário `Tabs`).
8. Estilos no `App.xaml` (só depois que tudo funciona, para o visual).

- Estude: `Grid` (linhas/colunas), `StackPanel`, `x:Name`, eventos (`Click="..."`), `ControlTemplate`, `Trigger`, `StaticResource`.

### Etapa 8 — Acabamento
Modo Vex em `OnStartup`, captura global de erros + `crash.log`, F11, `OpenFileDialog`, "Abrir pasta".

### Etapa 9 — Publicar
`dotnet publish` (seção 7).

### Conceitos de C# que você vai dominar no caminho

| Conceito | Onde aparece | Pesquise por |
|---|---|---|
| `async` / `await` / `Task` | quase tudo | "C# async await tutorial" |
| `CancellationToken` | `RunProcess`, `RunAsync` | "C# cancellation token" |
| `record` | `RunRequest`, `Fmt`, `TabCfg` | "C# records" |
| Delegates / lambdas (`Func<>`) | `Emitter`, eventos | "C# Func delegate lambda" |
| `yield return` | `Tools.SearchDirs` | "C# yield return iterator" |
| LINQ (`Where`, `Select`, `OfType`...) | vários | "C# LINQ basics" |
| Nullable (`?`, `!`, `??`, `?.`) | todo o código | "C# nullable reference types" |
| Regex | progresso | "C# Regex tutorial" |
| `partial class` | janela e App | "C# partial class WPF" |
| Eventos e handlers | cliques | "WPF events" |
| `Dispatcher` / threads de UI | `RunAsync` | "WPF Dispatcher.InvokeAsync" |
| Tratamento de exceções | todo | "C# try catch finally" |

---

## 9. Pontos de melhoria (ótimos exercícios de refatoração)

**Segurança**
1. **Injeção de opção no yt-dlp.** O código usa `ArgumentList` (bom: evita injeção de *shell*), mas se o link começar com `-` o yt-dlp o interpreta como **opção** (o yt-dlp tem opções como `--exec` que executam comandos). Na janela, quem digita é você; no **modo Vex**, o texto pode vir de uma IA ou de voz, então vale proteger. Correção simples: validar que o input é uma URL `http(s)://` e/ou colocar `"--"` antes do link nos argumentos (tudo depois de `--` é tratado como argumento posicional).

**Bugs / comportamentos a corrigir**
2. **`Uninstall` sempre devolve `true`**, mesmo se o winget falhar.
3. **M4A com `-c:a copy`** falha se o áudio original não for AAC (ex.: um MP3 ou FLAC). Alternativa: tentar `copy` e, se falhar, recodificar com `-c:a aac`.
4. **Barra de progresso do ffmpeg não anda**: as linhas dele (`frame=...`, `time=...`) não têm `%`. Para ter porcentagem real, descubra a duração com `ffprobe` e use `-progress pipe:1`.
5. **Sobra no código**: o comentário "ADICIONE este método auxiliar..." em `Core.cs` e um arquivo vazio `bin/Release/JobsLocal.cs`.
6. **Modo Vex não tem cancelamento** (o `CancellationTokenSource` nunca é acionado).

**Organização**
7. **Dividir `Core.cs`** em arquivos: `Tools.cs`, `ProcessRunner.cs`, `Jobs.Web.cs`, `Jobs.Local.cs`, `Destinations.cs`.
8. **Strings mágicas** (`"web"`, `"mp3"`, `"compact"`...): trocar por `enum` ou constantes. Hoje um erro de digitação só aparece em tempo de execução.
9. **Código repetido**: a conversão H.264 aparece em `Local` e em `TikTok`. Extraia um método `ConvertToH264(...)`.
10. **`FindTabs`** percorre a árvore visual inteira; dar `x:Name` às abas resolve em uma linha.
11. **`SetBusy`** depende da estrutura exata do XAML (`Border > StackPanel > Button`). Dê `x:Name` aos três botões.
12. **Textos fixos em português** espalhados: mover para um arquivo de recursos (`.resx`) permite traduzir.
13. **MVVM**: a lógica da tela está toda no code-behind. Quando o projeto crescer, vale aprender o padrão MVVM (`INotifyPropertyChanged`, `ICommand`).

**Funcionalidades novas (ideias)**
- Colar o link da área de transferência automaticamente; arrastar-e-soltar arquivos.
- Fila de downloads; histórico.
- Escolher qualidade/legendas; baixar só um trecho.
- Configurações salvas (último destino, último formato) em JSON.

**Higiene do repositório**
- O zip tinha **145 MB**, quase tudo em `bin/` (runtime embutido) e `.vs/`. Crie um `.gitignore` com `bin/`, `obj/` e `.vs/`; esses arquivos se regeneram sozinhos.

---

## 10. Dicas para estudar este código

1. Abra `Core.cs` e leia **só os nomes dos métodos** primeiro. Depois `RunProcess`.
2. Rode no depurador (F9 para ponto de parada, F5 para rodar, F10 passo a passo) um download e veja `args` sendo montado em `Web`.
3. Quebre de propósito: mude o `crf` de 28 para 40 e comprima um vídeo; mude um `Fmt` Key e veja o formato cair no `default`.
4. Para cada coisa que você refizer, **escreva você mesmo sem copiar**. Quando travar, compare com a versão comentada.
