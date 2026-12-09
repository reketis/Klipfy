package com.vexa.klipfy.ui.queue

import android.content.Intent
import android.net.Uri
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Layers
import androidx.compose.material.icons.rounded.PauseCircle
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Share
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.core.JobQueue
import com.vexa.klipfy.core.JobQueue.Status
import com.vexa.klipfy.ui.components.PlatformPill
import com.vexa.klipfy.ui.components.PlatformTile
import com.vexa.klipfy.ui.components.SmallButton
import com.vexa.klipfy.ui.theme.*

/**
 * A FILA: um card por item, o mais novo em cima. Mostra o progresso ao vivo e, quando termina,
 * botões para abrir e compartilhar o arquivo.
 */
@Composable
fun QueueScreen() {
    val s by JobQueue.state.collectAsState()
    val context = LocalContext.current
    val items = s.items.asReversed()

    LazyColumn(
        Modifier.fillMaxSize(),
        contentPadding = PaddingValues(horizontal = 18.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item {
            Row(Modifier.padding(top = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("Fila", style = MaterialTheme.typography.headlineMedium)
                    Text(
                        when {
                            s.running && s.activeCount > 0 -> "${s.activeCount} na fila • pode minimizar o app"
                            s.items.isEmpty() -> "Nada por aqui ainda"
                            else -> "Tudo terminado"
                        },
                        style = MaterialTheme.typography.bodyMedium, color = Muted
                    )
                }
                if (s.items.any { it.isFinished }) SmallButton("Limpar", tint = Muted) { JobQueue.clearFinished() }
            }
        }

        // Pausa anti-bloqueio
        s.pauseText?.let { p ->
            item {
                Row(
                    Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(AmberSoft).padding(14.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Icon(Icons.Rounded.PauseCircle, null, tint = Yellow)
                    Spacer(Modifier.width(10.dp))
                    Text(p, color = Yellow, style = MaterialTheme.typography.bodySmall)
                }
            }
        }

        // Ações gerais
        if (s.running || JobQueue.failedCount > 0 || s.summary != null) {
            item {
                Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    s.summary?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = TextMain) }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        if (s.running) SmallButton("Cancelar tudo", Icons.Rounded.Close, tint = Red) { JobQueue.cancelAll() }
                        if (!s.running && JobQueue.failedCount > 0)
                            SmallButton("Tentar os que falharam (${JobQueue.failedCount})", Icons.Rounded.Refresh) { JobQueue.retryFailed(context) }
                    }
                }
            }
        }

        if (items.isEmpty()) {
            item { EmptyState() }
        }

        items(items, key = { it.id }) { item -> QueueCard(item) }
    }
}

