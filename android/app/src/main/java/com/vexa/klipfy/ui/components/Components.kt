package com.vexa.klipfy.ui.components

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CameraAlt
import androidx.compose.material.icons.rounded.ChatBubble
import androidx.compose.material.icons.rounded.Description
import androidx.compose.material.icons.rounded.Language
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.People
import androidx.compose.material.icons.rounded.Videocam
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.ui.theme.*

// =====================================================================================
// Peças visuais reaproveitadas pelas telas (o "App.xaml" do celular).
// =====================================================================================

/** Card padrão: fundo do painel, cantos bem arredondados, borda sutil. */
@Composable
fun KCard(modifier: Modifier = Modifier, padding: Int = 18, content: @Composable () -> Unit) {
    Box(
        modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(22.dp))
            .background(Panel)
            .border(1.dp, Line, RoundedCornerShape(22.dp))
            .padding(padding.dp)
    ) { content() }
}

/** Rótulo de seção em caixa alta ("O QUE VOCÊ QUER?"), com ícone opcional. */
@Composable
fun SectionLabel(text: String, icon: ImageVector? = null, color: Color = Muted, modifier: Modifier = Modifier) {
    Row(modifier.padding(bottom = 10.dp), verticalAlignment = Alignment.CenterVertically) {
        if (icon != null) {
            Icon(icon, null, tint = AccentLine, modifier = Modifier.size(16.dp))
            Spacer(Modifier.width(8.dp))
        }
        Text(text, style = MaterialTheme.typography.labelMedium, color = color)
    }
}

/**
 * Opção em "pílula" (qualidade, formato, pasta...). Feita à mão (Box + clickable) para ficar
 * igualzinha à do PC: fundo cinza, borda; selecionada = fundo azul translúcido e borda azul.
 */
@Composable
fun OptionChip(selected: Boolean, label: String, sub: String? = null, onClick: () -> Unit) {
    val shape = RoundedCornerShape(14.dp)
    Row(
        Modifier
            .clip(shape)
            .background(if (selected) AccentSoft else Panel2)
            .border(1.dp, if (selected) AccentLine else Line2, shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 14.dp, vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, fontWeight = FontWeight.SemiBold, fontSize = 13.sp, color = if (selected) TextMain else TextMain.copy(alpha = 0.85f))
        if (sub != null) {
            Spacer(Modifier.width(6.dp))
            Text(sub, fontSize = 12.sp, color = Faint)
        }
    }
}

/** Botão principal grande (largura toda), com texto principal e um complemento à direita. */
@Composable
fun PrimaryButton(
    text: String, icon: ImageVector, sub: String? = null, enabled: Boolean = true,
    color: Color = Accent, onClick: () -> Unit
) {
    val shape = RoundedCornerShape(18.dp)
    Row(
        Modifier
            .fillMaxWidth()
            .alpha(if (enabled) 1f else 0.45f)
            .clip(shape)
            .background(color)
            .clickable(enabled = enabled, onClick = onClick)
            .padding(horizontal = 20.dp, vertical = 17.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Icon(icon, null, tint = TextMain, modifier = Modifier.size(22.dp))
        Spacer(Modifier.width(12.dp))
        Text(text, color = TextMain, fontWeight = FontWeight.SemiBold, fontSize = 16.sp, modifier = Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis)
        if (sub != null) Text(sub, color = TextMain.copy(alpha = 0.8f), fontSize = 12.5.sp, maxLines = 1)
    }
}

/** Botão pequeno secundário ("Colar", "Limpar", "Abrir"...). */
@Composable
fun SmallButton(text: String, icon: ImageVector? = null, tint: Color = TextMain, onClick: () -> Unit) {
    val shape = RoundedCornerShape(12.dp)
    Row(
        Modifier
            .clip(shape)
            .background(Panel2)
            .border(1.dp, Line2, shape)
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 7.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center
    ) {
        if (icon != null) {
            Icon(icon, null, tint = if (tint == TextMain) AccentLine else tint, modifier = Modifier.size(16.dp))
            Spacer(Modifier.width(6.dp))
        }
        Text(text, fontSize = 13.sp, fontWeight = FontWeight.Medium, color = tint)
    }
}

// ---------- Plataformas ----------

fun platformColors(platform: String): Pair<Color, Color> = when (platform) {
    "YouTube" -> YouTubeSoft to YouTubeText
    "Instagram" -> InstagramSoft to InstagramText
    "Facebook" -> FacebookSoft to AccentText
    "TikTok" -> Panel3 to TextMain
    "Arquivo" -> AccentSoft to AccentText
    else -> Panel3 to Muted
}

fun platformIcon(platform: String): ImageVector = when (platform) {
    "YouTube" -> Icons.Rounded.Videocam
    "TikTok" -> Icons.Rounded.MusicNote
    "Instagram" -> Icons.Rounded.CameraAlt
    "Facebook" -> Icons.Rounded.People
    "X" -> Icons.Rounded.ChatBubble
    "Arquivo" -> Icons.Rounded.Description
    else -> Icons.Rounded.Language
}

/** Selo de texto da plataforma ("YouTube 2"). */
@Composable
fun PlatformPill(platform: String, count: Int? = null) {
    val (bg, fg) = platformColors(platform)
    Row(
        Modifier.clip(RoundedCornerShape(9.dp)).background(bg).padding(horizontal = 10.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(platform, color = fg, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
        if (count != null) {
            Spacer(Modifier.width(6.dp))
            Text("$count", color = fg, fontSize = 11.sp, fontFamily = Mono)
        }
    }
}

/** Selo quadrado (ícone da plataforma + formato), usado nos cards da fila. */
@Composable
fun PlatformTile(platform: String, badge: String, size: Int = 46) {
    val (bg, fg) = platformColors(platform)
    Column(
        Modifier.size(size.dp).clip(RoundedCornerShape(13.dp)).background(bg).border(1.dp, Line2, RoundedCornerShape(13.dp)),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center
    ) {
        Icon(platformIcon(platform), null, tint = fg, modifier = Modifier.size(18.dp))
        Text(badge, color = fg, fontSize = 8.5.sp, fontFamily = Mono, fontWeight = FontWeight.Bold)
    }
}
