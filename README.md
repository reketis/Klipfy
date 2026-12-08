# Klipfy 2.0 (aplicativo nativo para Windows, C# / WPF)

## Rodar em modo de teste
1. Instale o .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0
2. Na pasta do projeto: `dotnet run`

## Gerar o .exe (arquivo único, sem precisar instalar o .NET)
```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
Resultado: `publish\Klipfy.exe`

## yt-dlp e FFmpeg
O programa procura na pasta `tools` ao lado do .exe, depois no PATH e no winget.
Se não achar, instala via winget. Modo portátil: coloque `yt-dlp.exe` e `ffmpeg.exe` em `tools\`.
