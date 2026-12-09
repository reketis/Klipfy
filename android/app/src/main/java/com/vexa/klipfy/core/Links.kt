package com.vexa.klipfy.core

import java.net.URI

/**
 * Tudo sobre LINKS: separar o texto colado em links, validar e descobrir a plataforma.
 * (A mesma lógica do DownloadEngine do Klipfy do PC.)
 */
object Links {

    /** Separa por linha/espaço, completa o https:// e descarta o que não é link. Sem repetidos. */
    fun parse(text: String): List<String> =
        text.split('\n', '\r', ' ', '\t')
            .map { it.trim().trim('"') }
            .filter { it.isNotEmpty() }
            .mapNotNull { normalize(it) }
            .distinct()

    /**
     * Ao compartilhar do YouTube/TikTok, o Android manda um texto tipo
     * "Olha esse vídeo! https://youtu.be/abc". Aqui pegamos só os links do texto.
     */
    fun extractFromShared(text: String): List<String> =
        Regex("""https?://\S+""").findAll(text).map { it.value.trimEnd('.', ',', ')', '!') }.toList()

    fun normalize(raw: String): String? {
        var t = raw.trim()
        if (t.startsWith("-")) return null                 // parece opção do yt-dlp, não link
        if (!t.contains("://")) t = "https://$t"
        return try {
            val u = URI(t)
            if ((u.scheme == "http" || u.scheme == "https") && !u.host.isNullOrBlank() && u.host.contains('.')) t else null
        } catch (_: Exception) {
            null
        }
    }

    /** Plataforma pelo "host" do link. Vira o nome da subpasta. */
    fun platform(url: String): String {
        val host = try { URI(url).host?.lowercase() ?: "" } catch (_: Exception) { "" }
        fun isHost(vararg d: String) = d.any { host == it || host.endsWith(".$it") }
        return when {
            isHost("youtube.com", "youtu.be") -> "YouTube"
            isHost("tiktok.com") -> "TikTok"
            isHost("instagram.com") -> "Instagram"
            isHost("x.com", "twitter.com") -> "X"
            isHost("facebook.com", "fb.watch") -> "Facebook"
            isHost("twitch.tv") -> "Twitch"
            isHost("kwai.com") -> "Kwai"
            isHost("vimeo.com") -> "Vimeo"
            else -> "Outros"
        }
    }

    fun looksLikePlaylist(url: String): Boolean {
        val u = url.lowercase()
        return u.contains("list=") || u.contains("/playlist")
    }

    /** "youtube.com/watch?v=abc" (sem https:// e www.) para mostrar na tela. */
    fun pretty(url: String): String {
        val s = url.replace(Regex("^https?://(www\\.)?"), "")
        return if (s.length > 60) s.take(60) + "…" else s
    }
}
