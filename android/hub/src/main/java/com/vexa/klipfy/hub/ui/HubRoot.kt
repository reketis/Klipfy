package com.vexa.klipfy.hub.ui

import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.hub.data.Hub
import com.vexa.klipfy.hub.ui.theme.*

// =====================================================================================
// A "casca" do Hub: decide se mostra a tela de conectar ou o app, e guarda a pilha de telas
// (Início -> Pasta -> Subpasta -> Player). O botão voltar do celular/controle desempilha.
// =====================================================================================

sealed interface Screen {
    data object Home : Screen
    data class Folder(val key: String) : Screen
    data object Search : Screen
    data class Player(val id: String, val fromStart: Boolean = false) : Screen
    data object Settings : Screen
}

object Nav {
    val stack = mutableStateListOf<Screen>(Screen.Home)
    val current get() = stack.last()
    fun go(s: Screen) { stack += s }
    /** Troca a tela de cima (usado no "próximo episódio": voltar não passa pelo episódio anterior). */
    fun replace(s: Screen) { stack[stack.lastIndex] = s }
    fun back(): Boolean { if (stack.size <= 1) return false; stack.removeAt(stack.lastIndex); return true }
    fun home() { stack.clear(); stack += Screen.Home }
}

@Composable
fun HubRoot() {
    if (Hub.base == null || Nav.current == Screen.Settings) {
        ConnectScreen()
        return
    }

    LaunchedEffect(Hub.base) { Hub.load() }
    BackHandler(enabled = Nav.stack.size > 1) { Nav.back() }

    val screen = Nav.current
    if (screen is Screen.Player) {
        PlayerScreen(screen.id, screen.fromStart)
        return
    }

    Column(Modifier.fillMaxSize().background(Bg)) {
        TopBar()
        Box(Modifier.weight(1f)) {
            AnimatedContent(targetState = screen, transitionSpec = { fadeIn() togetherWith fadeOut() }, label = "nav") { s ->
                when (s) {
                    is Screen.Folder -> FolderScreen(s.key)
                    Screen.Search -> SearchScreen()
                    else -> HomeScreen()
                }
            }
        }
    }
}

@Composable
private fun TopBar() {
    Row(
        Modifier.fillMaxWidth().background(Color(0xF50B0D10)).statusBarsPadding().padding(horizontal = 14.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Row(Modifier.tvClickable(RoundedCornerShape(10.dp)) { Nav.home() }, verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(34.dp).clip(RoundedCornerShape(10.dp)).background(Accent), contentAlignment = Alignment.Center) {
                Icon(Icons.Rounded.PlayArrow, null, tint = Color.White, modifier = Modifier.size(22.dp))
            }
            Spacer(Modifier.width(10.dp))
            Text("Klipfy ", fontWeight = FontWeight.SemiBold, fontSize = 18.sp, color = TextMain)
            Text("Hub", fontWeight = FontWeight.Bold, fontSize = 18.sp, color = AccentText)
        }
        Spacer(Modifier.weight(1f))
        // PC conectado (bolinha verde) ou desconectado (vermelha)
        Row(
            Modifier.clip(RoundedCornerShape(50)).background(Panel2).padding(horizontal = 10.dp, vertical = 5.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Box(Modifier.size(7.dp).clip(CircleShape).background(if (Hub.offline) Red else Green))
            Spacer(Modifier.width(6.dp))
            Text(if (Hub.offline) "PC desconectado" else Hub.pcName, fontSize = 11.5.sp, color = Muted, maxLines = 1)
        }
        Spacer(Modifier.width(4.dp))
        Box(Modifier.size(42.dp).tvClickable(RoundedCornerShape(21.dp)) { if (Nav.current != Screen.Search) Nav.go(Screen.Search) }, contentAlignment = Alignment.Center) {
            Icon(Icons.Rounded.Search, "Buscar", tint = TextMain)
        }
        Box(Modifier.size(42.dp).tvClickable(RoundedCornerShape(21.dp)) { Nav.go(Screen.Settings) }, contentAlignment = Alignment.Center) {
            Icon(Icons.Rounded.Settings, "Trocar de PC", tint = Muted)
        }
    }
}
