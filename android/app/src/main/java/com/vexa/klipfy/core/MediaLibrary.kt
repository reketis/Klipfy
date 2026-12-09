package com.vexa.klipfy.core

import android.content.ContentUris
import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.File

// =====================================================================================
// MediaLibrary.kt — A BIBLIOTECA DO CELULAR
// =====================================================================================
// No PC a Biblioteca varre as pastas. No celular não precisa: o Android já mantém um
// "catálogo" de todos os vídeos e músicas (o MediaStore, o mesmo que a Galeria usa).
// A gente lê esse catálogo e guarda uma cópia num banco próprio (SQLite, biblioteca.db)
// com o que o Android não guarda: onde você parou, se já assistiu, e os vídeos do cartão
// de memória (microSD) quando ele é tirado: eles ficam na lista como "offline".
//
// A organização é a mesma do PC: pasta = coleção, subpastas = "temporadas".
// O que o Klipfy baixou fica em Filmes/Klipfy/<plataforma> e Música/Klipfy/<plataforma>,
// e os dois viram UMA coleção "Klipfy" (vídeo e áudio juntos, separados por plataforma).
// =====================================================================================

/** Um vídeo ou música do celular. */
data class LocalItem(
    val key: String,            // ex.: "v:external_primary:1234"
    val uri: Uri,
    val kind: String,           // "video" ou "audio"
    val title: String,
    val name: String,           // nome do arquivo
    val relPath: String,        // pasta, ex.: "Movies/Klipfy/YouTube/"
    val volume: String,         // "external_primary" (memória interna) ou o cartão (ex.: "1a2b-3c4d")
    val size: Long,
    val duration: Double,       // segundos
    val added: Long,            // quando entrou (segundos desde 1970)
    val height: Int,
    val platform: String,       // YouTube, TikTok... ou "" (vídeo do celular)
    val online: Boolean,        // false = está num cartão que foi tirado
    val position: Double,
    val watched: Boolean,
    val lastPlayed: Long
) {
    val isAudio get() = kind == "audio"
    val inProgress get() = !watched && position > 5 && duration > 0
    val progress get() = if (duration > 0) (position / duration).coerceIn(0.0, 1.0).toFloat() else 0f
    val fromKlipfy get() = platform.isNotEmpty()
}

/** Uma pasta (coleção ou subpasta). */
class LocalNode(val key: String, val name: String, val parent: LocalNode?) {
    val children = LinkedHashMap<String, LocalNode>()
    val files = ArrayList<LocalItem>()
    var videos = 0; var audios = 0

    fun all(): List<LocalItem> = files + children.values.flatMap { it.all() }
    val total get() = videos + audios
    val offline get() = all().isNotEmpty() && all().none { it.online }

    fun info(): String = listOfNotNull(
        if (videos > 0) (if (videos == 1) "1 vídeo" else "$videos vídeos") else null,
        if (audios > 0) (if (audios == 1) "1 música" else "$audios músicas") else null,
        if (children.isNotEmpty()) (if (children.size == 1) "1 pasta" else "${children.size} pastas") else null
    ).joinToString(" • ")
}

/** Ordena como uma pessoa: "Ep 2" antes de "Ep 10". */
object Natural : Comparator<String> {
    override fun compare(a: String, b: String): Int {
        var i = 0; var j = 0
        while (i < a.length && j < b.length) {
            if (a[i].isDigit() && b[j].isDigit()) {
                val si = i; val sj = j
                while (i < a.length && a[i].isDigit()) i++
                while (j < b.length && b[j].isDigit()) j++
                val na = a.substring(si, i).trimStart('0'); val nb = b.substring(sj, j).trimStart('0')
                if (na.length != nb.length) return na.length - nb.length
                val c = na.compareTo(nb); if (c != 0) return c
            } else {
                val c = a[i].lowercaseChar().compareTo(b[j].lowercaseChar()); if (c != 0) return c
                i++; j++
            }
        }
        return (a.length - i) - (b.length - j)
    }
}

object MediaLibrary {
    var items by mutableStateOf<List<LocalItem>>(emptyList())
        private set
    var roots by mutableStateOf<List<LocalNode>>(emptyList())
        private set
    var loading by mutableStateOf(false)
        private set
    /** Aumenta a cada atualização (a tela usa para saber que mudou). */
    var version by mutableIntStateOf(0)
        private set

    private lateinit var db: SQLiteDatabase
    private val mutex = Mutex()
    private val nodes = HashMap<String, LocalNode>()

