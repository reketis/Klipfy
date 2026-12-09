# Klipfy

**Baixe e converta vídeos e áudios no Windows, sem complicação.**

Cole o link, escolha vídeo ou só o áudio, e pronto. O Klipfy funciona com YouTube, TikTok, Instagram, X (Twitter), Facebook, playlists e muitos outros sites.

## ⬇ Baixar

Vá em **[Releases](../../releases/latest)** e baixe o arquivo `Klipfy-1.0.0-win-x64.exe`.
Não precisa instalar: é só abrir.

> **"O Windows protegeu o computador"?** Isso aparece porque o Klipfy é um programa novo e ainda não tem assinatura digital paga.
> Clique em **Mais informações** → **Executar assim mesmo**.

## O que ele faz

- **Vários links de uma vez**: cole um por linha. Playlists viram uma fila.
- **Escolha a qualidade de verdade**: com um link, o Klipfy lê o vídeo e mostra só as qualidades que existem (4K, 1080p 60fps…) com o tamanho aproximado.
- **Só o áudio**: MP3, M4A, OPUS, WAV ou FLAC, na qualidade que você quiser.
- **Organizado**: cada plataforma ganha a sua pasta (`YouTube`, `TikTok`, `Instagram`…).
- **Vídeos do TikTok que abrem em qualquer lugar**: convertidos para H.264 automaticamente.
- **Biblioteca com player**: tudo o que você baixou + os vídeos e músicas das suas pastas, com miniaturas, busca e "continuar assistindo". Lembra de HD externo desconectado.
- **Hub**: assista à sua Biblioteca na TV e no celular, pela rede de casa (é só abrir o endereço no navegador). Organizado como a Netflix, com "continuar assistindo" e próximo episódio.
- **Converter arquivos do PC**: MP4 universal, comprimir vídeo, extrair MP3/M4A. É só arrastar.
- **Não baixa duas vezes**: o Klipfy lembra o que já baixou.
- **Anti-bloqueio**: pausas automáticas e nova tentativa sozinha se o YouTube bloquear.

## Primeira vez

Na primeira vez o Klipfy instala sozinho os programas que ele usa por trás
([yt-dlp](https://github.com/yt-dlp/yt-dlp), [FFmpeg](https://ffmpeg.org) e [Deno](https://deno.com)) usando o **winget**, que já vem no Windows 10/11.
Se o Windows perguntar, aceite.

**Requisitos:** Windows 10 ou 11, 64 bits.

## Atalhos

| Tecla | O que faz |
|---|---|
| `Ctrl + Enter` | Baixar / Converter |
| `F11` | Tela cheia |

## Uso responsável

Baixe apenas conteúdo que você tem direito de usar (seus vídeos, conteúdo livre ou com permissão do autor).
Respeite os direitos autorais e os termos de uso de cada site.

---

## Para desenvolvedores

Projeto em C# (.NET 8, WPF). A estrutura está explicada em [ARQUITETURA.md](ARQUITETURA.md).

```powershell
# Sua versão (com modo dev, Ctrl+D)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish

# Versão pública (só modo usuário) - a que vai para o Releases
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublicBuild=true -o publish-public
```
