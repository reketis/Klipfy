package com.vexa.klipfy.ui.library

import android.app.Activity
import android.content.pm.ActivityInfo
import android.view.WindowManager
import androidx.activity.compose.BackHandler
import androidx.annotation.OptIn
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Forward10
import androidx.compose.material.icons.rounded.MusicNote
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Replay
import androidx.compose.material.icons.rounded.Replay10
import androidx.compose.material.icons.rounded.SkipNext
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.ui.AspectRatioFrameLayout
import androidx.media3.ui.PlayerView
import com.vexa.klipfy.core.MediaLibrary
import com.vexa.klipfy.ui.theme.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

// =====================================================================================
// LocalPlayer.kt — O PLAYER DA BIBLIOTECA (ExoPlayer, o mesmo motor do app Hub)
// =====================================================================================
// Abre em tela cheia, deitado, e continua de onde você parou. Guarda a posição a cada 5 s.
// Gestos: 1 toque mostra/esconde os controles • 2 toques nas laterais pulam 10 s.
// No fim, conta 5 s e passa para o próximo episódio da pasta.
// =====================================================================================

@Composable
fun LocalPlayer(key: String, fromStart: Boolean, onClose: () -> Unit) {
    // key(...): ao ir para o próximo episódio, o player é recriado do zero.
    key(key) { PlayerContent(key, fromStart, onClose) }
}

