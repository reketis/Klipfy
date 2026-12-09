package com.vexa.klipfy

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import com.vexa.klipfy.core.Links
import com.vexa.klipfy.ui.KlipfyRoot
import com.vexa.klipfy.ui.theme.KlipfyTheme
import kotlinx.coroutines.flow.MutableStateFlow

/**
 * A única Activity do app. Ela também recebe o "Compartilhar -> Klipfy" de outros apps
 * (YouTube, TikTok, Instagram, navegador...) e entrega os links para a tela Baixar.
 */
class MainActivity : ComponentActivity() {

    companion object {
        /** Links que chegaram por "Compartilhar". A tela Baixar consome e limpa. */
        val incomingLinks = MutableStateFlow<List<String>>(emptyList())
        /** Pedido para abrir a aba Fila (ao tocar na notificação). */
        val openQueue = MutableStateFlow(false)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        // Barras do sistema escuras e transparentes: o app desenha por baixo delas.
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT)
        )
        handle(intent)
        setContent {
            KlipfyTheme {
                KlipfyRoot()
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    private fun handle(intent: Intent?) {
        if (intent == null) return
        if (intent.getBooleanExtra("openQueue", false)) openQueue.value = true
        if (intent.action == Intent.ACTION_SEND && intent.type == "text/plain") {
            val text = intent.getStringExtra(Intent.EXTRA_TEXT) ?: return
            val links = Links.extractFromShared(text)
            if (links.isNotEmpty()) incomingLinks.value += links
        }
    }
}
