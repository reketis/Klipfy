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
//   Format      -> o formato escolhido: "best", "1080", "mp3", "m4a", "mp4", "compact"
//   Destination -> onde salvar: "downloads", "desktop", "app", "custom"
//   CustomPath  -> a pasta, quando Destination == "custom"
//
// Tanto a janela quanto o modo Vex montam um RunRequest e entregam para Jobs.Execute.
record RunRequest(string Operation, string? Input, string? Format, string? Destination, string? CustomPath);
