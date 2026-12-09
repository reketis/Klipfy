package com.vexa.klipfy.core

/**
 * O que o usuário escolheu na tela Baixar.
 *   kind = "video" ou "audio"
 *   Vídeo: height/fps = limite (0 = sem limite), container = "mp4" ou "mkv"
 *   Áudio: audioFormat = mp3/m4a/opus/wav/flac, kbps (0 = melhor/original)
 */
data class DownloadOptions(
    val kind: String,
    val height: Int = 0,
    val fps: Int = 0,
    val container: String = "mp4",
    val audioFormat: String = "mp3",
    val kbps: Int = 0
) {
    val isAudio get() = kind == "audio"

    /** Selo curto do card da fila ("MP4", "MP3"...). */
    val badge get() = if (isAudio) audioFormat.uppercase() else container.uppercase()

    /** Descrição para o botão e a fila: "1080p • 60fps • MP4", "MP3 • 320 kbps"... */
    fun describe(exact: Boolean): String {
        if (isAudio) {
            val f = audioFormat.uppercase()
            return when {
                audioFormat == "wav" || audioFormat == "flac" -> "$f • sem perdas"
                kbps == 0 -> f + if (audioFormat == "m4a" || audioFormat == "opus") " • original" else " • melhor qualidade"
                else -> "$f • $kbps kbps"
            }
        }
        val q = if (height == 0) "Melhor qualidade"
        else (if (exact) "" else "até ") + (if (height >= 2160) "4K" else if (height >= 1440) "1440p" else "${height}p") + (if (fps == 60) " • 60fps" else "")
        return "$q • ${container.uppercase()}"
    }

    /** Argumentos do yt-dlp para este formato (mesma lógica do FormatArgs do PC). */
    fun ytdlpArgs(platform: String): List<Pair<String, String?>> {
        if (isAudio) {
            val sel = when (audioFormat) { "m4a" -> "ba[ext=m4a]/ba/b"; "opus" -> "ba[acodec=opus]/ba/b"; else -> "ba/b" }
            val q = if (kbps > 0 && audioFormat in listOf("mp3", "m4a", "opus")) "${kbps}K" else "0"
            return listOf("-f" to sel, "-x" to null, "--audio-format" to audioFormat, "--audio-quality" to q)
        }
        val filt = (if (height > 0) "[height<=$height]" else "") + (if (fps > 0) "[fps<=$fps]" else "")
        val hOnly = if (height > 0) "[height<=$height]" else ""
        val args = mutableListOf<Pair<String, String?>>(
            "-f" to "bv*$filt+ba[ext=m4a]/bv*$filt+ba/b$hOnly/bv*+ba/b",
            "--merge-output-format" to container
        )
        // TikTok: prefere a versão H.264 (abre em qualquer aparelho e editor), quando existir.
        if (platform == "TikTok") args += "-S" to "vcodec:h264"
        return args
    }
}
