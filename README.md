# Klipfy

**Baixe e converta vídeos e áudios no Windows e no Android, sem complicação.**

Cole o link, escolha vídeo ou só o áudio, e pronto. O Klipfy funciona com YouTube, TikTok, Instagram, X (Twitter), Facebook, playlists e muitos outros sites.

## ⬇ Baixar

Vá em **[Releases](../../releases/latest)** e baixe o arquivo `Klipfy-1.0.0-win-x64.exe`.
Não precisa instalar: é só abrir.

> **"O Windows protegeu o computador"?** Isso aparece porque o Klipfy é um programa novo e ainda não tem assinatura digital paga.
> Clique em **Mais informações** → **Executar assim mesmo**.

### 📱 Android

Também em **[Releases](../../releases/latest)**: baixe o `Klipfy-1.0.0-android.apk` no celular e abra.
O Android vai pedir para **permitir instalar apps desta fonte**: permita e volte.
Se o Play Protect avisar, toque em **Mais detalhes** → **Instalar assim mesmo**.
Dica: no YouTube ou TikTok, toque em **Compartilhar → Klipfy** para mandar o link direto.

**Requisitos:** Android 8 ou mais novo.

## O que ele faz

- **Vários links de uma vez**: cole um por linha. Playlists viram uma fila.
- **Escolha a qualidade de verdade**: com um link, o Klipfy lê o vídeo e mostra só as qualidades que existem (4K, 1080p 60fps…) com o tamanho aproximado.
- **Só o áudio**: MP3, M4A, OPUS, WAV ou FLAC, na qualidade que você quiser.
- **Organizado**: cada plataforma ganha a sua pasta (`YouTube`, `TikTok`, `Instagram`…).
- **Vídeos do TikTok que abrem em qualquer lugar**: convertidos para H.264 automaticamente.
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

- **Windows**: C# (.NET 8, WPF), na raiz deste repositório. A estrutura está explicada em [ARQUITETURA.md](ARQUITETURA.md).
- **Android**: Kotlin + Jetpack Compose, na pasta [`android/`](android). Abra essa pasta no Android Studio.

```powershell
# Sua versão (com modo dev, Ctrl+D)
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish

# Versão pública (só modo usuário) - a que vai para o Releases
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:PublicBuild=true -o publish-public
```
