package com.vexa.klipfy.ui.library

import android.content.Context
import android.graphics.Bitmap
import android.os.Build
import android.provider.MediaStore
import android.util.LruCache
import android.util.Size
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import com.vexa.klipfy.core.LocalItem
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

// =====================================================================================
// Miniaturas: o próprio Android gera (e guarda) a miniatura de cada vídeo e a capa das músicas.
// Aqui só pedimos e guardamos as últimas na memória (LruCache) para a rolagem ficar lisa.
// =====================================================================================

object Thumbs {
    // Até 1/8 da memória do app para miniaturas.
    private val cache = object : LruCache<String, Bitmap>((Runtime.getRuntime().maxMemory() / 8).toInt()) {
        override fun sizeOf(key: String, value: Bitmap) = value.byteCount
    }
    private val missing = HashSet<String>()

    fun cached(key: String): Bitmap? = cache.get(key)

    suspend fun load(context: Context, item: LocalItem): Bitmap? {
        cache.get(item.key)?.let { return it }
        if (!item.online || item.key in missing) return null
        return withContext(Dispatchers.IO) {
            val bmp = runCatching {
                if (Build.VERSION.SDK_INT >= 29) context.contentResolver.loadThumbnail(item.uri, Size(480, 270), null)
                else if (!item.isAudio) {
                    @Suppress("DEPRECATION")
                    MediaStore.Video.Thumbnails.getThumbnail(context.contentResolver, item.uri.lastPathSegment!!.toLong(), MediaStore.Video.Thumbnails.MINI_KIND, null)
                } else null
            }.getOrNull()
            if (bmp != null) cache.put(item.key, bmp) else synchronized(missing) { missing += item.key }
            bmp
        }
    }
}

/** A miniatura de um item (aparece quando fica pronta). */
@Composable
fun ThumbImage(item: LocalItem, modifier: Modifier = Modifier.fillMaxSize()) {
    val context = LocalContext.current
    val bmp by produceState(initialValue = Thumbs.cached(item.key), item.key) { if (value == null) value = Thumbs.load(context, item) }
    bmp?.let { Image(it.asImageBitmap(), null, contentScale = ContentScale.Crop, modifier = modifier) }
}
