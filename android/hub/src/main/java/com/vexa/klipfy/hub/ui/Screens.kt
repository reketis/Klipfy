package com.vexa.klipfy.hub.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.CloudOff
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Videocam
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.vexa.klipfy.hub.data.Hub
import com.vexa.klipfy.hub.data.Item
import com.vexa.klipfy.hub.data.Node
import com.vexa.klipfy.hub.ui.theme.*
import kotlinx.coroutines.launch
import java.text.Normalizer

// =====================================================================================
// Telas: Início, Pasta (com a lista de episódios) e Busca.
// =====================================================================================

fun play(it: Item, fromStart: Boolean = false) = Nav.go(Screen.Player(it.id, fromStart))

@Composable
private fun LoadingOrOffline() {
    val scope = rememberCoroutineScope()
    Column(Modifier.fillMaxSize().padding(30.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
        if (Hub.offline) {
            Icon(Icons.Rounded.CloudOff, null, tint = Line3, modifier = Modifier.padding(bottom = 12.dp).width(56.dp).height(56.dp))
            Text("Não achei o Klipfy do PC", fontWeight = FontWeight.Bold, fontSize = 18.sp, color = TextMain)
            Text("Confira se o PC está ligado, se o Hub está ligado no Klipfy e se você está no mesmo Wi-Fi.",
                color = Muted, textAlign = TextAlign.Center, modifier = Modifier.padding(top = 6.dp, bottom = 18.dp))
            BigButton("Tentar de novo", white = false) { scope.launch { Hub.load() } }
        } else CircularProgressIndicator(color = AccentLine)
    }
}

// ================================================================== Início
@Composable
fun HomeScreen() {
    val lib = Hub.library ?: return LoadingOrOffline()
    val w = cardWidth()
    // Volta para o app: atualiza o "continuar assistindo".
    LaunchedEffect(Unit) { Hub.load() }

    if (lib.roots.isEmpty()) {
        Column(Modifier.fillMaxSize().padding(30.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.Center) {
            Text("A biblioteca está vazia", fontWeight = FontWeight.Bold, fontSize = 18.sp, color = TextMain)
            Text("Baixe vídeos ou adicione pastas na Biblioteca do Klipfy, no PC.", color = Muted, textAlign = TextAlign.Center, modifier = Modifier.padding(top = 6.dp))
        }
        return
    }
    val resume = lib.resume.mapNotNull { lib.items[it] }
    val recent = lib.recent.mapNotNull { lib.items[it] }
    val star = resume.firstOrNull() ?: recent.firstOrNull { it.thumb && it.online } ?: recent.firstOrNull()

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 40.dp)) {
        if (star != null) item(key = "hero") {
            val isResume = resume.firstOrNull() == star
            Hero(star.id.takeIf { star.thumb }, if (isResume) "Continue assistindo" else "Adicionado recentemente", star.title,
                listOf(star.folder, if (star.duration > 0) fmt(star.duration) else "").filter { it.isNotEmpty() }.joinToString(" • ")) {
                BigButton(if (isResume) "Continuar de ${fmt(star.position)}" else "Assistir") { play(star) }
                lib.owner[star.id]?.let { key -> BigButton("Abrir pasta", Icons.Rounded.Folder, white = false) { Nav.go(Screen.Folder(key)) } }
            }
        }
        rowSection("Continuar assistindo", resume.size) { items(resume, key = { "c" + it.id }) { ItemCard(it, true, w) { play(it) } } }
        rowSection("Suas pastas", lib.roots.size) { items(lib.roots, key = { "p" + it.key }) { FolderCard(it, w) { Nav.go(Screen.Folder(it.key)) } } }
        // Uma fileira por coleção (como as séries na Netflix)
        for (r in lib.roots) {
            val files = r.files.take(24).mapNotNull { lib.items[it] }
            rowSection(r.name, r.children.size + files.size, more = { Nav.go(Screen.Folder(r.key)) }, id = "col_" + r.key) {
                items(r.children, key = { r.key + "/f/" + it.key }) { FolderCard(it, w) { Nav.go(Screen.Folder(it.key)) } }
                items(files, key = { r.key + "/i/" + it.id }) { ItemCard(it, false, w) { play(it) } }
            }
        }
        rowSection("Adicionados recentemente", recent.size) { items(recent, key = { "r" + it.id }) { ItemCard(it, true, w) { play(it) } } }
    }
}

