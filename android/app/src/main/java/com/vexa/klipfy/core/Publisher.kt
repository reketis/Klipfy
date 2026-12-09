package com.vexa.klipfy.core

import android.content.ContentValues
import android.content.Context
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import kotlinx.coroutines.suspendCancellableCoroutine
import java.io.File
import kotlin.coroutines.resume

/**
 * Leva o arquivo pronto (que o yt-dlp/ffmpeg gerou na pasta interna do app) para onde a pessoa vê:
 *   "gallery"   -> vídeo em Filmes/Klipfy/<plataforma>, áudio em Música/Klipfy/<plataforma>
 *                  (aparece na Galeria e nos apps de música)
 *   "downloads" -> Download/Klipfy/<plataforma>
 * No Android 10+ isso é feito pelo MediaStore (não precisa de permissão nenhuma).
 */
object Publisher {

    fun mimeOf(file: File): String = when (file.extension.lowercase()) {
        "mp4", "m4v" -> "video/mp4"
        "mkv" -> "video/x-matroska"
        "webm" -> "video/webm"
        "mov" -> "video/quicktime"
        "mp3" -> "audio/mpeg"
        "m4a", "aac" -> "audio/mp4"
        "opus", "ogg" -> "audio/ogg"
        "wav" -> "audio/wav"
        "flac" -> "audio/flac"
        else -> "application/octet-stream"
    }

    /** Nome seguro para o arquivo público (sem / \ : * ? " < > |). */
    private fun safeName(name: String) = name.replace(Regex("""[\\/:*?"<>|]"""), "_").take(180)

    suspend fun publish(context: Context, file: File, folder: String, saveTo: String): Uri? {
        val mime = mimeOf(file)
        val isVideo = mime.startsWith("video")
        val isAudio = mime.startsWith("audio")
        val gallery = saveTo == "gallery"

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val (collection, base) = when {
                gallery && isVideo -> MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY) to Environment.DIRECTORY_MOVIES
                gallery && isAudio -> MediaStore.Audio.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY) to Environment.DIRECTORY_MUSIC
                else -> MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY) to Environment.DIRECTORY_DOWNLOADS
            }
            val values = ContentValues().apply {
                put(MediaStore.MediaColumns.DISPLAY_NAME, safeName(file.name))
                put(MediaStore.MediaColumns.MIME_TYPE, mime)
                put(MediaStore.MediaColumns.RELATIVE_PATH, "$base/Klipfy/$folder")
                put(MediaStore.MediaColumns.IS_PENDING, 1)   // "ainda escrevendo": ninguém vê pela metade
            }
            val resolver = context.contentResolver
            val uri = resolver.insert(collection, values) ?: return null
            return try {
                resolver.openOutputStream(uri)?.use { out -> file.inputStream().use { it.copyTo(out) } }
                values.clear()
                values.put(MediaStore.MediaColumns.IS_PENDING, 0)
                resolver.update(uri, values, null, null)
                uri
            } catch (e: Throwable) {
                resolver.delete(uri, null, null)
                null
            }
        }

        // Android 8 e 9: cópia direta para a pasta pública + aviso ao sistema (MediaScanner).
        @Suppress("DEPRECATION")
        val baseDir = Environment.getExternalStoragePublicDirectory(
            when {
                gallery && isVideo -> Environment.DIRECTORY_MOVIES
                gallery && isAudio -> Environment.DIRECTORY_MUSIC
                else -> Environment.DIRECTORY_DOWNLOADS
            }
        )
        val dir = File(baseDir, "Klipfy/$folder").apply { mkdirs() }
        val target = File(dir, safeName(file.name))
        file.copyTo(target, overwrite = true)
        return suspendCancellableCoroutine { cont ->
            MediaScannerConnection.scanFile(context, arrayOf(target.absolutePath), arrayOf(mime)) { _, uri ->
                if (cont.isActive) cont.resume(uri)
            }
        }
    }
}
