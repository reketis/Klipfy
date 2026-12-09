package com.vexa.klipfy.ui.convert

import android.content.Intent
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.AudioFile
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Compress
import androidx.compose.material.icons.rounded.FolderOpen
import androidx.compose.material.icons.rounded.LibraryMusic
import androidx.compose.material.icons.rounded.Movie
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.SwapHoriz
import androidx.compose.material.icons.rounded.UploadFile
import androidx.compose.material.icons.rounded.VideoFile
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.core.JobQueue
import com.vexa.klipfy.core.Prefs
import com.vexa.klipfy.ui.components.KCard
import com.vexa.klipfy.ui.components.OptionChip
import com.vexa.klipfy.ui.components.PrimaryButton
import com.vexa.klipfy.ui.components.SectionLabel
import com.vexa.klipfy.ui.components.SmallButton
import com.vexa.klipfy.ui.theme.*
import kotlinx.coroutines.launch

/** Estado da tela Converter (fora da tela para não se perder ao trocar de aba). */
object ConvertUi {
    data class Picked(val uri: Uri, val name: String, val size: Long?, val isAudio: Boolean)
    val files = mutableStateListOf<Picked>()
    var format by mutableStateOf("mp4")
    var saveTo by mutableStateOf(Prefs.saveTo)
}

private data class Fmt(val key: String, val title: String, val sub: String, val icon: ImageVector)

private val formats = listOf(
    Fmt("mp4", "MP4 que abre em tudo", "H.264 + AAC, qualidade alta", Icons.Rounded.Movie),
    Fmt("compact", "Vídeo menor", "Até 1080p, bem mais leve", Icons.Rounded.Compress),
    Fmt("mp3", "Só o áudio em MP3", "320 kbps", Icons.Rounded.MusicNote),
    Fmt("m4a", "Só o áudio em M4A", "AAC 192 kbps", Icons.Rounded.LibraryMusic),
)

private fun sizeText(b: Long?): String = when {
    b == null || b <= 0 -> ""
    b >= 1L shl 30 -> "%.1f GB".format(b / (1024.0 * 1024 * 1024))
    b >= 1L shl 20 -> "%.0f MB".format(b / (1024.0 * 1024))
    else -> "%.0f KB".format(b / 1024.0)
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun ConvertScreen(snackbar: SnackbarHostState, onOpenQueue: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val ui = ConvertUi

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        for (uri in uris) {
            if (ui.files.any { it.uri == uri }) continue
            try { context.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) } catch (_: Throwable) { }
            var name = "arquivo"
            var size: Long? = null
            try {
                context.contentResolver.query(uri, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME, android.provider.OpenableColumns.SIZE), null, null, null)?.use { c ->
                    if (c.moveToFirst()) {
                        name = c.getString(0) ?: name
                        if (!c.isNull(1)) size = c.getLong(1)
                    }
                }
            } catch (_: Throwable) { }
            val mime = context.contentResolver.getType(uri) ?: ""
            ui.files += ConvertUi.Picked(uri, name, size, mime.startsWith("audio"))
        }
    }

    val onlyAudio = ui.files.isNotEmpty() && ui.files.all { it.isAudio }
    // Arquivo só de áudio não vira vídeo: força um formato de áudio.
    if (onlyAudio && (ui.format == "mp4" || ui.format == "compact")) ui.format = "mp3"

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 18.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        Column(Modifier.padding(top = 6.dp, bottom = 2.dp)) {
            Text("Converter", style = MaterialTheme.typography.headlineMedium)
            Text("Vídeos do celular para MP4 universal, um tamanho menor ou só o áudio.", style = MaterialTheme.typography.bodyMedium, color = Muted)
        }

        // ---------- 1. Arquivos ----------
        KCard {
            Column {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    SectionLabel("ARQUIVOS", Icons.Rounded.FolderOpen, modifier = Modifier.weight(1f))
                    if (ui.files.isNotEmpty()) SmallButton("Limpar", tint = Muted) { ui.files.clear() }
                }
                if (ui.files.isEmpty()) {
                    val shape = RoundedCornerShape(18.dp)
                    Column(
                        Modifier.fillMaxWidth().clip(shape).background(Panel2).border(1.dp, Line2, shape)
                            .clickable { picker.launch(arrayOf("video/*", "audio/*")) }.padding(vertical = 26.dp),
                        horizontalAlignment = Alignment.CenterHorizontally
                    ) {
                        Icon(Icons.Rounded.UploadFile, null, tint = AccentLine, modifier = Modifier.size(34.dp))
                        Spacer(Modifier.height(8.dp))
                        Text("Escolher vídeos ou áudios", fontWeight = FontWeight.SemiBold)
                        Text("Pode escolher vários de uma vez", fontSize = 12.sp, color = Faint)
                    }
                } else {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        ui.files.toList().forEach { f -> FileRow(f) { ui.files.remove(f) } }
                        Spacer(Modifier.height(2.dp))
                        SmallButton("Adicionar mais", Icons.Rounded.UploadFile) { picker.launch(arrayOf("video/*", "audio/*")) }
                    }
                }
            }
        }

        // ---------- 2. Formato ----------
        AnimatedVisibility(ui.files.isNotEmpty()) {
            KCard {
                Column {
                    SectionLabel("CONVERTER PARA")
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        formats.forEach { f ->
                            val disabled = onlyAudio && (f.key == "mp4" || f.key == "compact")
                            FormatRow(f, ui.format == f.key, disabled) { ui.format = f.key }
                        }
                    }
                }
            }
        }

        // ---------- 3. Salvar em ----------
        AnimatedVisibility(ui.files.isNotEmpty()) {
            KCard {
                Column {
                    SectionLabel("SALVAR EM")
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        OptionChip(ui.saveTo == "gallery", "Galeria", "Filmes / Música") { ui.saveTo = "gallery" }
                        OptionChip(ui.saveTo == "downloads", "Downloads", "pasta Download") { ui.saveTo = "downloads" }
                    }
                    Spacer(Modifier.height(8.dp))
                    Text("Fica em …/Klipfy/Convertidos. O original não é apagado.", style = MaterialTheme.typography.bodySmall, color = Faint)
                }
            }
        }

        val n = ui.files.size
        PrimaryButton(
            text = when (n) { 0 -> "Escolha um arquivo"; 1 -> "Converter"; else -> "Converter $n arquivos" },
            icon = Icons.Rounded.SwapHoriz,
            sub = if (n > 0) formats.first { it.key == ui.format }.title.substringBefore(" que").removePrefix("Só o áudio em ") else null,
            enabled = n > 0
        ) {
            JobQueue.addConversions(context, ui.files.map { it.uri }, ui.format, ui.saveTo)
            ui.files.clear()
            scope.launch {
                val r = snackbar.showSnackbar(if (n == 1) "Conversão na fila" else "$n conversões na fila", actionLabel = "Ver fila")
                if (r == SnackbarResult.ActionPerformed) onOpenQueue()
            }
        }
        Spacer(Modifier.height(8.dp))
    }
}

