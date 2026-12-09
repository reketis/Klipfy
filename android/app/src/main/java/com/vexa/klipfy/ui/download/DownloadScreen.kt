package com.vexa.klipfy.ui.download

import android.Manifest
import android.content.ClipboardManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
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
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.ContentPaste
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.Link
import androidx.compose.material.icons.rounded.Movie
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.PhotoLibrary
import androidx.compose.material.icons.rounded.Share
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import coil3.compose.AsyncImage
import com.vexa.klipfy.MainActivity
import com.vexa.klipfy.core.DownloadOptions
import com.vexa.klipfy.core.Engine
import com.vexa.klipfy.core.JobQueue
import com.vexa.klipfy.core.Links
import com.vexa.klipfy.core.Prefs
import com.vexa.klipfy.ui.components.KCard
import com.vexa.klipfy.ui.components.OptionChip
import com.vexa.klipfy.ui.components.PlatformPill
import com.vexa.klipfy.ui.components.PrimaryButton
import com.vexa.klipfy.ui.components.SectionLabel
import com.vexa.klipfy.ui.components.SmallButton
import com.vexa.klipfy.ui.theme.*
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * Estado da tela Baixar. Fica num "object" (fora da tela) para não se perder quando você
 * troca de aba: o link colado e as escolhas continuam lá.
 */
object DownloadUi {
    var links by mutableStateOf("")
    var kind by mutableStateOf(Prefs.lastKind)        // "", "video", "audio"
    var quality by mutableStateOf("0:0")              // "ALTURA:FPS"
    var container by mutableStateOf("mp4")
    var audioFmt by mutableStateOf("mp3")
    var kbps by mutableIntStateOf(0)
    var saveTo by mutableStateOf(Prefs.saveTo)
    var probeUrl by mutableStateOf<String?>(null)
    var probe by mutableStateOf<Engine.Probe?>(null)
    var probeLoading by mutableStateOf(false)
    var probeFailed by mutableStateOf(false)
    val cache = HashMap<String, Engine.Probe?>()

    fun options(): DownloadOptions {
        val q = quality.split(':')
        return if (kind == "audio")
            DownloadOptions("audio", audioFormat = audioFmt, kbps = if (audioFmt == "wav" || audioFmt == "flac") 0 else kbps)
        else DownloadOptions("video", height = q[0].toIntOrNull() ?: 0, fps = q.getOrNull(1)?.toIntOrNull() ?: 0, container = container)
    }
}

