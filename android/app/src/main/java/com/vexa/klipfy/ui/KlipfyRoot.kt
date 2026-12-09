package com.vexa.klipfy.ui

import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.Layers
import androidx.compose.material.icons.rounded.Menu
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.SwapHoriz
import androidx.compose.material.icons.rounded.VideoLibrary
import androidx.compose.material3.DrawerValue
import androidx.compose.material3.Icon
import androidx.compose.material3.ModalDrawerSheet
import androidx.compose.material3.ModalNavigationDrawer
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.rememberDrawerState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.MainActivity
import com.vexa.klipfy.core.JobQueue
import com.vexa.klipfy.ui.convert.ConvertScreen
import com.vexa.klipfy.ui.download.DownloadScreen
import com.vexa.klipfy.ui.library.LibraryScreen
import com.vexa.klipfy.ui.library.LibraryUi
import com.vexa.klipfy.ui.library.LocalPlayer
import com.vexa.klipfy.ui.queue.QueueScreen
import com.vexa.klipfy.ui.settings.SettingsScreen
import com.vexa.klipfy.ui.theme.*
import kotlinx.coroutines.launch

/**
 * A "casca" do app no celular: menu lateral escondido na esquerda (igual à barra do PC).
 * Arraste o dedo da borda esquerda para a direita, ou toque no ☰, para abrir.
 */
private data class Tab(val label: String, val sub: String, val icon: ImageVector)

private val tabs = listOf(
    Tab("Baixar", "Vídeos e áudios por link", Icons.Rounded.Download),
    Tab("Fila", "Progresso dos downloads", Icons.Rounded.Layers),
    Tab("Biblioteca", "Seus vídeos e músicas", Icons.Rounded.VideoLibrary),
    Tab("Converter", "Arquivos do celular", Icons.Rounded.SwapHoriz),
    Tab("Ajustes", "Pasta, motor e histórico", Icons.Rounded.Settings),
)

