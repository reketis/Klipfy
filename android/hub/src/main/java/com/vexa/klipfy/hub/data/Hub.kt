package com.vexa.klipfy.hub.data

import android.content.Context
import android.content.SharedPreferences
import android.net.Uri
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

// =====================================================================================
// Hub.kt — a conversa com o Klipfy do PC (a mesma API que o Hub web usa).
// O PC é o servidor (http://IP:8090). Este app só pede a lista e toca os vídeos.
// =====================================================================================

/** Um vídeo ou música da Biblioteca do PC. */
data class Item(
    val id: String, val title: String, val kind: String, val platform: String, val ext: String,
    val duration: Double, val position: Double, val watched: Boolean, val online: Boolean,
    val size: Long, val height: Int, val thumb: Boolean, val folder: String, val direct: Boolean,
    val url: String?, val added: String, val played: String?
) {
    val isAudio get() = kind == "audio"
    val inProgress get() = !watched && position > 5 && duration > 0
    val progress get() = if (duration > 0) (position / duration).coerceIn(0.0, 1.0).toFloat() else 0f
    val platformLabel get() = if (platform == "Local") (if (isAudio) "Música" else "Vídeo") else platform
}

/** Uma pasta (coleção ou "temporada"). */
class Node(
    val key: String, val name: String, val offline: Boolean, val videos: Int, val audios: Int,
    val info: String, val cover: String?, val files: List<String>, val children: List<Node>, val parent: String?
) {
    val total get() = videos + audios
}

/** A biblioteca inteira, já com os índices prontos. */
class Library(val pc: String, val items: Map<String, Item>, val roots: List<Node>, val resume: List<String>, val recent: List<String>) {
    val nodes = HashMap<String, Node>()
    val owner = HashMap<String, String>()          // vídeo -> pasta onde ele está
    val order = ArrayList<String>()                // ordem de "maratona" (para o próximo episódio)
    private val orderIndex = HashMap<String, Int>()

    init {
        fun walk(n: Node) {
            nodes[n.key] = n
            n.files.forEach { owner[it] = n.key; orderIndex[it] = order.size; order += it }
            n.children.forEach(::walk)
        }
        roots.forEach(::walk)
    }

    /** Próximo vídeo depois deste, dentro da mesma coleção (passa de uma temporada para a outra). */
    fun next(id: String): Item? {
        val i = orderIndex[id] ?: return null
        val root = owner[id]?.substringBefore('/') ?: return null
        for (j in i + 1 until order.size) {
            val it = items[order[j]] ?: continue
            if (owner[it.id]?.substringBefore('/') == root && it.online) return it
        }
        return null
    }

    /** O que assistir numa pasta: o que parou no meio, senão o primeiro não assistido. */
    fun nextIn(n: Node): Item? {
        val ids = ArrayList<String>()
        fun walk(x: Node) { ids += x.files; x.children.forEach(::walk) }
        walk(n)
        val its = ids.mapNotNull { items[it] }.filter { it.online }
        return its.filter { it.inProgress }.maxByOrNull { it.played ?: "" } ?: its.firstOrNull { !it.watched } ?: its.firstOrNull()
    }
}

object Hub {
    private lateinit var sp: SharedPreferences

    /** Endereço do PC, ex.: http://192.168.0.10:8090 (null = ainda não conectou). */
    var base by mutableStateOf<String?>(null)
    var code by mutableStateOf("")
    var library by mutableStateOf<Library?>(null)
    var pcName by mutableStateOf("")
    var offline by mutableStateOf(false)

    fun init(context: Context) {
        sp = context.getSharedPreferences("hub", Context.MODE_PRIVATE)
        base = sp.getString("base", null)
        code = sp.getString("code", "") ?: ""
    }

    fun save() = sp.edit().putString("base", base).putString("code", code).apply()

    fun forget() {
        base = null; library = null; code = ""
        sp.edit().clear().apply()
    }

    /** Aceita "192.168.0.10", "192.168.0.10:8090" ou o link inteiro do QR Code. */
    fun normalize(input: String): String? {
        var s = input.trim().trimEnd('/')
        if (s.isEmpty()) return null
        if (!s.startsWith("http://") && !s.startsWith("https://")) s = "http://$s"
        val u = runCatching { Uri.parse(s) }.getOrNull() ?: return null
        val host = u.host ?: return null
        val port = if (u.port > 0) u.port else 8090
        return "${u.scheme}://$host:$port"
    }

    // ---------- endereços (o código vai junto no ?k=, assim imagens e vídeos também passam) ----------
    private fun withCode(path: String): String {
        val sep = if (path.contains('?')) "&" else "?"
        return base + path + (if (code.isNotEmpty()) "${sep}k=${Uri.encode(code)}" else "")
    }
    fun thumbUrl(id: String) = withCode("/api/thumb/${Uri.encode(id)}")
    fun streamUrl(id: String) = withCode("/api/stream/${Uri.encode(id)}")
    fun transcodeUrl(id: String, start: Double, enc: Int) =
        withCode("/api/transcode/${Uri.encode(id)}?start=${"%.3f".format(java.util.Locale.US, start)}" + if (enc == 1) "&enc=1" else "")

