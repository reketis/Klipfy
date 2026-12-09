package com.vexa.klipfy.ui.library

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.IntentSenderRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Delete
import androidx.compose.material.icons.rounded.DoneAll
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.SdCard
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Share
import androidx.compose.material.icons.rounded.SwapHoriz
import androidx.compose.material.icons.rounded.VideoLibrary
import androidx.compose.material.icons.rounded.Videocam
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import com.vexa.klipfy.core.LocalItem
import com.vexa.klipfy.core.LocalNode
import com.vexa.klipfy.core.MediaLibrary
import com.vexa.klipfy.ui.convert.ConvertUi
import com.vexa.klipfy.ui.theme.*
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.Normalizer

// =====================================================================================
// LibraryScreen.kt — A BIBLIOTECA NO CELULAR
// =====================================================================================
// Igual à do PC: pastas viram coleções, subpastas viram "temporadas", e os vídeos aparecem
// como lista de episódios. Segurar o dedo num vídeo começa a SELEÇÃO: aí dá para mandar
// vários para o Converter, compartilhar, marcar como assistidos ou apagar.
// =====================================================================================

/** Estado da tela (fora dela, para não se perder ao trocar de aba). */
object LibraryUi {
    val stack = mutableStateListOf<String>()        // pastas abertas (a última é a atual)
    var searching by mutableStateOf(false)
    var query by mutableStateOf("")
    var filter by mutableStateOf("all")              // all / video / audio
    val selected = mutableStateListOf<String>()
    var playing by mutableStateOf<String?>(null)     // vídeo aberto no player
    var fromStart by mutableStateOf(false)

    fun play(item: LocalItem, fromStart: Boolean = false) { this.fromStart = fromStart; playing = item.key }
}

fun fmtTime(sec: Double): String {
    val s = sec.toLong().coerceAtLeast(0); val h = s / 3600; val m = (s % 3600) / 60; val ss = s % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, ss) else "%d:%02d".format(m, ss)
}
fun fmtBytes(b: Long): String = when {
    b <= 0 -> ""
    b >= 1L shl 30 -> "%.1f GB".format(b / (1024.0 * 1024 * 1024))
    b >= 1L shl 20 -> "%.0f MB".format(b / (1024.0 * 1024))
    else -> "%.0f KB".format(b / 1024.0)
}
private fun norm(s: String) = Normalizer.normalize(s, Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "").lowercase()