    fun init(context: Context) {
        if (::db.isInitialized) return
        db = object : SQLiteOpenHelper(context.applicationContext, "biblioteca.db", null, 1) {
            override fun onCreate(d: SQLiteDatabase) {
                d.execSQL(
                    """CREATE TABLE media(
                        key TEXT PRIMARY KEY, uri TEXT NOT NULL, kind TEXT NOT NULL, title TEXT NOT NULL, name TEXT NOT NULL,
                        rel_path TEXT NOT NULL, volume TEXT NOT NULL, size INTEGER, duration REAL, added INTEGER, height INTEGER,
                        platform TEXT NOT NULL DEFAULT '', online INTEGER NOT NULL DEFAULT 1,
                        position REAL NOT NULL DEFAULT 0, watched INTEGER NOT NULL DEFAULT 0, last_played INTEGER NOT NULL DEFAULT 0)"""
                )
            }
            override fun onUpgrade(d: SQLiteDatabase, o: Int, n: Int) {}
        }.writableDatabase
        items = readAll()
        rebuild()
    }

    fun node(key: String?): LocalNode? = key?.let { nodes[it] }
    fun item(key: String): LocalItem? = items.firstOrNull { it.key == key }

    // ================================================================== ler o catálogo do Android
    private data class Found(val v: ContentValues, val key: String, val volume: String)

    /** Atualiza a biblioteca com o catálogo do Android. Rápido (não abre os arquivos). */
    suspend fun refresh(context: Context) = withContext(Dispatchers.IO) {
        mutex.withLock {
            loading = true
            try {
                val found = ArrayList<Found>()
                runCatching { query(context, true, found) }
                runCatching { query(context, false, found) }

                // Cartões de memória conectados agora (o que não está aqui fica "offline").
                val mounted: Set<String>? = if (Build.VERSION.SDK_INT >= 29)
                    runCatching { MediaStore.getExternalVolumeNames(context).map { it.lowercase() }.toSet() }.getOrNull() else null

                db.beginTransaction()
                try {
                    val seen = HashSet<String>()
                    for (f in found) {
                        seen += f.key
                        // Insere se for novo; se já existe, atualiza só os dados do arquivo (mantém onde você parou).
                        db.insertWithOnConflict("media", null, f.v, SQLiteDatabase.CONFLICT_IGNORE)
                        val upd = ContentValues(f.v).apply { remove("key") }
                        db.update("media", upd, "key=?", arrayOf(f.key))
                    }
                    // O que não apareceu: apagado (some) ou num cartão tirado (fica offline).
                    db.rawQuery("SELECT key, volume FROM media", null).use { c ->
                        val gone = ArrayList<String>(); val offline = ArrayList<String>()
                        while (c.moveToNext()) {
                            val k = c.getString(0); val vol = c.getString(1)
                            if (k in seen) continue
                            if (mounted != null && vol.lowercase() !in mounted) offline += k else gone += k
                        }
                        gone.forEach { db.delete("media", "key=?", arrayOf(it)) }
                        offline.forEach { db.update("media", ContentValues().apply { put("online", 0) }, "key=?", arrayOf(it)) }
                    }
                    db.setTransactionSuccessful()
                } finally { db.endTransaction() }

                val all = readAll()
                withContext(Dispatchers.Main) { items = all; rebuild() }
            } finally { loading = false }
        }
    }

    private val storageRoot: String by lazy { Environment.getExternalStorageDirectory().absolutePath.trimEnd('/') + "/" }

    private fun query(context: Context, video: Boolean, out: MutableList<Found>) {
        val base: Uri = if (Build.VERSION.SDK_INT >= 29)
            (if (video) MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL) else MediaStore.Audio.Media.getContentUri(MediaStore.VOLUME_EXTERNAL))
        else (if (video) MediaStore.Video.Media.EXTERNAL_CONTENT_URI else MediaStore.Audio.Media.EXTERNAL_CONTENT_URI)

        val cols = arrayListOf(
            MediaStore.MediaColumns._ID, MediaStore.MediaColumns.DISPLAY_NAME, MediaStore.MediaColumns.SIZE,
            MediaStore.MediaColumns.DATE_ADDED, "duration"
        )
        if (video) cols += "height"
        if (Build.VERSION.SDK_INT >= 29) { cols += MediaStore.MediaColumns.RELATIVE_PATH; cols += MediaStore.MediaColumns.VOLUME_NAME }
        else cols += MediaStore.MediaColumns.DATA

        // Músicas: só as que o Android marca como música (sem áudio do WhatsApp, toques...) + o que o Klipfy baixou.
        val where = if (video) null else if (Build.VERSION.SDK_INT >= 29)
            "${MediaStore.Audio.Media.IS_MUSIC} != 0 OR ${MediaStore.MediaColumns.RELATIVE_PATH} LIKE '%Klipfy%'"
        else "${MediaStore.Audio.Media.IS_MUSIC} != 0 OR ${MediaStore.MediaColumns.DATA} LIKE '%Klipfy%'"

