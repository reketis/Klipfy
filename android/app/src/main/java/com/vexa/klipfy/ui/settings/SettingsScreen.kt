package com.vexa.klipfy.ui.settings

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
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
import androidx.compose.material.icons.rounded.DeleteSweep
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Memory
import androidx.compose.material.icons.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.core.Engine
import com.vexa.klipfy.core.Prefs
import com.vexa.klipfy.ui.components.KCard
import com.vexa.klipfy.ui.components.OptionChip
import com.vexa.klipfy.ui.components.SectionLabel
import com.vexa.klipfy.ui.components.SmallButton
import com.vexa.klipfy.ui.convert.ConvertUi
import com.vexa.klipfy.ui.download.DownloadUi
import com.vexa.klipfy.ui.theme.*
import kotlinx.coroutines.launch

private const val APP_VERSION = "1.0.0"
private const val REPO = "https://github.com/reketis/Klipfy"

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SettingsScreen(snackbar: SnackbarHostState) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val engine by Engine.state.collectAsState()
    var saveTo by remember { mutableStateOf(Prefs.saveTo) }
    var confirmForget by remember { mutableStateOf(false) }
    var historyCount by remember { mutableStateOf(countHistory()) }

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 18.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp)
    ) {
        Column(Modifier.padding(top = 6.dp, bottom = 2.dp)) {
            Text("Ajustes", style = MaterialTheme.typography.headlineMedium)
            Text("Onde salvar, o motor de download e o histórico.", style = MaterialTheme.typography.bodyMedium, color = Muted)
        }

        // ---------- Pasta padrão ----------
        KCard {
            Column {
                SectionLabel("SALVAR EM (PADRÃO)", Icons.Rounded.Folder)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    listOf("gallery" to ("Galeria" to "Filmes / Música"), "downloads" to ("Downloads" to "pasta Download")).forEach { (key, t) ->
                        OptionChip(saveTo == key, t.first, t.second) {
                            saveTo = key; Prefs.saveTo = key
                            DownloadUi.saveTo = key; ConvertUi.saveTo = key
                        }
                    }
                }
                Spacer(Modifier.height(8.dp))
                Text(
                    "Galeria: vídeos em Filmes/Klipfy e áudios em Música/Klipfy (aparecem na galeria e no player de música). " +
                        "Downloads: tudo em Download/Klipfy.",
                    style = MaterialTheme.typography.bodySmall, color = Faint
                )
            }
        }

        // ---------- Motor ----------
        KCard {
            Column {
                SectionLabel("MOTOR DE DOWNLOAD", Icons.Rounded.Memory)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val (dot, label) = when (engine) {
                        Engine.State.Ready -> Green to "Pronto"
                        Engine.State.Updating -> Yellow to "Atualizando…"
                        Engine.State.Starting -> Yellow to "Preparando…"
                        Engine.State.Failed -> Red to "Não iniciou"
                    }
                    Box(Modifier.size(9.dp).clip(CircleShape).background(dot))
                    Spacer(Modifier.width(8.dp))
                    Text(label, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                    Text("yt-dlp ${Engine.version ?: "—"}", fontFamily = Mono, fontSize = 12.sp, color = Faint)
                }
                if (engine == Engine.State.Failed) {
                    Spacer(Modifier.height(6.dp))
                    Text(Engine.errorMessage ?: "Erro desconhecido", style = MaterialTheme.typography.bodySmall, color = Red)
                }
                Spacer(Modifier.height(10.dp))
                Text(
                    "Os sites mudam o tempo todo; o Klipfy atualiza o motor sozinho uma vez por dia. " +
                        "Se algum link parar de funcionar, atualize agora.",
                    style = MaterialTheme.typography.bodySmall, color = Faint
                )
                Spacer(Modifier.height(12.dp))
                SmallButton(if (engine == Engine.State.Updating) "Atualizando…" else "Atualizar agora", Icons.Rounded.Refresh) {
                    if (engine != Engine.State.Ready) return@SmallButton
                    scope.launch {
                        val ok = Engine.updateIfNeeded(force = true)
                        snackbar.showSnackbar(if (ok) "Motor atualizado (yt-dlp ${Engine.version ?: "?"})" else "Não deu para atualizar agora. Confira a internet.")
                    }
                }
            }
        }

        // ---------- Histórico ----------
        KCard {
            Column {
                SectionLabel("HISTÓRICO", Icons.Rounded.DeleteSweep)
                Text(
                    "O Klipfy lembra o que já baixou ($historyCount ${if (historyCount == 1) "item" else "itens"}) para não baixar de novo " +
                        "nem gastar pedidos à toa (é isso que ajuda a não ser bloqueado).",
                    style = MaterialTheme.typography.bodySmall, color = Faint
                )
                Spacer(Modifier.height(12.dp))
                SmallButton("Esquecer histórico", Icons.Rounded.DeleteSweep, tint = Red) { confirmForget = true }
            }
        }

        // ---------- Sobre ----------
        KCard {
            Column {
                SectionLabel("SOBRE", Icons.Rounded.Info)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Klipfy", fontWeight = FontWeight.Bold, fontSize = 18.sp)
                    Spacer(Modifier.width(8.dp))
                    Text("v$APP_VERSION", fontFamily = Mono, fontSize = 12.sp, color = AccentText,
                        modifier = Modifier.clip(RoundedCornerShape(8.dp)).background(AccentSoft).padding(horizontal = 8.dp, vertical = 3.dp))
                }
                Spacer(Modifier.height(8.dp))
                Text(
                    "Baixe só o que você tem direito de baixar (seus vídeos, conteúdo livre ou com permissão). " +
                        "Feito com yt-dlp e FFmpeg.",
                    style = MaterialTheme.typography.bodySmall, color = Faint
                )
                Spacer(Modifier.height(10.dp))
                Row(
                    Modifier.clip(RoundedCornerShape(10.dp)).clickable {
                        try { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(REPO)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) } catch (_: Throwable) { }
                    }.padding(vertical = 4.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("github.com/reketis/Klipfy", color = AccentLine, fontSize = 13.sp)
                    Spacer(Modifier.width(4.dp))
                    Icon(Icons.Rounded.OpenInNew, null, tint = AccentLine, modifier = Modifier.size(14.dp))
                }
            }
        }
        Spacer(Modifier.height(8.dp))
    }

    if (confirmForget) {
        AlertDialog(
            onDismissRequest = { confirmForget = false },
            containerColor = Panel,
            title = { Text("Esquecer o histórico?") },
            text = { Text("Depois disso o Klipfy vai baixar de novo links que você já baixou antes. Os arquivos salvos não são apagados.", color = Muted) },
            confirmButton = {
                TextButton(onClick = {
                    confirmForget = false
                    try { Engine.archiveFile.delete() } catch (_: Throwable) { }
                    historyCount = countHistory()
                    scope.launch { snackbar.showSnackbar("Histórico apagado") }
                }) { Text("Esquecer", color = Red) }
            },
            dismissButton = { TextButton(onClick = { confirmForget = false }) { Text("Cancelar", color = TextMain) } }
        )
    }
}

private fun countHistory(): Int = try {
    val f = Engine.archiveFile
    if (f.exists()) f.readLines().count { it.isNotBlank() } else 0
} catch (_: Throwable) { 0 }
