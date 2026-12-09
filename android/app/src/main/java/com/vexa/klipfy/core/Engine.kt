package com.vexa.klipfy.core

import android.content.Context
import com.yausername.ffmpeg.FFmpeg
import com.yausername.youtubedl_android.YoutubeDL
import com.yausername.youtubedl_android.YoutubeDLRequest
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.File

/**
 * O MOTOR do Klipfy no celular.
 *
 * No PC o Klipfy chama o yt-dlp.exe. No Android não existe .exe: a biblioteca youtubedl-android
 * traz um Python + yt-dlp + FFmpeg compilados para celular, e nós falamos com ela por aqui.
 * Ela também já liga o QuickJS (o "Deno" do celular), que o YouTube exige hoje.
 */
object Engine {

    enum class State { Starting, Ready, Updating, Failed }

    private val _state = MutableStateFlow(State.Starting)
    val state: StateFlow<State> = _state

    var errorMessage: String? = null
        private set
    var version: String? = null
        private set

    lateinit var app: Context
        private set

    /** Prepara o motor (descompacta o Python/FFmpeg na primeira vez: pode levar alguns segundos). */
    suspend fun start(context: Context) = withContext(Dispatchers.IO) {
        app = context.applicationContext
        try {
            YoutubeDL.getInstance().init(app)
            FFmpeg.getInstance().init(app)
            version = YoutubeDL.getInstance().version(app)
            _state.value = State.Ready
            updateIfNeeded()
        } catch (e: Throwable) {
            errorMessage = e.message
            _state.value = State.Failed
        }
    }

    /** Atualiza o yt-dlp uma vez por dia (os sites mudam o tempo todo). */
    suspend fun updateIfNeeded(force: Boolean = false): Boolean = withContext(Dispatchers.IO) {
        if (_state.value == State.Failed) return@withContext false
        if (!force && Prefs.updatedToday) return@withContext true
        _state.value = State.Updating
        val ok = try {
            YoutubeDL.getInstance().updateYoutubeDL(app, YoutubeDL.UpdateChannel.STABLE)
            version = YoutubeDL.getInstance().version(app)
            Prefs.markUpdatedToday()
            true
        } catch (_: Throwable) {
            false
        }
        _state.value = State.Ready
        ok
    }

    /** Espera o motor ficar pronto. Devolve false se ele não conseguiu iniciar. */
    suspend fun awaitReady(): Boolean {
        val s = state.first { it == State.Ready || it == State.Failed }
        return s == State.Ready
    }

    /** Histórico de baixados (o mesmo --download-archive do PC). */
    val archiveFile: File get() = File(app.filesDir, "historico-downloads.txt")

    // ==================================================================
    // Execução
    // ==================================================================

    /** Resultado de uma execução do yt-dlp. */
    class Result(val ok: Boolean, val out: String, val err: String, val cancelled: Boolean)

    /**
     * Roda o yt-dlp. options = pares (opção, valor ou null).
     * onProgress(porcentagem 0..100, segundos restantes, linha) é chamado a cada linha de saída.
     */
    fun run(
        url: String,
        options: List<Pair<String, String?>>,
        processId: String? = null,
        onProgress: ((Float, Long, String) -> Unit)? = null
    ): Result {
        val req = YoutubeDLRequest(url)
        for ((k, v) in options) if (v == null) req.addOption(k) else req.addOption(k, v)
        return try {
            val r = YoutubeDL.getInstance().execute(req, processId, onProgress)
            Result(true, r.out ?: "", r.err ?: "", false)
        } catch (e: YoutubeDL.CanceledException) {
            Result(false, "", "", true)
        } catch (e: Throwable) {
            Result(false, "", e.message ?: e.toString(), false)
        }
    }

    fun cancel(processId: String) {
        try { YoutubeDL.getInstance().destroyProcessById(processId) } catch (_: Throwable) { }
    }

    // ==================================================================
    // Leitura do vídeo (probe): título, miniatura e as qualidades que existem
    // ==================================================================

    data class VideoQuality(val height: Int, val fps: Int, val label: String, val approxBytes: Long?)
    data class Probe(
        val title: String, val uploader: String?, val duration: Double?, val thumbnail: String?,
        val video: List<VideoQuality>, val audioDesc: String?
    )