@Composable
fun KlipfyRoot() {
    var tab by rememberSaveable { mutableIntStateOf(0) }
    val snackbar = remember { SnackbarHostState() }
    val drawer = rememberDrawerState(DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    val queue by JobQueue.state.collectAsState()
    val openQueue by MainActivity.openQueue.collectAsState()
    val incoming by MainActivity.incomingLinks.collectAsState()

    // Tocou na notificação -> abre a Fila. Compartilhou um link -> abre o Baixar.
    LaunchedEffect(openQueue) { if (openQueue) { tab = 1; MainActivity.openQueue.value = false } }
    LaunchedEffect(incoming) { if (incoming.isNotEmpty()) tab = 0 }

    // Voltar com o menu aberto só fecha o menu.
    BackHandler(enabled = drawer.isOpen) { scope.launch { drawer.close() } }

    fun go(i: Int) {
        tab = i
        scope.launch { drawer.close() }
    }

    // Vídeo da Biblioteca aberto: o player ocupa a tela inteira (sem menu nem barra de cima).
    val playing = LibraryUi.playing
    if (playing != null) {
        LocalPlayer(playing, LibraryUi.fromStart) { LibraryUi.playing = null }
        return
    }

    ModalNavigationDrawer(
        drawerState = drawer,
        gesturesEnabled = true,
        scrimColor = Bg.copy(alpha = 0.6f),
        drawerContent = {
            ModalDrawerSheet(
                drawerContainerColor = Sidebar,
                drawerShape = RoundedCornerShape(topEnd = 26.dp, bottomEnd = 26.dp),
                modifier = Modifier.width(290.dp)
            ) {
                Column(Modifier.fillMaxHeight().statusBarsPadding().navigationBarsPadding().padding(16.dp)) {
                    // Marca
                    Row(Modifier.padding(start = 6.dp, top = 8.dp, bottom = 26.dp), verticalAlignment = Alignment.CenterVertically) {
                        Box(Modifier.size(38.dp).clip(RoundedCornerShape(11.dp)).background(Accent), contentAlignment = Alignment.Center) {
                            Icon(Icons.Rounded.PlayArrow, null, tint = TextMain, modifier = Modifier.size(24.dp))
                        }
                        Spacer(Modifier.width(12.dp))
                        Column {
                            Text("Klipfy", fontWeight = FontWeight.Bold, fontSize = 20.sp)
                            Text("v1.0.0", fontFamily = Mono, fontSize = 11.sp, color = Faint)
                        }
                    }

                    Text("FERRAMENTAS", fontSize = 11.sp, fontWeight = FontWeight.SemiBold, color = Faint, modifier = Modifier.padding(start = 10.dp, bottom = 8.dp))
                    tabs.forEachIndexed { i, t ->
                        DrawerItem(t, selected = tab == i, badge = if (i == 1 && queue.activeCount > 0) queue.activeCount else null) { go(i) }
                        Spacer(Modifier.height(4.dp))
                    }

                    Spacer(Modifier.weight(1f))
                    Text(
                        "Dica: arraste da borda esquerda para abrir este menu.",
                        fontSize = 11.sp, color = Faint, modifier = Modifier.padding(horizontal = 10.dp)
                    )
                }
            }
        }
    ) {
        Scaffold(
            containerColor = Bg,
            snackbarHost = { SnackbarHost(snackbar) },
            topBar = {
                Row(
                    Modifier.fillMaxWidth().statusBarsPadding().padding(horizontal = 10.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Box(
                        Modifier.size(44.dp).clip(RoundedCornerShape(14.dp)).clickable { scope.launch { drawer.open() } },
                        contentAlignment = Alignment.Center
                    ) { Icon(Icons.Rounded.Menu, "Menu", tint = TextMain) }
                    Spacer(Modifier.width(6.dp))
                    Text("Klipfy", fontWeight = FontWeight.Bold, fontSize = 17.sp, modifier = Modifier.weight(1f))
                    // Atalho para a fila quando tem coisa rodando
                    if (queue.activeCount > 0 && tab != 1) {
                        Row(
                            Modifier.clip(RoundedCornerShape(12.dp)).background(AccentSoft).border(1.dp, AccentLine, RoundedCornerShape(12.dp))
                                .clickable { tab = 1 }.padding(horizontal = 10.dp, vertical = 6.dp),
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Icon(Icons.Rounded.Layers, null, tint = AccentText, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("${queue.activeCount} na fila", fontSize = 12.sp, color = AccentText, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }
            }
        ) { padding ->
            Box(Modifier.fillMaxSize().padding(padding)) {
                AnimatedContent(targetState = tab, transitionSpec = { fadeIn() togetherWith fadeOut() }, label = "tabs") { t ->
                    when (t) {
                        0 -> DownloadScreen(snackbar = snackbar, onOpenQueue = { tab = 1 })
                        1 -> QueueScreen()
                        2 -> LibraryScreen(snackbar = snackbar, onOpenConvert = { tab = 3 })
                        3 -> ConvertScreen(snackbar = snackbar, onOpenQueue = { tab = 1 })
                        else -> SettingsScreen(snackbar = snackbar)
                    }
                }
            }
        }
    }
}

@Composable
private fun DrawerItem(t: Tab, selected: Boolean, badge: Int?, onClick: () -> Unit) {
    val shape = RoundedCornerShape(16.dp)
    Row(
        Modifier.fillMaxWidth().clip(shape)
            .background(if (selected) AccentSoft else Sidebar)
            .then(if (selected) Modifier.border(1.dp, AccentLine, shape) else Modifier)
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 11.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(
            Modifier.size(36.dp).clip(RoundedCornerShape(11.dp)).background(if (selected) Accent else Panel2),
            contentAlignment = Alignment.Center
        ) { Icon(t.icon, null, tint = if (selected) TextMain else Muted, modifier = Modifier.size(20.dp)) }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Text(t.label, fontWeight = FontWeight.SemiBold, fontSize = 15.sp, color = if (selected) TextMain else TextMain.copy(alpha = 0.85f))
            Text(t.sub, fontSize = 11.5.sp, color = Faint)
        }
        if (badge != null) {
            Box(Modifier.clip(RoundedCornerShape(10.dp)).background(Accent).padding(horizontal = 8.dp, vertical = 2.dp)) {
                Text("$badge", fontSize = 12.sp, fontWeight = FontWeight.Bold, color = TextMain)
            }
        }
    }
}