// ================================================================== Pasta
@OptIn(ExperimentalLayoutApi::class)
@Composable
fun FolderScreen(key: String) {
    val lib = Hub.library ?: return LoadingOrOffline()
    val n = lib.nodes[key] ?: run { LaunchedEffect(Unit) { Nav.back() }; return }
    val w = cardWidth()

    // Caminho: Início › Coleção › Pasta
    val chain = remember(key, lib) { generateSequence(n) { x -> x.parent?.let { lib.nodes[it] } }.toList().reversed() }
    val next = remember(key, lib) { lib.nextIn(n) }
    val verb = if (n.videos == 0 && n.audios > 0) "Ouvir" else "Assistir"
    val files = n.files.mapNotNull { lib.items[it] }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 40.dp)) {
        item(key = "crumbs") {
            Row(Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 10.dp), verticalAlignment = Alignment.CenterVertically) {
                Text("Início", fontSize = 13.sp, color = Muted, modifier = Modifier.tvClickable(RoundedCornerShape(6.dp)) { Nav.home() }.padding(4.dp))
                chain.forEachIndexed { i, c ->
                    Text("›", fontSize = 13.sp, color = Faint, modifier = Modifier.padding(horizontal = 4.dp))
                    if (i == chain.lastIndex) Text(c.name, fontSize = 13.sp, color = TextMain, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    else Text(c.name, fontSize = 13.sp, color = Muted, maxLines = 1,
                        modifier = Modifier.tvClickable(RoundedCornerShape(6.dp)) { Nav.go(Screen.Folder(c.key)) }.padding(4.dp))
                }
            }
        }
        item(key = "hero") {
            Hero(n.cover, if (n.parent == null) "Coleção" else "Pasta", n.name, if (n.offline) "Disco desconectado • ${n.info}" else n.info) {
                if (next != null) BigButton(
                    when {
                        next.inProgress -> "Continuar: ${next.title}"
                        files.firstOrNull() == next || files.isEmpty() && n.children.firstOrNull()?.files?.firstOrNull() == next.id -> verb
                        else -> "$verb: ${next.title}"
                    }
                ) { play(next) }
            }
        }
        if (n.children.isNotEmpty()) {
            item(key = "sub_t") { SectionTitle(if (n.children.size == 1) "1 pasta" else "${n.children.size} pastas") }
            item(key = "sub") {
                FlowRow(Modifier.padding(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                    n.children.forEach { c -> FolderCard(c, w) { Nav.go(Screen.Folder(c.key)) } }
                }
            }
        }
        if (files.isNotEmpty()) {
            item(key = "eps_t") { SectionTitle(if (n.children.isNotEmpty()) "Soltos nesta pasta" else if (files.all { it.isAudio }) "Músicas" else "Episódios") }
            itemsIndexed(files, key = { _, it -> "e" + it.id }) { i, it -> EpisodeRow(i + 1, it) }
        }
    }
}