private fun sizeText(bytes: Long?): String? {
    if (bytes == null || bytes <= 0) return null
    val mb = bytes / 1024.0 / 1024.0
    return if (mb >= 1024) "~%.1f GB".format(mb / 1024) else "~%.0f MB".format(mb)
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun DownloadScreen(snackbar: SnackbarHostState, onOpenQueue: () -> Unit) {
    val ui = DownloadUi
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val engine by Engine.state.collectAsState()
    val incoming by MainActivity.incomingLinks.collectAsState()
    val links = Links.parse(ui.links)
    val single = links.singleOrNull()

    // Links que chegaram por "Compartilhar -> Klipfy".
    LaunchedEffect(incoming) {
        if (incoming.isNotEmpty()) {
            ui.links = (ui.links.trim() + "\n" + incoming.joinToString("\n")).trim()
            MainActivity.incomingLinks.value = emptyList()
            if (ui.kind == "") ui.kind = "video"
        }
    }

    // Lê o vídeo (UM link) para mostrar as qualidades reais. Espera 0,7s você parar de digitar.
    LaunchedEffect(single, ui.kind) {
        if (single == null || ui.kind == "") { ui.probeUrl = null; ui.probe = null; ui.probeLoading = false; ui.probeFailed = false; return@LaunchedEffect }
        if (single == ui.probeUrl && !ui.probeLoading) return@LaunchedEffect
        delay(700)
        ui.probeUrl = single
        if (ui.cache.containsKey(single)) {
            ui.probe = ui.cache[single]; ui.probeFailed = ui.probe == null; ui.probeLoading = false
            return@LaunchedEffect
        }
        ui.probe = null; ui.probeFailed = false; ui.probeLoading = true
        val p = withContext(Dispatchers.IO) { if (Engine.awaitReady()) Engine.probe(single) else null }
        ui.cache[single] = p
        if (ui.probeUrl == single) { ui.probe = p; ui.probeFailed = p == null; ui.probeLoading = false }
    }

    // Permissões pedidas na hora do primeiro download (notificação no Android 13+, pasta no 8/9).
    val notifPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }
    val storagePermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }

    fun start() {
        if (ui.kind == "") { scope.launch { snackbar.showSnackbar("Escolha primeiro: vídeo ou só o áudio.") }; return }
        if (links.isEmpty()) { scope.launch { snackbar.showSnackbar("Cole pelo menos um link válido.") }; return }
        if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            notifPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        if (Build.VERSION.SDK_INT <= 28 && ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED)
            storagePermission.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)

        JobQueue.addDownloads(context, links, ui.options(), ui.saveTo)
        Prefs.lastKind = ui.kind
        val n = links.size
        ui.links = ""
        scope.launch {
            val r = snackbar.showSnackbar(if (n == 1) "Adicionado à fila" else "$n links adicionados à fila", actionLabel = "Ver fila")
            if (r == SnackbarResult.ActionPerformed) onOpenQueue()
        }
    }

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 18.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        // ---------- Cabeçalho ----------
        Column(Modifier.padding(top = 6.dp, bottom = 2.dp)) {
            Text("Baixar", style = MaterialTheme.typography.headlineMedium)
            Text("Vídeos e áudios do YouTube, TikTok, Instagram, X, Facebook e playlists.", style = MaterialTheme.typography.bodyMedium, color = Muted)
        }

        // Motor se preparando (só aparece na primeira vez ou na atualização diária)
        AnimatedVisibility(engine != Engine.State.Ready) {
            val failed = engine == Engine.State.Failed
            Column(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp))
                    .background(if (failed) Color0.RedSoft else AccentSoft).padding(14.dp)
            ) {
                Text(
                    when (engine) {
                        Engine.State.Starting -> "Preparando o Klipfy… (só demora assim na primeira vez)"
                        Engine.State.Updating -> "Atualizando o motor de download…"
                        else -> "O motor não iniciou: ${Engine.errorMessage ?: "erro desconhecido"}"
                    },
                    color = if (failed) Red else AccentText, style = MaterialTheme.typography.bodySmall
                )
                if (!failed) {
                    Spacer(Modifier.height(8.dp))
                    LinearProgressIndicator(Modifier.fillMaxWidth().clip(CircleShape), color = AccentLine, trackColor = Panel2)
                }
            }
        }

        // ---------- 1. Links ----------
        KCard {
            Column {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    SectionLabel("LINKS", Icons.Rounded.Link, modifier = Modifier.weight(1f))
                    SmallButton("Colar", Icons.Rounded.ContentPaste) {
                        val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                        val t = cm.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString()?.trim().orEmpty()
                        if (t.isEmpty()) scope.launch { snackbar.showSnackbar("Não tem nenhum texto copiado.") }
                        else ui.links = (ui.links.trim() + "\n" + t).trim()
                    }
                    if (ui.links.isNotEmpty()) {
                        Spacer(Modifier.width(6.dp))
                        SmallButton("Limpar", tint = Muted) { ui.links = "" }
                    }
                }
                OutlinedTextField(
                    value = ui.links,
                    onValueChange = { ui.links = it },
                    modifier = Modifier.fillMaxWidth(),
                    textStyle = TextStyle(fontFamily = Mono, fontSize = 13.sp, color = TextMain),
                    placeholder = { Text("Cole aqui (um por linha)…\nhttps://youtu.be/…\nhttps://www.tiktok.com/@…", fontFamily = Mono, fontSize = 13.sp, color = Faint) },
                    minLines = 3, maxLines = 7,
                    shape = RoundedCornerShape(16.dp),
                    colors = OutlinedTextFieldDefaults.colors(
                        focusedBorderColor = AccentLine, unfocusedBorderColor = Line2,
                        focusedContainerColor = Panel2, unfocusedContainerColor = Panel2, cursorColor = AccentLine
                    )
                )
                Spacer(Modifier.height(10.dp))
                if (links.isEmpty()) {
                    Text("Dica: no YouTube ou TikTok, toque em Compartilhar → Klipfy.", style = MaterialTheme.typography.bodySmall, color = Faint)
                } else {
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text(
                            if (links.size == 1) "1 link pronto" else "${links.size} links prontos",
                            style = MaterialTheme.typography.bodySmall, color = Muted, modifier = Modifier.align(Alignment.CenterVertically).padding(end = 4.dp)
                        )
                        links.groupBy { Links.platform(it) }.forEach { (p, l) -> PlatformPill(p, l.size) }
                    }
                }
            }
        }

        // ---------- 2. Vídeo ou áudio ----------
        KCard {
            Column {
                SectionLabel("O QUE VOCÊ QUER?")
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    ChoiceCard(Modifier.weight(1f), ui.kind == "video", Icons.Rounded.Movie, "Vídeo", "Imagem e som") { ui.kind = "video" }
                    ChoiceCard(Modifier.weight(1f), ui.kind == "audio", Icons.Rounded.MusicNote, "Só o áudio", "MP3, M4A…") { ui.kind = "audio" }
                }

                // A área que ABRE ao escolher.
                AnimatedVisibility(
                    visible = ui.kind != "",
                    enter = expandVertically() + fadeIn(),
                    exit = shrinkVertically() + fadeOut()
                ) {
                    Column(Modifier.padding(top = 16.dp)) {
                        ProbeArea(single, links.size)
                        if (ui.kind == "video") VideoOptions() else AudioOptions()
                    }
                }
            }
        }

        // ---------- 3. Onde salvar ----------
        KCard {
            Column {
                SectionLabel("SALVAR EM", Icons.Rounded.PhotoLibrary)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    OptionChip(ui.saveTo == "gallery", "Galeria", "Filmes / Música") { ui.saveTo = "gallery"; Prefs.saveTo = "gallery" }
                    OptionChip(ui.saveTo == "downloads", "Downloads", "pasta Download") { ui.saveTo = "downloads"; Prefs.saveTo = "downloads" }
                }
                Spacer(Modifier.height(8.dp))
                Text(
                    "Fica em " + (if (ui.saveTo == "gallery") (if (ui.kind == "audio") "Música" else "Filmes") else "Download") + "/Klipfy/<plataforma>",
                    style = MaterialTheme.typography.bodySmall, color = Faint, fontFamily = Mono
                )
            }
        }

        // ---------- Botão ----------
        val opts = ui.options()
        val exact = ui.probe?.video?.isNotEmpty() == true
        val main = when {
            ui.kind == "" -> "Escolha: vídeo ou áudio"
            links.size <= 1 -> if (ui.kind == "video") "Baixar vídeo" else "Baixar áudio"
            else -> "Baixar ${links.size} " + if (ui.kind == "video") "vídeos" else "áudios"
        }
        val sub = when {
            ui.kind == "" -> null
            links.isEmpty() -> "cole um link"
            else -> opts.describe(exact)
        }
        PrimaryButton(main, Icons.Rounded.Download, sub, enabled = ui.kind != "") { start() }
        Row(Modifier.padding(horizontal = 4.dp), verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Rounded.Share, null, tint = Faint, modifier = Modifier.size(14.dp))
            Spacer(Modifier.width(6.dp))
            Text("Pode colar vários links de uma vez. Playlists viram uma fila.", style = MaterialTheme.typography.bodySmall, color = Faint)
        }
        Spacer(Modifier.height(12.dp))
    }
}

