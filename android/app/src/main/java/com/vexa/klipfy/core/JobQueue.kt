package com.vexa.klipfy.core

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.OpenableColumns
import androidx.core.content.ContextCompat
import com.vexa.klipfy.service.QueueService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.io.File
import java.util.UUID

/**
 * A FILA do Klipfy (downloads e conversões), igual à do PC:
 *  - um item por vez, com pausas curtas entre eles
 *  - indisponível -> pula; bloqueio do YouTube -> pausa 5 min (20 min após 3 seguidos)
 *  - no fim, repescagem dos que falharam
 *  - o histórico evita baixar o mesmo vídeo duas vezes
 * Ela vive fora das telas (object): continua rodando se você trocar de aba ou minimizar o app
 * (o QueueService mantém o app vivo e mostra a notificação).
 */
object JobQueue {

    enum class Kind { Download, Convert }
    enum class Status { Waiting, Running, Done, Skipped, Unavailable, Blocked, Failed, Cancelled }

    data class Item(
        val id: String,
        val kind: Kind,
        val source: String,               // link (download) ou content:// (conversão)
        val platform: String,             // "YouTube", "TikTok"... ou "Arquivo"
        val title: String,
        val badge: String,                // "MP4", "MP3"...
        val saveTo: String,
        val options: DownloadOptions? = null,
        val convertTo: String? = null,    // "mp4", "compact", "mp3", "m4a"
        val isPlaylist: Boolean = false,
        val status: Status = Status.Waiting,
        val progress: Float = -1f,        // 0..100; -1 = ainda sem porcentagem
        val statusText: String = "Na fila…",
        val speed: String = "",
        val resultUri: String? = null,
        val mime: String? = null,
        val attempts: Int = 0
    ) {
        val isActive get() = status == Status.Waiting || status == Status.Running
        val isFinished get() = !isActive
    }

    data class State(
        val items: List<Item> = emptyList(),
        val running: Boolean = false,
        val pauseText: String? = null,
        val summary: String? = null
    ) {
        val activeCount get() = items.count { it.isActive }
    }

    private val _state = MutableStateFlow(State())
    val state: StateFlow<State> = _state

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var worker: Job? = null
    @Volatile private var cancelRequested = false
    @Volatile private var currentPid: String? = null
    @Volatile private var currentProcess: Process? = null

    private const val PAUSE_MIN = 5
    private const val LONG_PAUSE_MIN = 20
    private const val BLOCKS_FOR_LONG_PAUSE = 3

    // ==================================================================
    // Adicionar / controlar
    // ==================================================================

    fun addDownloads(context: Context, links: List<String>, options: DownloadOptions, saveTo: String) {
        val new = links.map { url ->
            val playlist = Links.looksLikePlaylist(url)
            Item(
                id = UUID.randomUUID().toString(), kind = Kind.Download, source = url,
                platform = Links.platform(url), title = Links.pretty(url), badge = options.badge,
                saveTo = saveTo, options = options, isPlaylist = playlist,
                statusText = if (playlist) "Playlist • vai ser aberta na fila" else "Na fila…"
            )
        }
        _state.update { it.copy(items = it.items + new, summary = null) }
        ensureWorker(context)
    }

    fun addConversions(context: Context, uris: List<Uri>, convertTo: String, saveTo: String) {
        val badge = when (convertTo) { "mp3" -> "MP3"; "m4a" -> "M4A"; else -> "MP4" }
        val new = uris.map { uri ->
            Item(
                id = UUID.randomUUID().toString(), kind = Kind.Convert, source = uri.toString(),
                platform = "Arquivo", title = displayName(context, uri), badge = badge,
                saveTo = saveTo, convertTo = convertTo
            )
        }
        _state.update { it.copy(items = it.items + new, summary = null) }
        ensureWorker(context)
    }

    fun cancelAll() {
        cancelRequested = true
        currentPid?.let { Engine.cancel(it) }
        currentProcess?.destroy()
        _state.update { s ->
            s.copy(items = s.items.map { if (it.status == Status.Waiting) it.copy(status = Status.Cancelled, statusText = "Cancelado") else it })
        }
    }

