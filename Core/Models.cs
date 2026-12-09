// =====================================================================================
// Models.cs  —  tipos de dados compartilhados por todos os módulos
// =====================================================================================
// =====================================================================================

namespace Klipfy;

// -------------------------------------------------------------------------------------
// RunRequest = "pedido de trabalho"
// -------------------------------------------------------------------------------------
// "record" é um tipo de dados imutável (depois de criado, não muda). Esta linha única já cria
// uma classe com 5 propriedades somente-leitura e um construtor.
// O "?" depois de string (string?) quer dizer "pode ser null" (o projeto usa <Nullable>enable).
//
//   Operation   -> o que fazer: "web" (fila de downloads; "tiktok" é sinônimo), "local", "update", "install", "uninstall"
//   Input       -> o link do vídeo OU o caminho do arquivo local
//   Format      -> o formato escolhido. Downloads:
//                    "v:ALTURA:FPS:CONTAINER"  ex.: "v:1080:60:mp4" (0 = sem limite), "v:0:0:mp4" = melhor
//                    "a:FORMATO:KBPS"          ex.: "a:mp3:320", "a:m4a:0" (0 = melhor/original)
//                    (os antigos "best", "1080", "mp3", "m4a" continuam valendo, o Vexa usa)
//                  Conversão: "mp4", "compact", "mp3", "m4a"
//   Destination -> onde salvar: "downloads", "desktop", "app", "custom"
//   CustomPath  -> a pasta, quando Destination == "custom"
//   Extra       -> (opcional, modo dev) flags extras do yt-dlp, ex.: "--embed-thumbnail --sub-langs pt"
//
// Tanto a janela quanto o modo Vex montam um RunRequest e entregam para Jobs.Execute.
record RunRequest(string Operation, string? Input, string? Format, string? Destination, string? CustomPath, string? Extra = null);