@Composable
private fun EmptyState() {
    Column(Modifier.fillMaxWidth().padding(top = 80.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Box(
            Modifier.size(64.dp).clip(RoundedCornerShape(18.dp)).background(Panel2).border(1.dp, Line2, RoundedCornerShape(18.dp)),
            contentAlignment = Alignment.Center
        ) { Icon(Icons.Rounded.Layers, null, tint = Faint, modifier = Modifier.size(28.dp)) }
        Spacer(Modifier.height(14.dp))
        Text("Sua fila está vazia", style = MaterialTheme.typography.titleMedium)
        Spacer(Modifier.height(4.dp))
        Text(
            "Cole links na aba Baixar ou escolha arquivos em Converter para acompanhar o progresso aqui.",
            style = MaterialTheme.typography.bodySmall, color = Faint, textAlign = TextAlign.Center, modifier = Modifier.padding(horizontal = 30.dp)
        )
    }
}

@Composable
private fun QueueCard(item: JobQueue.Item) {
    val context = LocalContext.current
    val shape = RoundedCornerShape(20.dp)
    val (barColor, statusColor) = when (item.status) {
        Status.Done -> GreenStrong to Green
        Status.Skipped -> Line3 to Muted
        Status.Unavailable -> RedStrong to Red
        Status.Blocked, Status.Failed -> Amber to Yellow
        Status.Cancelled -> Line3 to Faint
        else -> Accent to Muted
    }
    val anim by animateFloatAsState((item.progress.coerceIn(0f, 100f)) / 100f, label = "p")

    Column(
        Modifier.fillMaxWidth().clip(shape).background(Panel).border(1.dp, Line, shape).padding(14.dp).animateContentSize()
    ) {
        Row(verticalAlignment = Alignment.Top) {
            PlatformTile(item.platform, item.badge)
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                PlatformPill(item.platform)
                Spacer(Modifier.height(5.dp))
                Text(item.title, fontWeight = FontWeight.SemiBold, fontSize = 14.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
            }
            Spacer(Modifier.width(8.dp))
            val pctText = when {
                item.status == Status.Done -> "100%"
                item.status == Status.Running && item.progress >= 0 -> "${item.progress.toInt()}%"
                else -> ""
            }
            Text(pctText, fontFamily = Mono, fontWeight = FontWeight.Bold, fontSize = 13.sp, color = if (item.status == Status.Done) Green else AccentLine)
        }
        Spacer(Modifier.height(12.dp))

        // Barra: sem % ainda -> animada (indeterminada); com % -> cheia até o valor.
        if (item.status == Status.Running && item.progress < 0) {
            LinearProgressIndicator(Modifier.fillMaxWidth().height(6.dp).clip(CircleShape), color = barColor, trackColor = Sidebar, strokeCap = StrokeCap.Round)
        } else {
            val value = when (item.status) {
                Status.Waiting -> 0f
                Status.Running -> anim
                Status.Blocked, Status.Failed, Status.Cancelled -> anim
                else -> 1f
            }
            LinearProgressIndicator(
                progress = { value },
                modifier = Modifier.fillMaxWidth().height(6.dp).clip(CircleShape),
                color = barColor, trackColor = Sidebar, strokeCap = StrokeCap.Round,
                gapSize = 0.dp, drawStopIndicator = {}
            )
        }
        Spacer(Modifier.height(10.dp))

        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(item.statusText, fontSize = 12.sp, color = statusColor, modifier = Modifier.weight(1f), maxLines = 2, overflow = TextOverflow.Ellipsis)
            if (item.speed.isNotEmpty()) Text(item.speed, fontSize = 11.sp, color = Faint, fontFamily = Mono)
        }

        // Terminado: abrir / compartilhar
        val uri = item.resultUri
        if (item.status == Status.Done && uri != null) {
            Spacer(Modifier.height(12.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SmallButton("Abrir", Icons.Rounded.PlayArrow) {
                    try {
                        context.startActivity(
                            Intent(Intent.ACTION_VIEW).setDataAndType(Uri.parse(uri), item.mime)
                                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
                        )
                    } catch (_: Throwable) { }
                }
                SmallButton("Compartilhar", Icons.Rounded.Share) {
                    val send = Intent(Intent.ACTION_SEND).setType(item.mime).putExtra(Intent.EXTRA_STREAM, Uri.parse(uri))
                        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                    context.startActivity(Intent.createChooser(send, "Compartilhar").addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                }
            }
        }
        if (item.isFinished && item.status != Status.Done) {
            Spacer(Modifier.height(10.dp))
            Text("Remover", fontSize = 12.sp, color = Faint, modifier = Modifier.clip(RoundedCornerShape(8.dp)).clickableNoRipple { JobQueue.remove(item.id) }.padding(vertical = 2.dp))
        }
    }
}

/** clickable sem o "brilho" de toque, para links de texto pequenos. */
@Composable
private fun Modifier.clickableNoRipple(onClick: () -> Unit): Modifier {
    val source = remember { MutableInteractionSource() }
    return this.clickable(interactionSource = source, indication = null, onClick = onClick)
}