    fun clearFinished() = _state.update { s -> s.copy(items = s.items.filter { it.isActive }, summary = null) }

    fun remove(id: String) = _state.update { s -> s.copy(items = s.items.filter { it.id != id || it.status == Status.Running }) }

    /** "Tentar de novo": volta os que falharam/bloquearam/cancelaram para a fila. */
    fun retryFailed(context: Context) {
        _state.update { s ->
            s.copy(items = s.items.map {
                if (it.status in listOf(Status.Failed, Status.Blocked, Status.Cancelled))
                    it.copy(status = Status.Waiting, statusText = "Na fila…", progress = -1f, attempts = 0)
                else it
            }, summary = null)
        }
        ensureWorker(context)
    }

    val failedCount get() = _state.value.items.count { it.status in listOf(Status.Failed, Status.Blocked, Status.Cancelled) }

    private fun ensureWorker(context: Context) {
        if (worker?.isActive == true) return
        cancelRequested = false
        val app = context.applicationContext
        // Mantém o app vivo com notificação enquanto a fila roda (pode minimizar).
        try { ContextCompat.startForegroundService(app, Intent(app, QueueService::class.java)) } catch (_: Throwable) { }
        worker = scope.launch { runQueue(app) }
    }

    // ==================================================================
    // O "motor" da fila
    // ==================================================================

    private fun update(id: String, f: (Item) -> Item) =
        _state.update { s -> s.copy(items = s.items.map { if (it.id == id) f(it) else it }) }

    private fun nextWaiting(): Item? = _state.value.items.firstOrNull { it.status == Status.Waiting }

    private suspend fun runQueue(context: Context) {
        _state.update { it.copy(running = true, pauseText = null) }
        try {
            if (!Engine.awaitReady()) {
                _state.update { s -> s.copy(items = s.items.map { if (it.isActive) it.copy(status = Status.Failed, statusText = "O motor não iniciou: ${Engine.errorMessage ?: "erro desconhecido"}") else it }) }
                return
            }
            var blocksInARow = 0
            // ---------- 1ª passada (e o que for chegando enquanto roda) ----------
            while (!cancelRequested) {
                val item = nextWaiting() ?: break
                val st = process(context, item)
                when (st) {
                    Status.Blocked -> {
                        blocksInARow++
                        if (nextWaiting() != null && !cancelRequested) {
                            val long = blocksInARow >= BLOCKS_FOR_LONG_PAUSE
                            cooldown(if (long) LONG_PAUSE_MIN else PAUSE_MIN)
                        }
                    }
                    Status.Done, Status.Skipped, Status.Unavailable -> blocksInARow = 0
                    else -> {}
                }
            }

            // ---------- Repescagem (uma vez) ----------
            val retry = _state.value.items.filter { it.kind == Kind.Download && it.attempts == 1 && (it.status == Status.Blocked || it.status == Status.Failed) }
            if (retry.isNotEmpty() && !cancelRequested) {
                if (retry.any { it.status == Status.Blocked }) cooldown(PAUSE_MIN)
                blocksInARow = 0
                for (r in retry) {
                    if (cancelRequested) break
                    update(r.id) { it.copy(status = Status.Waiting, statusText = "Repescagem…", progress = -1f) }
                    val st = process(context, _state.value.items.first { it.id == r.id })
                    if (st == Status.Blocked && ++blocksInARow >= BLOCKS_FOR_LONG_PAUSE) break
                }
            }
        } finally {
            _state.update { s -> s.copy(running = false, pauseText = null, summary = summary(s.items)) }
        }
    }

    private fun summary(items: List<Item>): String? {
        if (items.isEmpty()) return null
        val parts = mutableListOf<String>()
        items.count { it.status == Status.Done }.takeIf { it > 0 }?.let { parts += "✔ $it pronto(s)" }
        items.count { it.status == Status.Skipped }.takeIf { it > 0 }?.let { parts += "↷ $it já existia(m)" }
        items.count { it.status == Status.Unavailable }.takeIf { it > 0 }?.let { parts += "✖ $it indisponível(is)" }
        items.count { it.status in listOf(Status.Failed, Status.Blocked, Status.Cancelled) }.takeIf { it > 0 }?.let { parts += "⏸ $it não terminado(s)" }
        return parts.joinToString("   ").ifEmpty { null }
    }