@Composable
private fun FileRow(f: ConvertUi.Picked, onRemove: () -> Unit) {
    val shape = RoundedCornerShape(14.dp)
    Row(
        Modifier.fillMaxWidth().clip(shape).background(Panel2).border(1.dp, Line2, shape).padding(horizontal = 12.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(Modifier.size(36.dp).clip(RoundedCornerShape(10.dp)).background(AccentSoft), contentAlignment = Alignment.Center) {
            Icon(if (f.isAudio) Icons.Rounded.AudioFile else Icons.Rounded.VideoFile, null, tint = AccentText, modifier = Modifier.size(20.dp))
        }
        Spacer(Modifier.width(10.dp))
        Column(Modifier.weight(1f)) {
            Text(f.name, fontSize = 13.sp, fontWeight = FontWeight.Medium, maxLines = 1, overflow = TextOverflow.Ellipsis)
            val s = sizeText(f.size)
            if (s.isNotEmpty()) Text(s, fontSize = 11.sp, color = Faint, fontFamily = Mono)
        }
        Icon(Icons.Rounded.Close, "Remover", tint = Faint, modifier = Modifier.size(32.dp).clip(RoundedCornerShape(10.dp)).clickable(onClick = onRemove).padding(6.dp))
    }
}

@Composable
private fun FormatRow(f: Fmt, selected: Boolean, disabled: Boolean, onClick: () -> Unit) {
    val shape = RoundedCornerShape(16.dp)
    Row(
        Modifier.fillMaxWidth().clip(shape)
            .background(if (selected) AccentSoft else Panel2)
            .border(1.dp, if (selected) AccentLine else Line2, shape)
            .clickable(enabled = !disabled, onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        val alpha = if (disabled) 0.35f else 1f
        Icon(f.icon, null, tint = (if (selected) AccentText else Muted).copy(alpha = alpha), modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(f.title, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = TextMain.copy(alpha = alpha))
            Text(f.sub, fontSize = 12.sp, color = Faint.copy(alpha = alpha))
        }
        Box(
            Modifier.size(20.dp).clip(RoundedCornerShape(10.dp))
                .border(2.dp, if (selected) AccentLine else Line3, RoundedCornerShape(10.dp)),
            contentAlignment = Alignment.Center
        ) { if (selected) Box(Modifier.size(10.dp).clip(RoundedCornerShape(5.dp)).background(AccentLine)) }
    }
}