    fun probe(url: String): Probe? {
        val r = run(url, listOf("-J" to null, "--no-playlist" to null, "--skip-download" to null, "--no-warnings" to null))
        if (!r.ok || r.out.isBlank()) return null
        return try {
            val root = JSONObject(r.out.substring(r.out.indexOf('{')))
            var bestAbr = 0.0
            var audioBytes: Long? = null
            var audioDesc: String? = null
            val groups = HashMap<Pair<Int, Int>, Long?>()

            fun JSONObject.num(k: String): Double? = if (has(k) && !isNull(k)) optDouble(k).takeIf { !it.isNaN() } else null
            fun JSONObject.str(k: String): String = if (has(k) && !isNull(k)) optString(k, "") else ""
            fun JSONObject.size(): Long? = (num("filesize") ?: num("filesize_approx"))?.toLong()

            val formats = root.optJSONArray("formats")
            if (formats != null) for (i in 0 until formats.length()) {
                val f = formats.optJSONObject(i) ?: continue
                val v = f.str("vcodec"); val a = f.str("acodec")
                if (f.str("ext") == "mhtml") continue
                if ((v == "none" || v.isEmpty()) && a != "none" && a.isNotEmpty()) {
                    val abr = f.num("abr") ?: f.num("tbr") ?: 0.0
                    if (abr >= bestAbr) {
                        bestAbr = abr
                        audioBytes = f.size()
                        val codec = a.substringBefore('.').replace("mp4a", "AAC").replace("opus", "Opus")
                        val asr = f.num("asr")
                        audioDesc = "$codec • ${abr.toInt()} kbps" + (if (asr != null && asr > 0) " • ${"%.1f".format(asr / 1000).removeSuffix(".0")} kHz" else "")
                    }
                    continue
                }
                val h = (f.num("height") ?: 0.0).toInt()
                if (h < 144 || v == "none") continue
                val fps = if ((f.num("fps") ?: 30.0) >= 48) 60 else 30
                val key = h to fps
                val sz = f.size()
                if (!groups.containsKey(key) || (sz ?: 0) > (groups[key] ?: 0)) groups[key] = sz
            }

            fun label(h: Int) = when {
                h >= 4320 -> "8K"; h >= 2160 -> "4K"; h >= 1440 -> "2K • 1440p"; else -> "${h}p"
            }
            val video = groups.entries
                .sortedWith(compareByDescending<Map.Entry<Pair<Int, Int>, Long?>> { it.key.first }.thenByDescending { it.key.second })
                .map { (k, sz) ->
                    VideoQuality(k.first, k.second, label(k.first) + if (k.second == 60) " • 60fps" else "",
                        sz?.let { it + (audioBytes ?: 0) })
                }

            // Miniatura: prefere uma .jpg (algumas .webp não abrem em todo celular antigo).
            var thumb = root.str("thumbnail")
            root.optJSONArray("thumbnails")?.let { arr ->
                for (i in 0 until arr.length()) {
                    val u = arr.optJSONObject(i)?.str("url") ?: ""
                    if (u.contains(".jpg", ignoreCase = true)) thumb = u
                }
            }
            Probe(
                title = root.str("title").ifEmpty { url },
                uploader = root.str("uploader").ifEmpty { null },
                duration = root.num("duration"),
                thumbnail = thumb.ifEmpty { null },
                video = video,
                audioDesc = audioDesc
            )
        } catch (_: Throwable) {
            null
        }
    }

    /** Abre uma playlist em links de vídeos (--flat-playlist). */
    fun expandPlaylist(url: String): List<String> {
        val r = run(url, listOf("--flat-playlist" to null, "--print" to "url", "--sleep-requests" to "1"))
        if (!r.ok) return emptyList()
        return r.out.lines().map { it.trim() }.filter { it.startsWith("http") }
    }

    // ==================================================================
    // FFmpeg direto (para a aba Converter)
    // ==================================================================
    // A biblioteca descompacta o FFmpeg em <noBackupFiles>/youtubedl-android/packages/ffmpeg e o
    // executável fica na pasta de bibliotecas nativas como "libffmpeg.so". Aqui rodamos ele direto,
    // com as mesmas variáveis de ambiente que a biblioteca usa.
    val ffmpegBinary: File get() = File(app.applicationInfo.nativeLibraryDir, "libffmpeg.so")

    fun ffmpegEnv(): Map<String, String> {
        val pkgs = File(app.noBackupFilesDir, "youtubedl-android/packages")
        return mapOf(
            "LD_LIBRARY_PATH" to listOf("python", "ffmpeg", "aria2c").joinToString(":") { File(pkgs, "$it/usr/lib").absolutePath },
            "TMPDIR" to app.cacheDir.absolutePath
        )
    }
}