    private suspend fun cooldown(minutes: Int) {
        val end = System.currentTimeMillis() + minutes * 60_000L
        while (!cancelRequested) {
            val left = end - System.currentTimeMillis()
            if (left <= 0) break
            val s = left / 1000
            _state.update { it.copy(pauseText = "Pausa anti-bloqueio: %02d:%02d • o YouTube pediu calma".format(s / 60, s % 60)) }
            delay(1000)
        }
        _state.update { it.copy(pauseText = null) }
    }

    private fun process(context: Context, item: Item): Status =
        if (item.kind == Kind.Convert) convert(context, item) else download(context, item)

    // ==================================================================
    // Download
    // ==================================================================

    private val speedRx = Regex(""" at\s+(\S+)""")
    private val etaRx = Regex("""ETA\s+(\S+)""")
    private val destRx = Regex("""^\[(?:download|Merger|ExtractAudio)\] (?:Destination: |Merging formats into ")(.+?)"?$""")

    private fun download(context: Context, item: Item): Status {
        val opts = item.options ?: DownloadOptions("video")

        // Playlist: vira vários itens no mesmo lugar da fila.
        if (item.isPlaylist) {
            update(item.id) { it.copy(status = Status.Running, statusText = "Lendo a playlist…") }
            val urls = Engine.expandPlaylist(item.source)
            if (urls.isEmpty()) {
                update(item.id) { it.copy(isPlaylist = false, status = Status.Waiting, statusText = "Na fila…") }
                return Status.Waiting
            }
            _state.update { s ->
                val idx = s.items.indexOfFirst { it.id == item.id }
                val expanded = urls.map { u ->
                    Item(UUID.randomUUID().toString(), Kind.Download, u, Links.platform(u), Links.pretty(u), item.badge, item.saveTo, opts)
                }
                val list = s.items.toMutableList().apply { removeAt(idx); addAll(idx, expanded) }
                s.copy(items = list)
            }
            return Status.Waiting
        }

        update(item.id) { it.copy(status = Status.Running, statusText = "Conectando…", progress = -1f, attempts = it.attempts + 1) }
        val dir = File(context.cacheDir, "dl/${item.id}").apply { deleteRecursively(); mkdirs() }

        val args = mutableListOf<Pair<String, String?>>(
            "--newline" to null, "--no-playlist" to null, "--no-mtime" to null,
            "--sleep-requests" to "1", "--sleep-interval" to "3", "--max-sleep-interval" to "8",
            "--retries" to "10", "--fragment-retries" to "10", "--retry-sleep" to "exp=1:30", "--extractor-retries" to "3",
            "--download-archive" to Engine.archiveFile.absolutePath,
            "--embed-metadata" to null,
            "-o" to File(dir, "%(title).150B [%(id)s].%(ext)s").absolutePath
        )
        args += opts.ytdlpArgs(item.platform)

        var lastUi = 0L
        currentPid = item.id
        val r = Engine.run(item.source, args, item.id) { p, _, line ->
            val now = System.currentTimeMillis()
            destRx.find(line)?.let { m ->
                val name = File(m.groupValues[1]).nameWithoutExtension.replace(Regex("""\s*\[[A-Za-z0-9_-]+]$"""), "").replace(Regex("""\.f\d+$"""), "")
                update(item.id) { it.copy(title = name) }
            }
            val text = when {
                line.startsWith("[Merger]") -> "Juntando áudio e vídeo…"
                line.startsWith("[ExtractAudio]") -> "Convertendo o áudio…"
                line.contains("Sleeping") -> "Pausa curta anti-bloqueio…"
                line.startsWith("[download]") && p > 0 -> "Baixando…"
                else -> null
            }
            if (text != null && (now - lastUi > 250 || p >= 100f)) {
                lastUi = now
                val parts = mutableListOf<String>()
                speedRx.find(line)?.groupValues?.get(1)?.takeIf { !it.startsWith("Unknown") }?.let { parts += it.replace("iB", "B") }
                etaRx.find(line)?.groupValues?.get(1)?.takeIf { !it.startsWith("Unknown") }?.let { parts += "falta $it" }
                update(item.id) {
                    it.copy(statusText = text, progress = if (p > 0) p else it.progress, speed = if (parts.isNotEmpty()) parts.joinToString(" • ") else it.speed)
                }
            }
        }
        currentPid = null

        val status: Status
        if (r.cancelled) {
            status = Status.Cancelled
            update(item.id) { it.copy(status = status, statusText = "Cancelado", speed = "") }
        } else if (r.ok) {
            if (r.out.contains("already been recorded in the archive")) {
                status = Status.Skipped
                update(item.id) { it.copy(status = status, statusText = "Já tinha baixado", progress = 100f, speed = "") }
            } else {
                val file = dir.listFiles()
                    ?.filter { it.isFile && it.extension.lowercase() !in listOf("part", "ytdl", "temp", "tmp", "json") }
                    ?.maxByOrNull { it.length() }
                if (file == null) {
                    status = Status.Failed
                    update(item.id) { it.copy(status = status, statusText = "O arquivo não apareceu. Tente de novo.", speed = "") }
                } else {
                    update(item.id) { it.copy(statusText = "Salvando…", progress = 100f) }
                    val uri = kotlinx.coroutines.runBlocking { Publisher.publish(context, file, item.platform, item.saveTo) }
                    status = if (uri != null) Status.Done else Status.Failed
                    val where = if (item.saveTo == "gallery") (if (opts.isAudio) "Música" else "Galeria") else "Download"
                    update(item.id) {
                        it.copy(
                            status = status, progress = 100f, speed = "",
                            statusText = if (uri != null) "Salvo em $where/Klipfy/${item.platform}" else "Não consegui salvar o arquivo",
                            resultUri = uri?.toString(), mime = Publisher.mimeOf(file),
                            title = file.nameWithoutExtension.replace(Regex("""\s*\[[A-Za-z0-9_-]+]$"""), "")
                        )
                    }
                }
            }
        } else {
            status = classify(r.err)
            val text = when (status) {
                Status.Unavailable -> "Indisponível (removido, privado ou bloqueado)"
                Status.Blocked -> "Bloqueado pelo site • vai tentar de novo"
                else -> "Falhou • vai tentar de novo"
            }
            update(item.id) { it.copy(status = status, statusText = text, speed = "") }
        }
        dir.deleteRecursively()
        return status
    }