    // ---------- chamadas ----------
    class HttpResult(val code: Int, val body: String)

    private suspend fun http(path: String, method: String = "GET"): HttpResult {
        val url = withCode(path)
        return withContext(Dispatchers.IO) {
            val c = URL(url).openConnection() as HttpURLConnection
            try {
                c.requestMethod = method
                c.connectTimeout = 4000
                c.readTimeout = 15000
                if (method == "POST") { c.doOutput = true; c.outputStream.use { } }
                val code = c.responseCode
                val body = runCatching { (if (code < 400) c.inputStream else c.errorStream)?.bufferedReader()?.use { it.readText() } }.getOrNull() ?: ""
                HttpResult(code, body)
            } finally { c.disconnect() }
        }
    }

    class Hello(val name: String, val needsCode: Boolean, val authorized: Boolean)

    /** Testa um endereço. null = não achou o Klipfy ali. */
    suspend fun hello(baseUrl: String, tryCode: String = code): Hello? = runCatching {
        val r = withContext(Dispatchers.IO) {
            val u = baseUrl + "/api/hello" + (if (tryCode.isNotEmpty()) "?k=${Uri.encode(tryCode)}" else "")
            val c = URL(u).openConnection() as HttpURLConnection
            c.connectTimeout = 4000; c.readTimeout = 6000
            try { c.inputStream.bufferedReader().use { it.readText() } } finally { c.disconnect() }
        }
        val j = JSONObject(r)
        // O /api/hello não lê o ?k=; confirma o código pedindo a biblioteca.
        var authorized = j.optBoolean("authorized")
        if (j.optBoolean("needsCode") && tryCode.isNotEmpty()) {
            val saved = base; val savedCode = code
            base = baseUrl; code = tryCode
            authorized = runCatching { http("/api/library").code == 200 }.getOrDefault(false)
            base = saved; code = savedCode
        }
        Hello(j.optString("name"), j.optBoolean("needsCode"), authorized)
    }.getOrNull()

    /** Baixa a biblioteca do PC. Devolve false se o PC não respondeu. */
    suspend fun load(): Boolean {
        if (base == null) return false
        val r = runCatching { http("/api/library") }.getOrNull()
        if (r == null || r.code != 200) { offline = true; return false }
        library = withContext(Dispatchers.Default) { parse(r.body) }
        pcName = library?.pc ?: ""
        offline = false
        return true
    }

    suspend fun saveProgress(id: String, pos: Double, dur: Double) {
        runCatching { http("/api/progress/${Uri.encode(id)}?pos=${"%.1f".format(java.util.Locale.US, pos)}&dur=${"%.1f".format(java.util.Locale.US, dur)}", "POST") }
    }

    /** Onde o vídeo convertido vai começar de verdade (veja /api/seekpoint no PC). */
    suspend fun seekPoint(id: String, t: Double): Pair<Double, Int> {
        val r = runCatching { http("/api/seekpoint/${Uri.encode(id)}?t=${"%.2f".format(java.util.Locale.US, t)}") }.getOrNull()
        if (r == null || r.code != 200) return t to 0
        val j = JSONObject(r.body)
        return j.optDouble("t", t) to j.optInt("enc", 0)
    }

    // ---------- JSON -> objetos ----------
    private fun parse(body: String): Library {
        val j = JSONObject(body)
        val itemsJ = j.getJSONObject("items")
        val items = HashMap<String, Item>()
        for (k in itemsJ.keys()) {
            val o = itemsJ.getJSONObject(k)
            items[k] = Item(
                id = o.getString("id"), title = o.optString("title"), kind = o.optString("kind"), platform = o.optString("platform"),
                ext = o.optString("ext"), duration = o.optDouble("duration", 0.0), position = o.optDouble("position", 0.0),
                watched = o.optBoolean("watched"), online = o.optBoolean("online", true), size = o.optLong("size"),
                height = o.optInt("height"), thumb = o.optBoolean("thumb"), folder = o.optString("folder"),
                direct = o.optBoolean("direct"), url = o.optString("url").takeIf { it.isNotEmpty() && it != "null" },
                added = o.optString("added"), played = o.optString("played").takeIf { it.isNotEmpty() && it != "null" }
            )
        }
        fun node(o: JSONObject, parent: String?): Node {
            val key = o.getString("key")
            val files = o.getJSONArray("files").let { a -> List(a.length()) { a.getString(it) } }
            val ch = o.getJSONArray("children").let { a -> List(a.length()) { node(a.getJSONObject(it), key) } }
            return Node(key, o.optString("name"), o.optBoolean("offline"), o.optInt("videos"), o.optInt("audios"),
                o.optString("info"), o.optString("cover").takeIf { it.isNotEmpty() && it != "null" }, files, ch, parent)
        }
        val roots = j.getJSONArray("roots").let { a -> List(a.length()) { node(a.getJSONObject(it), null) } }
        fun ids(name: String) = j.getJSONArray(name).let { a -> List(a.length()) { a.getString(it) } }
        return Library(j.optString("pc"), items, roots, ids("resume"), ids("recent"))
    }
}