/** Cartão grande "Vídeo" / "Só o áudio". A setinha gira quando ele está aberto. */
@Composable
private fun ChoiceCard(modifier: Modifier, selected: Boolean, icon: ImageVector, title: String, sub: String, onClick: () -> Unit) {
    val shape = RoundedCornerShape(18.dp)
    val rot by animateFloatAsState(if (selected) 180f else 0f, label = "chev")
    Column(
        modifier
            .clip(shape)
            .background(if (selected) AccentSoft else Panel2)
            .border(1.dp, if (selected) AccentLine else Line2, shape)
            .clickable(onClick = onClick)
            .padding(14.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(40.dp).clip(RoundedCornerShape(12.dp)).background(Panel3), contentAlignment = Alignment.Center) {
                Icon(icon, null, tint = AccentLine, modifier = Modifier.size(22.dp))
            }
            Spacer(Modifier.weight(1f))
            Icon(Icons.Rounded.KeyboardArrowDown, null, tint = Faint, modifier = Modifier.rotate(rot))
        }
        Spacer(Modifier.height(12.dp))
        Text(title, style = MaterialTheme.typography.titleMedium)
        Text(sub, style = MaterialTheme.typography.bodySmall, color = Muted)
    }
}

/** Prévia do vídeo lido (um link) ou a explicação dos limites (vários links). */
@Composable
private fun ProbeArea(single: String?, count: Int) {
    val ui = DownloadUi
    if (single == null) {
        Text(
            if (count == 0) "Cole UM link para o Klipfy ler o vídeo e mostrar as qualidades exatas (4K, 1080p 60fps…)."
            else "$count links: escolha um limite. Cada vídeo vem na melhor qualidade até ele.",
            style = MaterialTheme.typography.bodySmall, color = Faint, modifier = Modifier.padding(bottom = 14.dp)
        )
        return
    }
    val shape = RoundedCornerShape(16.dp)
    Row(
        Modifier.fillMaxWidth().padding(bottom = 16.dp).clip(shape).background(Sidebar).border(1.dp, Line, shape).padding(10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(Modifier.size(width = 104.dp, height = 58.dp).clip(RoundedCornerShape(10.dp)).background(Panel3), contentAlignment = Alignment.Center) {
            val thumb = ui.probe?.thumbnail
            if (thumb != null) AsyncImage(model = thumb, contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
            else Icon(if (ui.kind == "audio") Icons.Rounded.MusicNote else Icons.Rounded.Movie, null, tint = Faint)
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            val p = ui.probe
            Text(
                when { ui.probeLoading -> "Lendo o vídeo…"; ui.probeFailed -> "Não consegui ler esse link"; else -> p?.title ?: "…" },
                fontWeight = FontWeight.SemiBold, fontSize = 14.sp, maxLines = 2, overflow = TextOverflow.Ellipsis
            )
            val meta = buildList {
                p?.uploader?.let { add(it) }
                p?.duration?.takeIf { it > 0 }?.let { d -> val s = d.toLong(); add(if (s >= 3600) "%d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60) else "%d:%02d".format(s / 60, s % 60)) }
                add(Links.platform(single))
            }
            Text(meta.joinToString(" • "), fontSize = 12.sp, color = Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
            when {
                ui.probeLoading -> {
                    Spacer(Modifier.height(6.dp))
                    LinearProgressIndicator(Modifier.fillMaxWidth().height(3.dp).clip(CircleShape), color = AccentLine, trackColor = Panel3)
                }
                ui.probeFailed -> Text("Dá para baixar mesmo assim: escolha um limite abaixo.", fontSize = 11.5.sp, color = Yellow)
                p != null -> Text(
                    if (ui.kind == "audio") (p.audioDesc?.let { "Áudio original: $it" } ?: "Pronto para extrair o áudio")
                    else if (p.video.isNotEmpty()) "${p.video.size} qualidades • até ${p.video.first().label}" else "Vem na melhor qualidade disponível",
                    fontSize = 11.5.sp, color = Green
                )
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun VideoOptions() {
    val ui = DownloadUi
    val real = ui.probe?.video.orEmpty()
    SectionLabel("QUALIDADE")
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        OptionChip(ui.quality == "0:0", "Melhor", sizeText(real.firstOrNull()?.approxBytes)) { ui.quality = "0:0" }
        if (real.isNotEmpty()) {
            real.forEach { q ->
                val tag = "${q.height}:${q.fps}"
                OptionChip(ui.quality == tag, q.label, sizeText(q.approxBytes)) { ui.quality = tag }
            }
        } else {
            listOf("2160:0" to "Até 4K", "1440:0" to "Até 1440p", "1080:0" to "Até 1080p", "720:0" to "Até 720p", "480:0" to "Até 480p")
                .forEach { (tag, label) -> OptionChip(ui.quality == tag, label) { ui.quality = tag } }
        }
    }
    // Se a qualidade escolhida não existe neste vídeo, volta para "Melhor".
    LaunchedEffect(real) {
        if (real.isNotEmpty() && ui.quality != "0:0" && real.none { "${it.height}:${it.fps}" == ui.quality }) ui.quality = "0:0"
        if (real.isEmpty() && ui.quality.split(':').getOrNull(1) != "0" && ui.quality != "0:0") ui.quality = "0:0"
    }
    Spacer(Modifier.height(16.dp))
    SectionLabel("FORMATO DO ARQUIVO")
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        OptionChip(ui.container == "mp4", "MP4", "abre em tudo") { ui.container = "mp4" }
        OptionChip(ui.container == "mkv", "MKV", "original") { ui.container = "mkv" }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun AudioOptions() {
    val ui = DownloadUi
    SectionLabel("FORMATO")
    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        listOf("mp3" to "toca em tudo", "m4a" to "original", "opus" to "leve", "wav" to "p/ editar", "flac" to "sem perdas")
            .forEach { (f, sub) -> OptionChip(ui.audioFmt == f, f.uppercase(), sub) { ui.audioFmt = f } }
    }
    Spacer(Modifier.height(16.dp))
    if (ui.audioFmt == "wav" || ui.audioFmt == "flac") {
        Text("Sem perdas: o áudio sai com a mesma qualidade do original (arquivo maior).", style = MaterialTheme.typography.bodySmall, color = Faint)
    } else {
        SectionLabel("QUALIDADE")
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            OptionChip(ui.kbps == 0, if (ui.audioFmt == "mp3") "Melhor" else "Original") { ui.kbps = 0 }
            listOf(320, 256, 192, 128).forEach { k -> OptionChip(ui.kbps == k, "$k kbps") { ui.kbps = k } }
        }
    }
}

/** Cores que não estão na paleta principal. */
private object Color0 {
    val RedSoft = androidx.compose.ui.graphics.Color(0x26DC2626)
}