    /** Mesma classificação do PC: culpa do IP (espera resolve) x culpa do vídeo (esperar não resolve). */
    private fun classify(err: String): Status {
        val e = err.lowercase()
        if (listOf("not a bot", "sign in to confirm", "http error 429", "too many requests", "rate-limit").any { e.contains(it) }) return Status.Blocked
        if (listOf("video unavailable", "this video is unavailable", "private video", "has been removed", "been terminated",
                "not available in your country", "members-only", "unsupported url").any { e.contains(it) }) return Status.Unavailable
        return Status.Failed
    }

    // ==================================================================
    // Conversão (FFmpeg direto)
    // ==================================================================

    private val durRx = Regex("""Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)""")
    private val timeRx = Regex("""time=\s*(\d+):(\d+):(\d+(?:\.\d+)?)""")
    private fun secs(m: MatchResult) = m.groupValues[1].toInt() * 3600 + m.groupValues[2].toInt() * 60 + m.groupValues[3].toDouble()

    private fun convert(context: Context, item: Item): Status {
        update(item.id) { it.copy(status = Status.Running, statusText = "Preparando o arquivo…", progress = -1f, attempts = it.attempts + 1) }
        if (!Engine.ffmpegBinary.exists()) {
            update(item.id) { it.copy(status = Status.Failed, statusText = "FFmpeg não encontrado neste aparelho") }
            return Status.Failed
        }
        val dir = File(context.cacheDir, "conv/${item.id}").apply { deleteRecursively(); mkdirs() }
        val name = item.title.ifBlank { "arquivo" }
        val base = name.substringBeforeLast('.')
        val inExt = name.substringAfterLast('.', "mp4").lowercase()
        val input = File(dir, "entrada.$inExt")
        try {
            context.contentResolver.openInputStream(Uri.parse(item.source))?.use { inp -> input.outputStream().use { inp.copyTo(it) } }
        } catch (e: Throwable) {
            update(item.id) { it.copy(status = Status.Failed, statusText = "Não consegui ler o arquivo") }
            dir.deleteRecursively(); return Status.Failed
        }

        val (outName, args) = when (item.convertTo) {
            "mp3" -> "$base.mp3" to listOf("-vn", "-b:a", "320k")
            "m4a" -> "$base.m4a" to listOf("-vn", "-c:a", "aac", "-b:a", "192k")
            "compact" -> "$base (comprimido).mp4" to listOf(
                "-vf", "scale=w='min(1920,iw)':h='min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "28", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart")
            else -> (if (inExt == "mp4") "$base (convertido).mp4" else "$base.mp4") to listOf(
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "160k", "-movflags", "+faststart")
        }
        val output = File(dir, outName)
        val cmd = listOf(Engine.ffmpegBinary.absolutePath, "-hide_banner", "-y", "-i", input.absolutePath) + args + output.absolutePath

        update(item.id) { it.copy(statusText = "Convertendo…") }
        var code = -1
        try {
            val pb = ProcessBuilder(cmd).redirectErrorStream(true)
            pb.environment().putAll(Engine.ffmpegEnv())
            val proc = pb.start()
            currentProcess = proc
            var duration = 0.0
            var lastUi = 0L
            val sb = StringBuilder()
            proc.inputStream.bufferedReader().use { reader ->
                var c = reader.read()
                while (c != -1) {
                    val ch = c.toChar()
                    if (ch == '\r' || ch == '\n') {
                        val line = sb.toString(); sb.clear()
                        if (duration == 0.0) durRx.find(line)?.let { duration = secs(it) }
                        timeRx.find(line)?.let { m ->
                            val now = System.currentTimeMillis()
                            if (duration > 0 && now - lastUi > 300) {
                                lastUi = now
                                val p = (secs(m) / duration * 100).coerceIn(0.0, 99.0).toFloat()
                                val sp = Regex("""speed=\s*(\S+)""").find(line)?.groupValues?.get(1) ?: ""
                                update(item.id) { it.copy(progress = p, speed = sp) }
                            }
                        }
                    } else sb.append(ch)
                    c = reader.read()
                }
            }
            code = proc.waitFor()
        } catch (_: Throwable) {
        } finally {
            currentProcess = null
        }

        val status: Status
        if (cancelRequested) {
            status = Status.Cancelled
            update(item.id) { it.copy(status = status, statusText = "Cancelado", speed = "") }
        } else if (code == 0 && output.exists() && output.length() > 0) {
            update(item.id) { it.copy(statusText = "Salvando…", progress = 100f) }
            val uri = kotlinx.coroutines.runBlocking { Publisher.publish(context, output, "Convertidos", item.saveTo) }
            status = if (uri != null) Status.Done else Status.Failed
            update(item.id) {
                it.copy(status = status, progress = 100f, speed = "", title = outName,
                    statusText = if (uri != null) "Convertido ✓" else "Não consegui salvar o arquivo",
                    resultUri = uri?.toString(), mime = Publisher.mimeOf(output))
            }
        } else {
            status = Status.Failed
            update(item.id) { it.copy(status = status, statusText = if (item.convertTo == "m4a") "Falhou: o áudio desse arquivo não é AAC (use MP3)" else "A conversão falhou", speed = "") }
        }
        dir.deleteRecursively()
        return status
    }

    private fun displayName(context: Context, uri: Uri): String {
        try {
            context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) return c.getString(0) ?: "arquivo"
            }
        } catch (_: Throwable) { }
        return uri.lastPathSegment ?: "arquivo"
    }
}