/** Permissões para ler os vídeos e músicas do celular (mudaram no Android 13). */
private fun mediaPermissions(): Array<String> =
    if (Build.VERSION.SDK_INT >= 33) arrayOf(Manifest.permission.READ_MEDIA_VIDEO, Manifest.permission.READ_MEDIA_AUDIO)
    else arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE)

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun LibraryScreen(snackbar: SnackbarHostState, onOpenConvert: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val ui = LibraryUi

    fun hasPermission() = mediaPermissions().any { ContextCompat.checkSelfPermission(context, it) == PackageManager.PERMISSION_GRANTED } ||
        (Build.VERSION.SDK_INT >= 34 && ContextCompat.checkSelfPermission(context, Manifest.permission.READ_MEDIA_VISUAL_USER_SELECTED) == PackageManager.PERMISSION_GRANTED)
    var granted by remember { mutableStateOf(hasPermission()) }
    val askPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { granted = hasPermission() }

    LaunchedEffect(Unit) { MediaLibrary.init(context) }
    LaunchedEffect(granted) { MediaLibrary.refresh(context) }

    // O Android avisa quando aparece/some um vídeo: atualiza sozinho (esperando 1,5 s de calmaria).
    DisposableEffect(Unit) {
        var pending: Runnable? = null
        val handler = Handler(Looper.getMainLooper())
        val observer = object : ContentObserver(handler) {
            override fun onChange(selfChange: Boolean) {
                pending?.let(handler::removeCallbacks)
                pending = Runnable { scope.launch { MediaLibrary.refresh(context) } }.also { handler.postDelayed(it, 1500) }
            }
        }
        val r = context.contentResolver
        runCatching { r.registerContentObserver(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, true, observer) }
        runCatching { r.registerContentObserver(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, true, observer) }
        onDispose { r.unregisterContentObserver(observer); pending?.let(handler::removeCallbacks) }
    }

    // ---------- apagar (o Android pede confirmação para arquivos que não são do Klipfy) ----------
    var confirmDelete by remember { mutableStateOf<List<LocalItem>?>(null) }
    val deleteLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartIntentSenderForResult()) { res ->
        if (res.resultCode == Activity.RESULT_OK) {
            ui.selected.clear()
            scope.launch { snackbar.showSnackbar("Arquivos apagados"); MediaLibrary.refresh(context) }
        }
    }
    fun delete(list: List<LocalItem>) {
        val uris = list.filter { it.online }.map { it.uri }
        if (uris.isEmpty()) return
        if (Build.VERSION.SDK_INT >= 30) {
            val pi = MediaStore.createDeleteRequest(context.contentResolver, uris)
            deleteLauncher.launch(IntentSenderRequest.Builder(pi.intentSender).build())
        } else {
            var ok = 0
            uris.forEach { u -> if (runCatching { context.contentResolver.delete(u, null, null) }.getOrDefault(0) > 0) ok++ }
            ui.selected.clear()
            scope.launch {
                snackbar.showSnackbar(if (ok == uris.size) "Arquivos apagados" else "Alguns arquivos não puderam ser apagados")
                MediaLibrary.refresh(context)
            }
        }
    }
    fun share(list: List<LocalItem>) {
        val uris = ArrayList(list.filter { it.online }.map { it.uri })
        if (uris.isEmpty()) return
        val send = if (uris.size == 1) Intent(Intent.ACTION_SEND).putExtra(Intent.EXTRA_STREAM, uris[0])
                   else Intent(Intent.ACTION_SEND_MULTIPLE).putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris)
        send.setType(if (list.all { it.isAudio }) "audio/*" else if (list.none { it.isAudio }) "video/*" else "*/*")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        context.startActivity(Intent.createChooser(send, "Compartilhar").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }
    /** Manda para a aba Converter (lá dá para converter, comprimir ou tirar o áudio). */
    fun toConvert(list: List<LocalItem>) {
        val ok = list.filter { it.online }
        ok.forEach { i -> if (ConvertUi.files.none { it.uri == i.uri }) ConvertUi.files += ConvertUi.Picked(i.uri, i.name, i.size, i.isAudio) }
        ui.selected.clear()
        if (ok.isNotEmpty()) onOpenConvert()
        scope.launch { snackbar.showSnackbar(if (ok.size == 1) "1 arquivo enviado para o Converter" else "${ok.size} arquivos enviados para o Converter") }
    }

    val selItems = MediaLibrary.items.filter { it.key in ui.selected }

    // Voltar: limpa a seleção, fecha a busca ou sobe uma pasta.
    BackHandler(enabled = ui.selected.isNotEmpty() || ui.searching || ui.stack.isNotEmpty()) {
        when {
            ui.selected.isNotEmpty() -> ui.selected.clear()
            ui.searching -> { ui.searching = false; ui.query = "" }
            else -> ui.stack.removeAt(ui.stack.lastIndex)
        }
    }

    val width = cardWidth()
    @Suppress("UNUSED_VARIABLE") val v = MediaLibrary.version   // recompõe quando a biblioteca muda
    val all = MediaLibrary.items.filter { ui.filter == "all" || it.kind == ui.filter }
    val node = MediaLibrary.node(ui.stack.lastOrNull())
    if (ui.stack.isNotEmpty() && node == null) LaunchedEffect(ui.stack.size) { ui.stack.clear() }

    fun onItemClick(it: LocalItem) {
        if (ui.selected.isNotEmpty()) { if (!ui.selected.remove(it.key)) ui.selected += it.key; return }
        if (!it.online) { scope.launch { snackbar.showSnackbar("Esse arquivo está no cartão de memória, que foi tirado.") }; return }
        LibraryUi.play(it)
    }
    fun onItemLong(it: LocalItem) { if (!ui.selected.remove(it.key)) ui.selected += it.key }

    Box(Modifier.fillMaxSize()) {
        LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 110.dp)) {
            // ---------- título ----------
            item(key = "head") {
                Column(Modifier.padding(horizontal = 18.dp).padding(top = 14.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text("Biblioteca", style = MaterialTheme.typography.headlineMedium)
                            val nv = MediaLibrary.items.count { !it.isAudio }; val na = MediaLibrary.items.size - nv
                            Text(if (MediaLibrary.items.isEmpty()) "Seus vídeos e músicas, organizados por pasta." else "$nv vídeos • $na músicas",
                                style = MaterialTheme.typography.bodyMedium, color = Muted)
                        }
                        IconBtn(Icons.Rounded.Search) { ui.searching = !ui.searching; if (!ui.searching) ui.query = "" }
                        IconBtn(Icons.Rounded.Refresh) { scope.launch { MediaLibrary.refresh(context) } }
                    }
                    if (MediaLibrary.loading) LinearProgressIndicator(Modifier.fillMaxWidth().padding(top = 8.dp).clip(CircleShape), color = AccentLine, trackColor = Panel2)
                    if (ui.searching) {
                        OutlinedTextField(
                            value = ui.query, onValueChange = { ui.query = it }, singleLine = true,
                            placeholder = { Text("Buscar vídeos e pastas", color = Faint) },
                            leadingIcon = { Icon(Icons.Rounded.Search, null, tint = Faint) },
                            shape = RoundedCornerShape(50),
                            colors = OutlinedTextFieldDefaults.colors(focusedBorderColor = AccentLine, unfocusedBorderColor = Line2,
                                focusedContainerColor = Panel2, unfocusedContainerColor = Panel2, cursorColor = AccentLine),
                            modifier = Modifier.fillMaxWidth().padding(top = 10.dp)
                        )
                    }
                    Row(Modifier.padding(top = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf("all" to "Tudo", "video" to "Vídeos", "audio" to "Músicas").forEach { (k, l) ->
                            FilterChip(l, ui.filter == k) { ui.filter = k }
                        }
                    }
                }
            }

            if (!granted) {
                item(key = "perm") {
                    Column(
                        Modifier.padding(18.dp).fillMaxWidth().clip(RoundedCornerShape(20.dp)).background(Panel).border(1.dp, Line, RoundedCornerShape(20.dp)).padding(20.dp),
                        horizontalAlignment = Alignment.CenterHorizontally
                    ) {
                        Icon(Icons.Rounded.VideoLibrary, null, tint = AccentLine, modifier = Modifier.size(40.dp))
                        Spacer(Modifier.height(10.dp))
                        Text("Mostrar os vídeos do celular", fontWeight = FontWeight.Bold, fontSize = 17.sp)
                        Text("Para a Biblioteca mostrar também os vídeos e músicas que já estavam no celular (Câmera, WhatsApp, Downloads...), o Android precisa da sua permissão. O que o Klipfy baixou aparece mesmo sem isso.",
                            color = Muted, fontSize = 13.sp, textAlign = TextAlign.Center, modifier = Modifier.padding(vertical = 10.dp))
                        PillButton("Permitir acesso", Icons.Rounded.Check, filled = true) { askPermission.launch(mediaPermissions()) }
                    }
                }
            }

            val q = norm(ui.query.trim())
            when {
                // ---------- busca ----------
                ui.searching && q.isNotEmpty() -> {
                    val found = all.filter { norm(it.title).contains(q) || norm(it.relPath).contains(q) }.take(300)
                    item(key = "sres") { Section(if (found.isEmpty()) "Nada encontrado" else "Resultados (${found.size})") }
                    items(found, key = { "s" + it.key }) { EpisodeRow(it, null, it.key in ui.selected, showFolder = true, onClick = ::onItemClick, onLong = ::onItemLong) }
                }

                // ---------- dentro de uma pasta ----------
                node != null -> {
                    item(key = "crumbs") {
                        val chain = generateSequence(node) { it.parent }.toList().reversed()
                        Row(Modifier.padding(horizontal = 18.dp, vertical = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text("Biblioteca", color = Muted, fontSize = 13.sp, modifier = Modifier.clickable { ui.stack.clear() })
                            chain.forEach { c ->
                                Text("  ›  ", color = Faint, fontSize = 13.sp)
                                Text(c.name, color = if (c == node) TextMain else Muted, fontSize = 13.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
                                    fontWeight = if (c == node) FontWeight.SemiBold else FontWeight.Normal,
                                    modifier = Modifier.clickable { while (ui.stack.isNotEmpty() && ui.stack.last() != c.key) ui.stack.removeAt(ui.stack.lastIndex) })
                            }
                        }
                    }
                    item(key = "nhead") { FolderHeader(node) { it -> LibraryUi.play(it) } }
                    val subs = node.children.values.filter { c -> filtered(c, ui.filter).isNotEmpty() }
                    if (subs.isNotEmpty()) {
                        item(key = "subt") { Section(if (subs.size == 1) "1 pasta" else "${subs.size} pastas") }
                        item(key = "subs") {
                            FlowRow(Modifier.padding(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                                subs.forEach { c -> FolderCard(c, width) { ui.stack += c.key } }
                            }
                        }
                    }
                    val files = node.files.filter { ui.filter == "all" || it.kind == ui.filter }
                    if (files.isNotEmpty()) {
                        item(key = "epst") { Section(if (subs.isNotEmpty()) "Soltos nesta pasta" else if (files.all { it.isAudio }) "Músicas" else "Episódios", "${files.size}") }
                        items(files, key = { "e" + it.key }) { f -> EpisodeRow(f, files.indexOf(f) + 1, f.key in ui.selected, onClick = ::onItemClick, onLong = ::onItemLong) }
                    }
                }

                // ---------- início ----------
                else -> {
                    val resume = all.filter { it.online && it.inProgress }.sortedByDescending { it.lastPlayed }.take(15)
                    if (resume.isNotEmpty()) {
                        item(key = "rest") { Section("Continuar assistindo") }
                        item(key = "resr") {
                            LazyRow(contentPadding = PaddingValues(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                items(resume, key = { "r" + it.key }) { ItemCard(it, width, it.key in ui.selected, true, { x -> onItemClick(x) }, { x -> onItemLong(x) }) }
                            }
                        }
                    }
                    val roots = MediaLibrary.roots.filter { r -> filtered(r, ui.filter).isNotEmpty() }
                    if (roots.isNotEmpty()) {
                        item(key = "rootst") { Section("Suas pastas", if (roots.size == 1) "1 coleção" else "${roots.size} coleções") }
                        item(key = "roots") {
                            FlowRow(Modifier.padding(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                                roots.forEach { r -> FolderCard(r, width) { ui.stack.clear(); ui.stack += r.key } }
                            }
                        }
                        val recent = all.filter { it.online }.sortedByDescending { it.added }.take(15)
                        item(key = "rect") { Section("Adicionados recentemente") }
                        item(key = "recr") {
                            LazyRow(contentPadding = PaddingValues(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                items(recent, key = { "n" + it.key }) { ItemCard(it, width, it.key in ui.selected, true, { x -> onItemClick(x) }, { x -> onItemLong(x) }) }
                            }
                        }
                    } else if (!MediaLibrary.loading) {
                        item(key = "empty") {
                            Column(Modifier.fillMaxWidth().padding(top = 60.dp, start = 30.dp, end = 30.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                                Icon(Icons.Rounded.VideoLibrary, null, tint = Line3, modifier = Modifier.size(56.dp))
                                Text("Nada por aqui ainda", fontWeight = FontWeight.Bold, fontSize = 17.sp, modifier = Modifier.padding(top = 12.dp))
                                Text("Baixe vídeos na aba Baixar: eles aparecem aqui, organizados por plataforma.", color = Muted, fontSize = 13.sp,
                                    textAlign = TextAlign.Center, modifier = Modifier.padding(top = 6.dp))
                            }
                        }
                    }
                }
            }
        }

        // ---------- barra de seleção ----------
        AnimatedVisibility(ui.selected.isNotEmpty(), enter = slideInVertically { it }, exit = slideOutVertically { it },
            modifier = Modifier.align(Alignment.BottomCenter)) {
            Column(
                Modifier.fillMaxWidth().navigationBarsPadding().padding(12.dp).clip(RoundedCornerShape(20.dp)).background(Panel3)
                    .border(1.dp, AccentLine, RoundedCornerShape(20.dp)).padding(horizontal = 14.dp, vertical = 10.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(if (ui.selected.size == 1) "1 selecionado" else "${ui.selected.size} selecionados", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    Text("Todos", color = AccentText, fontSize = 13.sp, modifier = Modifier.clip(RoundedCornerShape(8.dp)).clickable {
                        val pool = node?.files ?: all
                        pool.forEach { if (it.key !in ui.selected) ui.selected += it.key }
                    }.padding(8.dp))
                    IconBtn(Icons.Rounded.Close) { ui.selected.clear() }
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    SelAction(Icons.Rounded.SwapHoriz, "Converter", Modifier.weight(1f)) { toConvert(selItems) }
                    SelAction(Icons.Rounded.Share, "Enviar", Modifier.weight(1f)) { share(selItems) }
                    SelAction(Icons.Rounded.DoneAll, "Assistido", Modifier.weight(1f)) {
                        val keys = ui.selected.toList(); ui.selected.clear(); scope.launch { MediaLibrary.setWatched(keys, true) }
                    }
                    SelAction(Icons.Rounded.Delete, "Apagar", Modifier.weight(1f), tint = Red) { confirmDelete = selItems }
                }
            }
        }
    }

    confirmDelete?.let { list ->
        AlertDialog(
            onDismissRequest = { confirmDelete = null },
            containerColor = Panel,
            title = { Text(if (list.size == 1) "Apagar este arquivo?" else "Apagar ${list.size} arquivos?") },
            text = { Text("Eles serão apagados do celular. Isso não dá para desfazer.", color = Muted) },
            confirmButton = { TextButton(onClick = { confirmDelete = null; delete(list) }) { Text("Apagar", color = Red) } },
            dismissButton = { TextButton(onClick = { confirmDelete = null }) { Text("Cancelar", color = TextMain) } }
        )
    }
}

/** Itens de uma pasta (e subpastas) que passam no filtro Vídeos/Músicas. */
private fun filtered(n: LocalNode, filter: String) = n.all().filter { filter == "all" || it.kind == filter }

// ================================================================== peças visuais
@Composable
fun cardWidth(): Dp {
    val w = LocalConfiguration.current.screenWidthDp
    return when { w >= 900 -> 230.dp; w >= 600 -> 200.dp; else -> ((w - 36 - 12) / 2).dp }
}

@Composable
private fun IconBtn(icon: ImageVector, onClick: () -> Unit) {
    Box(Modifier.size(42.dp).clip(CircleShape).clickable(onClick = onClick), contentAlignment = Alignment.Center) { Icon(icon, null, tint = TextMain) }
}

@Composable
private fun FilterChip(label: String, selected: Boolean, onClick: () -> Unit) {
    val shape = RoundedCornerShape(50)
    Text(label, fontSize = 13.sp, fontWeight = FontWeight.SemiBold, color = if (selected) TextMain else Muted,
        modifier = Modifier.clip(shape).background(if (selected) AccentSoft else Panel2).border(1.dp, if (selected) AccentLine else Line2, shape)
            .clickable(onClick = onClick).padding(horizontal = 14.dp, vertical = 7.dp))
}

@Composable
fun PillButton(text: String, icon: ImageVector, filled: Boolean, onClick: () -> Unit) {
    val shape = RoundedCornerShape(12.dp)
    Row(Modifier.clip(shape).background(if (filled) Color.White else Color(0x33FFFFFF)).clickable(onClick = onClick).padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically) {
        Icon(icon, null, tint = if (filled) Bg else Color.White, modifier = Modifier.size(20.dp))
        Spacer(Modifier.width(8.dp))
        Text(text, fontWeight = FontWeight.Bold, color = if (filled) Bg else Color.White, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
private fun Section(title: String, right: String = "") {
    Row(Modifier.fillMaxWidth().padding(start = 18.dp, end = 18.dp, top = 20.dp, bottom = 10.dp), verticalAlignment = Alignment.Bottom) {
        Text(title, style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
        if (right.isNotEmpty()) Text(right, fontSize = 12.sp, color = Faint)
    }
}

@Composable
private fun SelAction(icon: ImageVector, label: String, modifier: Modifier, tint: Color = TextMain, onClick: () -> Unit) {
    Column(modifier.clip(RoundedCornerShape(12.dp)).clickable(onClick = onClick).padding(vertical = 8.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Icon(icon, null, tint = tint)
        Text(label, fontSize = 11.5.sp, color = tint, modifier = Modifier.padding(top = 3.dp))
    }
}

/** Miniatura 16:9 com ícone de reserva por baixo. */
@Composable
private fun Thumb(item: LocalItem?, modifier: Modifier, fallback: ImageVector, overlay: @Composable BoxScope.() -> Unit = {}) {
    Box(modifier.aspectRatio(16f / 9f).clip(RoundedCornerShape(10.dp)).background(Panel2).border(1.dp, Line, RoundedCornerShape(10.dp)), contentAlignment = Alignment.Center) {
        Icon(fallback, null, tint = Line3, modifier = Modifier.size(30.dp))
        if (item != null) ThumbImage(item)
        overlay()
    }
}

@Composable
private fun Tag(text: String, modifier: Modifier, bg: Color = Color(0xD00B0D10), fg: Color = Color.White) {
    Text(text, fontSize = 10.5.sp, fontWeight = FontWeight.SemiBold, color = fg,
        modifier = modifier.padding(6.dp).clip(RoundedCornerShape(6.dp)).background(bg).padding(horizontal = 6.dp, vertical = 2.dp))
}

@Composable
private fun ProgressBar(f: Float, modifier: Modifier) {
    Box(modifier.fillMaxWidth().height(3.dp).background(Color(0x99000000))) { Box(Modifier.fillMaxWidth(f).fillMaxHeight().background(AccentLine)) }
}

@Composable
private fun SelectedMark(selected: Boolean, modifier: Modifier) {
    if (!selected) return
    Box(modifier.padding(6.dp).size(24.dp).clip(CircleShape).background(Accent), contentAlignment = Alignment.Center) {
        Icon(Icons.Rounded.Check, null, tint = Color.White, modifier = Modifier.size(16.dp))
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun ItemCard(it: LocalItem, width: Dp, selected: Boolean, showFolder: Boolean, onClick: (LocalItem) -> Unit, onLong: (LocalItem) -> Unit) {
    Column(Modifier.width(width).clip(RoundedCornerShape(12.dp)).combinedClickable(onClick = { onClick(it) }, onLongClick = { onLong(it) }).padding(2.dp)) {
        Thumb(it, Modifier.fillMaxWidth().then(if (selected) Modifier.border(3.dp, AccentLine, RoundedCornerShape(10.dp)) else Modifier),
            if (it.isAudio) Icons.Rounded.MusicNote else Icons.Rounded.Videocam) {
            if (it.fromKlipfy) Tag(it.platform, Modifier.align(Alignment.TopStart))
            if (it.duration > 0) Tag(fmtTime(it.duration), Modifier.align(Alignment.BottomEnd))
            if (it.watched) Tag("✓", Modifier.align(Alignment.BottomStart), bg = GreenStrong)
            if (!it.online) Tag("Cartão removido", Modifier.align(Alignment.Center), fg = Yellow)
            if (it.inProgress) ProgressBar(it.progress, Modifier.align(Alignment.BottomCenter))
            SelectedMark(selected, Modifier.align(Alignment.TopEnd))
        }
        Text(it.title, fontWeight = FontWeight.SemiBold, fontSize = 13.sp, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 6.dp, start = 2.dp, end = 2.dp))
        val folder = it.relPath.trimEnd('/').substringAfterLast('/')
        Text(listOfNotNull(folder.takeIf { showFolder && it.isNotEmpty() }, fmtBytes(it.size).takeIf { s -> s.isNotEmpty() }).joinToString(" • "),
            fontSize = 11.sp, color = Muted, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(horizontal = 2.dp))
    }
}

@Composable
private fun FolderCard(n: LocalNode, width: Dp, onClick: () -> Unit) {
    val cover = remember(n.key, MediaLibrary.version) { n.all().firstOrNull { it.online && !it.isAudio } ?: n.all().firstOrNull() }
    Column(Modifier.width(width).clip(RoundedCornerShape(12.dp)).clickable(onClick = onClick).padding(2.dp)) {
        Box(Modifier.fillMaxWidth().padding(horizontal = 16.dp).height(4.dp).clip(RoundedCornerShape(topStart = 6.dp, topEnd = 6.dp)).background(Line2))
        Box(Modifier.fillMaxWidth().padding(horizontal = 8.dp).height(4.dp).clip(RoundedCornerShape(topStart = 6.dp, topEnd = 6.dp)).background(Line3))
        Thumb(cover, Modifier.fillMaxWidth(), Icons.Rounded.Folder) {
            Box(Modifier.fillMaxWidth().align(Alignment.BottomCenter).background(Brush.verticalGradient(listOf(Color.Transparent, Color(0xD9000000)))).padding(8.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Rounded.Folder, null, tint = Color.White, modifier = Modifier.size(14.dp))
                    Spacer(Modifier.width(5.dp))
                    Text("${n.total}", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 12.5.sp)
                }
            }
            if (n.offline) Tag("Cartão removido", Modifier.align(Alignment.Center), fg = Yellow)
        }
        Text(n.name, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(top = 6.dp, start = 2.dp))
        Text(n.info(), fontSize = 11.sp, color = Muted, maxLines = 1, modifier = Modifier.padding(horizontal = 2.dp))
    }
}

@Composable
private fun FolderHeader(n: LocalNode, onPlay: (LocalItem) -> Unit) {
    val list = n.all().filter { it.online }
    val next = list.filter { it.inProgress }.maxByOrNull { it.lastPlayed } ?: list.firstOrNull { !it.watched } ?: list.firstOrNull()
    Column(Modifier.padding(horizontal = 18.dp)) {
        Text(n.name, fontSize = 26.sp, fontWeight = FontWeight.Bold, maxLines = 2, overflow = TextOverflow.Ellipsis)
        Text(n.info(), color = Muted, fontSize = 13.sp, modifier = Modifier.padding(top = 2.dp, bottom = 12.dp))
        if (n.offline) Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(bottom = 10.dp)) {
            Icon(Icons.Rounded.SdCard, null, tint = Yellow, modifier = Modifier.size(16.dp)); Spacer(Modifier.width(6.dp))
            Text("Está no cartão de memória, que foi tirado. Coloque de volta para assistir.", color = Yellow, fontSize = 12.5.sp)
        }
        if (next != null) {
            val verb = if (n.videos == 0) "Ouvir" else "Assistir"
            PillButton(if (next.inProgress) "Continuar: ${next.title}" else if (next == list.first()) verb else "$verb: ${next.title}", Icons.Rounded.PlayArrow, filled = true) { onPlay(next) }
        }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun EpisodeRow(it: LocalItem, num: Int?, selected: Boolean, showFolder: Boolean = false, onClick: (LocalItem) -> Unit, onLong: (LocalItem) -> Unit) {
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 10.dp).clip(RoundedCornerShape(12.dp))
            .background(if (selected) AccentSoft else Color.Transparent)
            .combinedClickable(onClick = { onClick(it) }, onLongClick = { onLong(it) }).padding(horizontal = 8.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        if (num != null) Text("$num", fontSize = 16.sp, color = Muted, textAlign = TextAlign.Center, modifier = Modifier.width(26.dp))
        Spacer(Modifier.width(6.dp))
        Box(Modifier.width(124.dp)) {
            Thumb(it, Modifier.fillMaxWidth(), if (it.isAudio) Icons.Rounded.MusicNote else Icons.Rounded.Videocam) {
                if (it.inProgress) ProgressBar(it.progress, Modifier.align(Alignment.BottomCenter))
                if (it.duration > 0) Tag(fmtTime(it.duration), Modifier.align(Alignment.BottomEnd))
                SelectedMark(selected, Modifier.align(Alignment.TopEnd))
            }
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(it.title, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, color = if (it.online) TextMain else Faint, maxLines = 2, overflow = TextOverflow.Ellipsis)
            val meta = listOfNotNull(
                it.relPath.trimEnd('/').substringAfterLast('/').takeIf { s -> showFolder && s.isNotEmpty() },
                it.platform.takeIf { s -> s.isNotEmpty() },
                if (it.height > 0) "${it.height}p" else null,
                fmtBytes(it.size).takeIf { s -> s.isNotEmpty() },
                if (it.watched) "assistido" else null,
                if (!it.online) "cartão removido" else null
            ).joinToString(" • ")
            Text(meta, fontSize = 12.sp, color = Muted, modifier = Modifier.padding(top = 3.dp), maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
    }
}
