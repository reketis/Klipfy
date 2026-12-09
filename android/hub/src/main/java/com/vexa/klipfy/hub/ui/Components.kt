package com.vexa.klipfy.hub.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Videocam
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import coil3.compose.AsyncImage
import com.vexa.klipfy.hub.data.Hub
import com.vexa.klipfy.hub.data.Item
import com.vexa.klipfy.hub.data.Node
import com.vexa.klipfy.hub.ui.theme.*

// =====================================================================================
// Peças visuais do Hub: miniatura, card de vídeo, card de pasta, fileiras, botões.
// =====================================================================================

fun fmt(sec: Double): String {
    val s = sec.toLong().coerceAtLeast(0)
    val h = s / 3600; val m = (s % 3600) / 60; val ss = s % 60
    return if (h > 0) "%d:%02d:%02d".format(h, m, ss) else "%d:%02d".format(m, ss)
}

fun fmtSize(b: Long): String = when {
    b <= 0 -> ""
    b >= 1L shl 30 -> "%.1f GB".format(b / (1024.0 * 1024 * 1024))
    b >= 1L shl 20 -> "%.0f MB".format(b / (1024.0 * 1024))
    else -> "%.0f KB".format(b / 1024.0)
}

/** Largura dos cards: maior em tablet/TV, menor no celular. */
@Composable
fun cardWidth(): Dp {
    val w = LocalConfiguration.current.screenWidthDp
    return when { w >= 1100 -> 260.dp; w >= 700 -> 210.dp; else -> 168.dp }
}

/** Borda azul quando o item está selecionado pelo controle remoto da TV (D-pad). */
@Composable
fun Modifier.tvClickable(shape: RoundedCornerShape = RoundedCornerShape(12.dp), onClick: () -> Unit): Modifier {
    val source = remember { MutableInteractionSource() }
    val focused by source.collectIsFocusedAsState()
    return this
        .clip(shape)
        .then(if (focused) Modifier.border(3.dp, AccentLine, shape) else Modifier)
        .clickable(interactionSource = source, indication = null, onClick = onClick)
}

fun platformColor(p: String): Color = when (p) {
    "YouTube" -> YouTubeText; "TikTok" -> Color(0xFF67E8F9); "Instagram" -> InstagramText
    "Facebook" -> AccentText; "Local" -> Muted; else -> TextMain
}

/** Miniatura 16:9 com o ícone de reserva por baixo. */
@Composable
fun Thumb(id: String?, hasThumb: Boolean, fallback: ImageVector, modifier: Modifier = Modifier, overlay: @Composable BoxScope.() -> Unit = {}) {
    Box(
        modifier.aspectRatio(16f / 9f).clip(RoundedCornerShape(10.dp)).background(Panel2).border(1.dp, Line, RoundedCornerShape(10.dp)),
        contentAlignment = Alignment.Center
    ) {
        Icon(fallback, null, tint = Line3, modifier = Modifier.size(34.dp))
        if (id != null && hasThumb)
            AsyncImage(model = Hub.thumbUrl(id), contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
        overlay()
    }
}

@Composable
fun Badge(text: String, modifier: Modifier = Modifier, bg: Color = Color(0xD00B0D10), fg: Color = Color.White) {
    Text(text, fontSize = 10.5.sp, fontWeight = FontWeight.SemiBold, color = fg,
        modifier = modifier.padding(6.dp).clip(RoundedCornerShape(6.dp)).background(bg).padding(horizontal = 6.dp, vertical = 2.dp))
}

@Composable
fun ItemCard(it: Item, showFolder: Boolean, width: Dp, onClick: () -> Unit) {
    Column(Modifier.width(width).tvClickable(onClick = onClick).padding(2.dp)) {
        Thumb(it.id, it.thumb, if (it.isAudio) Icons.Rounded.MusicNote else Icons.Rounded.Videocam, Modifier.fillMaxWidth()) {
            Badge(it.platformLabel, Modifier.align(Alignment.TopStart), fg = platformColor(it.platform))
            if (it.duration > 0) Badge(fmt(it.duration), Modifier.align(Alignment.BottomEnd))
            if (it.watched) Badge("✓ Assistido", Modifier.align(Alignment.BottomStart), bg = GreenStrong)
            if (!it.online) Badge("Disco desconectado", Modifier.align(Alignment.Center), fg = Yellow)
            if (it.inProgress) ProgressLine(it.progress, Modifier.align(Alignment.BottomCenter))
        }
        Text(it.title, fontWeight = FontWeight.SemiBold, fontSize = 13.5.sp, maxLines = 2, overflow = TextOverflow.Ellipsis,
            color = TextMain, modifier = Modifier.padding(top = 7.dp, start = 2.dp, end = 2.dp))
        val meta = listOfNotNull(
            it.folder.takeIf { showFolder && it.isNotEmpty() },
            if (it.height > 0) (if (it.height >= 2160) "4K" else "${it.height}p") else if (it.isAudio) it.ext.uppercase() else null,
            fmtSize(it.size).takeIf { s -> s.isNotEmpty() }
        ).joinToString(" • ")
        Text(meta, fontSize = 11.5.sp, color = Muted, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(horizontal = 2.dp, vertical = 2.dp))
    }
}

@Composable
fun ProgressLine(f: Float, modifier: Modifier = Modifier) {
    Box(modifier.fillMaxWidth().height(3.dp).background(Color(0x99000000))) {
        Box(Modifier.fillMaxWidth(f).fillMaxHeight().background(AccentLine))
    }
}

@Composable
fun FolderCard(n: Node, width: Dp, onClick: () -> Unit) {
    Column(Modifier.width(width).tvClickable(onClick = onClick).padding(2.dp)) {
        // "pilha" atrás: cara de pasta com vários vídeos
        Box(Modifier.fillMaxWidth().padding(horizontal = 16.dp).height(4.dp).clip(RoundedCornerShape(topStart = 6.dp, topEnd = 6.dp)).background(Line2))
        Box(Modifier.fillMaxWidth().padding(horizontal = 8.dp).height(4.dp).clip(RoundedCornerShape(topStart = 6.dp, topEnd = 6.dp)).background(Line3))
        Thumb(n.cover, n.cover != null, Icons.Rounded.Folder, Modifier.fillMaxWidth()) {
            Box(Modifier.fillMaxWidth().align(Alignment.BottomCenter).background(Brush.verticalGradient(listOf(Color.Transparent, Color(0xD9000000)))).padding(8.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Rounded.Folder, null, tint = Color.White, modifier = Modifier.size(14.dp))
                    Spacer(Modifier.width(5.dp))
                    Text("${n.total}", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 12.5.sp)
                }
            }
            if (n.offline) Badge("Disco desconectado", Modifier.align(Alignment.Center), fg = Yellow)
        }
        Text(n.name, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, maxLines = 1, overflow = TextOverflow.Ellipsis,
            color = TextMain, modifier = Modifier.padding(top = 7.dp, start = 2.dp))
        Text(n.info, fontSize = 11.5.sp, color = Muted, maxLines = 1, modifier = Modifier.padding(horizontal = 2.dp, vertical = 2.dp))
    }
}