        context.contentResolver.query(base, cols.toTypedArray(), where, null, null)?.use { c ->
            val iId = c.getColumnIndexOrThrow(MediaStore.MediaColumns._ID)
            val iName = c.getColumnIndexOrThrow(MediaStore.MediaColumns.DISPLAY_NAME)
            val iSize = c.getColumnIndexOrThrow(MediaStore.MediaColumns.SIZE)
            val iAdded = c.getColumnIndexOrThrow(MediaStore.MediaColumns.DATE_ADDED)
            val iDur = c.getColumnIndex("duration")
            val iH = if (video) c.getColumnIndex("height") else -1
            val iRel = if (Build.VERSION.SDK_INT >= 29) c.getColumnIndex(MediaStore.MediaColumns.RELATIVE_PATH) else -1
            val iVol = if (Build.VERSION.SDK_INT >= 29) c.getColumnIndex(MediaStore.MediaColumns.VOLUME_NAME) else -1
            val iData = if (Build.VERSION.SDK_INT < 29) c.getColumnIndex(MediaStore.MediaColumns.DATA) else -1

            while (c.moveToNext()) {
                val id = c.getLong(iId)
                val name = c.getString(iName) ?: continue
                val size = c.getLong(iSize)
                if (size < (if (video) 300_000L else 700_000L)) continue   // sons curtinhos, gifs...
                var rel: String; var vol: String
                if (iRel >= 0) {
                    rel = c.getString(iRel) ?: ""
                    vol = c.getString(iVol) ?: "external_primary"
                } else {
                    val path = c.getString(iData) ?: continue
                    if (path.startsWith(storageRoot)) { rel = File(path.removePrefix(storageRoot)).parent?.plus("/") ?: ""; vol = "external_primary" }
                    else { // cartão: /storage/1A2B-3C4D/...
                        val parts = path.removePrefix("/storage/").split('/')
                        vol = parts.firstOrNull() ?: "sd"
                        rel = parts.drop(1).dropLast(1).joinToString("/") + "/"
                    }
                }
                if (rel.contains("/.") || rel.startsWith(".")) continue   // pastas escondidas
                val volUri: Uri = if (Build.VERSION.SDK_INT >= 29)
                    (if (video) MediaStore.Video.Media.getContentUri(vol) else MediaStore.Audio.Media.getContentUri(vol)) else base
                val uri = ContentUris.withAppendedId(volUri, id)
                val key = (if (video) "v:" else "a:") + vol + ":" + id
                val (platform, title) = identify(name, rel)
                val v = ContentValues().apply {
                    put("key", key); put("uri", uri.toString()); put("kind", if (video) "video" else "audio")
                    put("title", title); put("name", name); put("rel_path", rel); put("volume", vol)
                    put("size", size); put("duration", if (iDur >= 0) c.getLong(iDur) / 1000.0 else 0.0)
                    put("added", c.getLong(iAdded)); put("height", if (iH >= 0) c.getInt(iH) else 0)
                    put("platform", platform); put("online", 1)
                }
                out += Found(v, key, vol)
            }
        }
    }

    private val platforms = setOf("YouTube", "TikTok", "Instagram", "X", "Facebook", "Twitch", "Kwai", "Vimeo", "Outros")
    private val idRx = Regex("""\s*\[([A-Za-z0-9_-]{5,40})]\s*$""")
    private val prefixRx = Regex("""^\d{1,4}\s*-\s*""")

    /** Arquivo baixado pelo Klipfy? (nome com [ID] dentro de Klipfy/<plataforma>) + título limpo. */
    private fun identify(name: String, rel: String): Pair<String, String> {
        val base = name.substringBeforeLast('.')
        val parts = rel.trimEnd('/').split('/')
        val parent = parts.lastOrNull() ?: ""
        val isKlipfy = parts.any { it.equals("Klipfy", true) } && platforms.any { it.equals(parent, true) } && idRx.containsMatchIn(base)
        if (!isKlipfy) return "" to base.replace('_', ' ').trim().ifEmpty { name }
        val title = prefixRx.replace(idRx.replace(base, ""), "").trim()
        return platforms.first { it.equals(parent, true) } to title.ifEmpty { base }
    }

    // ================================================================== progresso
    suspend fun savePosition(key: String, pos: Double, dur: Double) = withContext(Dispatchers.IO) {
        val watched = dur > 0 && pos >= dur * 0.92
        db.update("media", ContentValues().apply {
            put("position", if (watched) 0.0 else pos); put("watched", if (watched) 1 else 0)
            put("last_played", System.currentTimeMillis())
        }, "key=?", arrayOf(key))
        val all = readAll()
        withContext(Dispatchers.Main) { items = all; rebuild() }
    }

    suspend fun setWatched(keys: Collection<String>, watched: Boolean) = withContext(Dispatchers.IO) {
        keys.forEach { k ->
            db.update("media", ContentValues().apply { put("watched", if (watched) 1 else 0); put("position", 0.0) }, "key=?", arrayOf(k))
        }
        val all = readAll()
        withContext(Dispatchers.Main) { items = all; rebuild() }
    }

    private fun readAll(): List<LocalItem> {
        val list = ArrayList<LocalItem>()
        db.rawQuery("SELECT key,uri,kind,title,name,rel_path,volume,size,duration,added,height,platform,online,position,watched,last_played FROM media", null).use { c ->
            while (c.moveToNext()) list += LocalItem(
                c.getString(0), Uri.parse(c.getString(1)), c.getString(2), c.getString(3), c.getString(4), c.getString(5),
                c.getString(6), c.getLong(7), c.getDouble(8), c.getLong(9), c.getInt(10), c.getString(11),
                c.getInt(12) == 1, c.getDouble(13), c.getInt(14) == 1, c.getLong(15)
            )
        }
        return list
    }

    // ================================================================== árvore (coleções e pastas)
    // Pastas "de sistema" que não viram coleção sozinhas: entra-se nelas para achar o nome de verdade.
    private val generic = setOf("movies", "music", "dcim", "download", "downloads", "pictures", "documents", "android", "media", "recordings", "podcasts", "audiobooks", "alarms", "ringtones", "notifications")

    private fun rebuild() {
        nodes.clear()
        val rootMap = LinkedHashMap<String, LocalNode>()
        for (it in items) {
            val segs = it.relPath.trimEnd('/').split('/').filter { s -> s.isNotEmpty() }
            // WhatsApp fica escondido em Android/media/com.whatsapp/...: vira a coleção "WhatsApp".
            val wa = segs.indexOfFirst { s -> s.equals("WhatsApp", true) || s.equals("WhatsApp Business", true) }
            var start = if (wa >= 0) wa else segs.indexOfFirst { s -> s.lowercase() !in generic && !s.startsWith("com.") }
            if (start < 0) start = (segs.size - 1).coerceAtLeast(0)
            val path = if (segs.isEmpty()) listOf("Celular") else segs.drop(start).ifEmpty { listOf(segs.last()) }
                .filterNot { s -> s.equals("Media", true) }.ifEmpty { listOf(segs.last()) }

            val rootName = path.first()
            var node = rootMap.getOrPut(rootName.lowercase()) { LocalNode("r/" + rootName.lowercase(), rootName, null) }
            for (s in path.drop(1)) {
                val parent = node
                node = parent.children.getOrPut(s.lowercase()) { LocalNode(parent.key + "/" + s.lowercase(), s, parent) }
            }
            node.files += it
        }
        fun finish(n: LocalNode) {
            n.files.sortWith(compareBy(Natural) { f -> f.name })
            val sorted = n.children.values.sortedWith(compareBy(Natural) { c -> c.name })
            n.children.clear(); sorted.forEach { c -> n.children[c.name.lowercase()] = c; finish(c) }
            n.videos = n.files.count { f -> !f.isAudio } + n.children.values.sumOf { c -> c.videos }
            n.audios = n.files.count { f -> f.isAudio } + n.children.values.sumOf { c -> c.audios }
            nodes[n.key] = n
        }
        val list = rootMap.values.sortedWith(compareByDescending<LocalNode> { it.name.equals("Klipfy", true) }.thenComparing(compareBy(Natural) { it.name }))
        list.forEach(::finish)
        roots = list
        version++
    }

    /** Próximo vídeo depois deste, na ordem da coleção (passa de uma pasta para a próxima). */
    fun next(key: String): LocalItem? {
        val it = item(key) ?: return null
        val root = roots.firstOrNull { r -> r.all().any { x -> x.key == key } } ?: return null
        val order = ArrayList<LocalItem>()
        fun walk(n: LocalNode) { order += n.files; n.children.values.forEach(::walk) }
        walk(root)
        val i = order.indexOfFirst { x -> x.key == it.key }
        return order.drop(i + 1).firstOrNull { x -> x.online && x.kind == it.kind }
    }

    /** Pasta onde o arquivo está. */
    fun ownerOf(key: String): LocalNode? = nodes.values.firstOrNull { n -> n.files.any { it.key == key } }
}