/** Uma linha da lista de episódios: número, miniatura, título, duração e progresso. */
@Composable
fun EpisodeRow(num: Int, it: Item) {
    Row(
        Modifier.fillMaxWidth().padding(horizontal = 12.dp).tvClickable { play(it) }.padding(horizontal = 6.dp, vertical = 8.dp),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text("$num", fontSize = 18.sp, color = Muted, textAlign = TextAlign.Center, modifier = Modifier.width(30.dp))
        Spacer(Modifier.width(8.dp))
        Box(Modifier.width(132.dp)) {
            Thumb(it.id, it.thumb, if (it.isAudio) Icons.Rounded.MusicNote else Icons.Rounded.Videocam, Modifier.fillMaxWidth()) {
                if (it.inProgress) ProgressLine(it.progress, Modifier.align(Alignment.BottomCenter))
                if (it.watched) Badge("✓", Modifier.align(Alignment.TopEnd), bg = GreenStrong)
            }
        }
        Spacer(Modifier.width(14.dp))
        Column(Modifier.weight(1f)) {
            Text(it.title, fontWeight = FontWeight.SemiBold, fontSize = 14.5.sp, color = if (it.online) TextMain else Faint, maxLines = 2, overflow = TextOverflow.Ellipsis)
            val meta = listOfNotNull(
                if (it.duration > 0) fmt(it.duration) else null,
                if (it.height > 0) (if (it.height >= 2160) "4K" else "${it.height}p") else null,
                fmtSize(it.size).takeIf { s -> s.isNotEmpty() },
                if (it.watched) "assistido" else null,
                if (!it.online) "disco desconectado" else null
            ).joinToString(" • ")
            Text(meta, fontSize = 12.sp, color = Muted, modifier = Modifier.padding(top = 3.dp))
        }
    }
}

// ================================================================== Busca
private fun norm(s: String) = Normalizer.normalize(s, Normalizer.Form.NFD).replace(Regex("\\p{Mn}+"), "").lowercase()

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SearchScreen() {
    val lib = Hub.library ?: return LoadingOrOffline()
    var q by rememberSaveable { mutableStateOf("") }
    val focus = remember { FocusRequester() }
    LaunchedEffect(Unit) { runCatching { focus.requestFocus() } }
    val w = cardWidth()
    val nq = norm(q.trim())
    val folders = remember(nq, lib) { if (nq.isEmpty()) emptyList() else lib.nodes.values.filter { norm(it.name).contains(nq) }.take(30) }
    val items = remember(nq, lib) {
        if (nq.isEmpty()) emptyList() else lib.items.values.filter { norm(it.title).contains(nq) || norm(it.folder).contains(nq) }.take(300)
    }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(bottom = 40.dp)) {
        item {
            OutlinedTextField(
                value = q, onValueChange = { q = it }, singleLine = true,
                placeholder = { Text("Buscar vídeos e pastas", color = Faint) },
                leadingIcon = { Icon(Icons.Rounded.Search, null, tint = Faint) },
                shape = RoundedCornerShape(50),
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = AccentLine, unfocusedBorderColor = Line2,
                    focusedContainerColor = Panel2, unfocusedContainerColor = Panel2, cursorColor = AccentLine
                ),
                modifier = Modifier.fillMaxWidth().padding(horizontal = 18.dp, vertical = 12.dp).focusRequester(focus)
            )
        }
        if (nq.isNotEmpty() && folders.isEmpty() && items.isEmpty()) item {
            Text("Nada encontrado para \"$q\".", color = Muted, textAlign = TextAlign.Center, modifier = Modifier.fillMaxWidth().padding(40.dp))
        }
        if (folders.isNotEmpty()) {
            item { SectionTitle("Pastas") }
            item {
                FlowRow(Modifier.padding(horizontal = 18.dp), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                    folders.forEach { c -> FolderCard(c, w) { Nav.go(Screen.Folder(c.key)) } }
                }
            }
        }
        if (items.isNotEmpty()) {
            item { SectionTitle("Vídeos e músicas (${items.size})") }
            item {
                FlowRow(Modifier.padding(horizontal = 18.dp).navigationBarsPadding(), horizontalArrangement = Arrangement.spacedBy(12.dp), verticalArrangement = Arrangement.spacedBy(14.dp)) {
                    items.forEach { it -> ItemCard(it, true, w) { play(it) } }
                }
            }
        }
    }
}