/** Título de seção + fileira que rola para o lado (como na Netflix). */
fun LazyListScope.rowSection(title: String, count: Int, more: (() -> Unit)? = null, id: String = title, content: LazyListScope.() -> Unit) {
    if (count == 0) return
    item(key = "h_$id") { SectionTitle(title, more) }
    item(key = "r_$id") {
        LazyRow(contentPadding = PaddingValues(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp)) { content() }
        Spacer(Modifier.height(10.dp))
    }
}

@Composable
fun SectionTitle(title: String, more: (() -> Unit)? = null) {
    Row(Modifier.fillMaxWidth().padding(start = 18.dp, end = 10.dp, top = 18.dp, bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        Text(title, style = MaterialTheme.typography.titleLarge, color = TextMain, modifier = Modifier.weight(1f))
        if (more != null) Text("Ver tudo ›", fontSize = 13.sp, color = Muted, modifier = Modifier.tvClickable(RoundedCornerShape(8.dp), more).padding(8.dp))
    }
}

@Composable
fun BigButton(text: String, icon: ImageVector = Icons.Rounded.PlayArrow, white: Boolean = true, onClick: () -> Unit) {
    val shape = RoundedCornerShape(10.dp)
    Row(
        Modifier.tvClickable(shape, onClick).background(if (white) Color.White else Color(0x33FFFFFF), shape).padding(horizontal = 18.dp, vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Icon(icon, null, tint = if (white) Bg else Color.White, modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(8.dp))
        Text(text, fontWeight = FontWeight.Bold, color = if (white) Bg else Color.White, fontSize = 15.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/** Destaque grande do topo, com a miniatura de fundo. */
@Composable
fun Hero(bgId: String?, kicker: String, title: String, text: String, buttons: @Composable () -> Unit) {
    val tall = bgId != null
    Box(Modifier.fillMaxWidth().then(if (tall) Modifier.height(340.dp) else Modifier)) {
        if (bgId != null) {
            AsyncImage(model = Hub.thumbUrl(bgId), contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize())
            Box(Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(Color(0x660B0D10), Color(0x990B0D10), Bg))))
        }
        Column(Modifier.align(Alignment.BottomStart).padding(horizontal = 18.dp, vertical = 16.dp)) {
            Text(kicker.uppercase(), fontSize = 11.5.sp, fontWeight = FontWeight.SemiBold, letterSpacing = 1.sp, color = AccentText)
            Spacer(Modifier.height(6.dp))
            Text(title, fontSize = 28.sp, lineHeight = 32.sp, fontWeight = FontWeight.Bold, color = TextMain, maxLines = 2, overflow = TextOverflow.Ellipsis)
            if (text.isNotEmpty()) Text(text, fontSize = 13.5.sp, color = Color(0xFFCBD5E1), modifier = Modifier.padding(top = 4.dp))
            Spacer(Modifier.height(14.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) { buttons() }
        }
    }
}