@OptIn(UnstableApi::class)
@Composable
private fun PlayerContent(key: String, fromStart: Boolean, onClose: () -> Unit) {
    val item = remember(key) { MediaLibrary.item(key) }
    if (item == null) { LaunchedEffect(Unit) { onClose() }; return }

    val context = LocalContext.current
    val activity = context as? Activity
    val exo = remember { ExoPlayer.Builder(context).build() }
    val next = remember(key) { MediaLibrary.next(key) }

    var pos by remember { mutableDoubleStateOf(0.0) }
    var dur by remember { mutableDoubleStateOf(item.duration) }
    var playing by remember { mutableStateOf(false) }
    var loading by remember { mutableStateOf(true) }
    var ended by remember { mutableStateOf(false) }
    var controls by remember { mutableStateOf(true) }
    var touched by remember { mutableLongStateOf(System.currentTimeMillis()) }
    var dragging by remember { mutableStateOf(false) }
    var dragValue by remember { mutableFloatStateOf(0f) }
    var message by remember { mutableStateOf<String?>(null) }
    var upNext by remember { mutableStateOf(false) }
    var countdown by remember { mutableIntStateOf(5) }
    var bump by remember { mutableStateOf<String?>(null) }

    fun curPos() = exo.currentPosition / 1000.0
    fun curDur(): Double { val d = exo.duration; return if (d > 0) d / 1000.0 else item.duration }
    fun save(p: Double = curPos(), d: Double = curDur()) {
        if (d <= 0) return
        CoroutineScope(Dispatchers.Main).launch { MediaLibrary.savePosition(key, p, d) }
    }
    fun show() { controls = true; touched = System.currentTimeMillis() }
    fun seekTo(t: Double) {
        val d = curDur()
        ended = false; upNext = false
        exo.seekTo((t.coerceIn(0.0, if (d > 1) d - 1 else t) * 1000).toLong())
    }
    fun seekBy(s: Int) { seekTo(curPos() + s); bump = if (s > 0) "+$s s" else "−${-s} s"; show() }
    fun togglePlay() {
        if (ended) { seekTo(0.0); exo.play(); return }
        if (exo.isPlaying) exo.pause() else exo.play()
        show()
    }
    fun close() { save(); onClose() }
    fun goNext() {
        val n = next ?: return
        save()
        LibraryUi.play(n, fromStart = false)
    }

    BackHandler { close() }

    // ---------- começar (de onde parou) ----------
    LaunchedEffect(Unit) {
        val start = if (!fromStart && item.inProgress && item.position < item.duration - 3) item.position else 0.0
        exo.setMediaItem(MediaItem.fromUri(item.uri), (start * 1000).toLong())
        exo.prepare(); exo.play()
    }

    // ---------- eventos do player ----------
    DisposableEffect(exo) {
        val listener = object : Player.Listener {
            override fun onPlayerError(error: PlaybackException) {
                loading = false
                message = "O celular não consegue tocar este arquivo. Tente mandar para o Converter (MP4)."
            }
            override fun onPlaybackStateChanged(state: Int) {
                loading = state == Player.STATE_BUFFERING
                if (state == Player.STATE_READY) { message = null; dur = curDur() }
                if (state == Player.STATE_ENDED && !ended) {
                    ended = true
                    val d = curDur()
                    save(d, d)   // terminou = assistido
                    if (next != null) { countdown = 5; upNext = true } else show()
                }
            }
            override fun onIsPlayingChanged(isPlaying: Boolean) { playing = isPlaying; if (!isPlaying) { show(); if (!ended) save() } }
        }
        exo.addListener(listener)
        onDispose {
            if (!ended) save()
            exo.removeListener(listener)
            exo.release()
        }
    }

    // ---------- tela cheia, deitado e sem apagar a tela ----------
    DisposableEffect(Unit) {
        val window = activity?.window
        val prev = activity?.requestedOrientation
        if (!item.isAudio) activity?.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
        val ctrl = window?.let { WindowCompat.getInsetsController(it, it.decorView) }
        ctrl?.hide(WindowInsetsCompat.Type.systemBars())
        ctrl?.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
        window?.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        onDispose {
            ctrl?.show(WindowInsetsCompat.Type.systemBars())
            window?.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
            if (prev != null) activity?.requestedOrientation = prev
        }
    }

    // ---------- relógio da tela (4x por segundo) ----------
    LaunchedEffect(Unit) {
        var lastSave = System.currentTimeMillis()
        while (true) {
            if (!dragging) pos = if (ended) curDur() else curPos()
            dur = curDur()
            val now = System.currentTimeMillis()
            if (exo.isPlaying && now - lastSave > 5000) { lastSave = now; save() }
            if (controls && exo.isPlaying && !dragging && now - touched > 3500) controls = false
            delay(250)
        }
    }
    LaunchedEffect(upNext) {
        while (upNext && countdown > 0) { delay(1000); if (upNext) countdown-- }
        if (upNext && countdown == 0) goNext()
    }
    LaunchedEffect(bump) { if (bump != null) { delay(650); bump = null } }

    // ================================================================== tela
    Box(
        Modifier.fillMaxSize().background(Color.Black)
            .pointerInput(Unit) {
                detectTapGestures(
                    onTap = { if (controls) controls = false else show() },
                    onDoubleTap = { o ->
                        when {
                            o.x < size.width / 3f -> seekBy(-10)
                            o.x > size.width * 2 / 3f -> seekBy(10)
                            else -> togglePlay()
                        }
                    }
                )
            }
    ) {
        AndroidView(
            factory = { ctx ->
                PlayerView(ctx).apply {
                    useController = false
                    player = exo
                    resizeMode = AspectRatioFrameLayout.RESIZE_MODE_FIT
                    setShutterBackgroundColor(android.graphics.Color.BLACK)
                }
            },
            modifier = Modifier.fillMaxSize()
        )

        // Música: mostra a capa (ou um ícone)
        if (item.isAudio) {
            Box(Modifier.align(Alignment.Center).size(240.dp).clip(RoundedCornerShape(20.dp)).background(Panel2), contentAlignment = Alignment.Center) {
                Icon(Icons.Rounded.MusicNote, null, tint = Line3, modifier = Modifier.size(90.dp))
                ThumbImage(item, Modifier.fillMaxSize())
            }
        }

        if (loading && !ended) CircularProgressIndicator(color = Color.White, modifier = Modifier.align(Alignment.Center).size(52.dp))

        message?.let {
            Text(it, color = Color.White, fontSize = 14.sp, modifier = Modifier.align(Alignment.Center).padding(30.dp)
                .clip(RoundedCornerShape(10.dp)).background(Color(0xBF000000)).padding(horizontal = 16.dp, vertical = 10.dp))
        }
        bump?.let {
            Text(it, color = Color.White, fontWeight = FontWeight.Bold, fontSize = 16.sp,
                modifier = Modifier.align(if (it.startsWith("+")) Alignment.CenterEnd else Alignment.CenterStart).padding(horizontal = 50.dp)
                    .clip(RoundedCornerShape(50)).background(Color(0x8C000000)).padding(horizontal = 20.dp, vertical = 12.dp))
        }

        // ---------- controles ----------
        AnimatedVisibility(controls, enter = fadeIn(), exit = fadeOut(), modifier = Modifier.fillMaxSize()) {
            Box(Modifier.fillMaxSize()) {
                Row(
                    Modifier.fillMaxWidth().align(Alignment.TopCenter)
                        .background(Brush.verticalGradient(listOf(Color(0xCC000000), Color.Transparent)))
                        .safeDrawingPadding().padding(horizontal = 8.dp, vertical = 6.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    RoundIcon(Icons.AutoMirrored.Rounded.ArrowBack, 44) { close() }
                    Column(Modifier.padding(start = 6.dp)) {
                        Text(item.title, color = Color.White, fontWeight = FontWeight.Bold, fontSize = 16.sp, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        val folder = item.relPath.trimEnd('/').substringAfterLast('/')
                        Text(listOf(folder, item.platform).filter { it.isNotEmpty() }.distinct().joinToString(" • "), color = Color(0xFFCBD5E1), fontSize = 12.sp)
                    }
                }
                Row(Modifier.align(Alignment.Center), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(36.dp)) {
                    RoundIcon(Icons.Rounded.Replay10, 56) { seekBy(-10) }
                    RoundIcon(if (ended) Icons.Rounded.Replay else if (playing) Icons.Rounded.Pause else Icons.Rounded.PlayArrow, 76, bg = Color(0x33FFFFFF)) { togglePlay() }
                    RoundIcon(Icons.Rounded.Forward10, 56) { seekBy(10) }
                }
                Column(
                    Modifier.fillMaxWidth().align(Alignment.BottomCenter)
                        .background(Brush.verticalGradient(listOf(Color.Transparent, Color(0xE6000000))))
                        .safeDrawingPadding().padding(horizontal = 16.dp, vertical = 6.dp)
                ) {
                    val f = if (dur > 0) (pos / dur).toFloat().coerceIn(0f, 1f) else 0f
                    Slider(
                        value = if (dragging) dragValue else f,
                        onValueChange = { dragging = true; dragValue = it; show() },
                        onValueChangeFinished = { seekTo(dragValue * dur); dragging = false },
                        colors = SliderDefaults.colors(thumbColor = Color.White, activeTrackColor = AccentLine, inactiveTrackColor = Color(0x40FFFFFF)),
                        modifier = Modifier.fillMaxWidth().height(28.dp)
                    )
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text("${fmtTime(if (dragging) dragValue * dur else pos)} / ${fmtTime(dur)}", color = Color.White, fontSize = 13.sp)
                        Spacer(Modifier.weight(1f))
                        if (next != null) {
                            Row(
                                Modifier.clip(RoundedCornerShape(50)).clickable { goNext() }.background(Color(0x33FFFFFF))
                                    .padding(horizontal = 14.dp, vertical = 7.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Icon(Icons.Rounded.SkipNext, null, tint = Color.White, modifier = Modifier.size(18.dp))
                                Spacer(Modifier.width(6.dp))
                                Text("Próximo", color = Color.White, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                            }
                        }
                    }
                }
            }
        }

        // ---------- próximo episódio ----------
        if (upNext && next != null) {
            Column(
                Modifier.align(Alignment.BottomEnd).safeDrawingPadding().padding(20.dp).widthIn(max = 340.dp)
                    .clip(RoundedCornerShape(16.dp)).background(Color(0xF214171D)).padding(16.dp)
            ) {
                Text("Próximo em $countdown", color = Muted, fontSize = 12.5.sp)
                Text(next.title, color = TextMain, fontWeight = FontWeight.Bold, maxLines = 2, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(vertical = 6.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    PillButton("Assistir agora", Icons.Rounded.SkipNext, filled = true) { upNext = false; goNext() }
                    PillButton("Cancelar", Icons.Rounded.Close, filled = false) { upNext = false; show() }
                }
            }
        }
    }
}

@Composable
private fun RoundIcon(icon: ImageVector, size: Int, bg: Color = Color.Transparent, onClick: () -> Unit) {
    Box(
        Modifier.size(size.dp).clip(CircleShape).background(bg).clickable(onClick = onClick),
        contentAlignment = Alignment.Center
    ) { Icon(icon, null, tint = Color.White, modifier = Modifier.size((size * 0.55f).dp)) }
}
