package com.vexa.klipfy

import android.app.Application
import com.vexa.klipfy.core.Engine
import com.vexa.klipfy.core.MediaLibrary
import com.vexa.klipfy.core.Prefs
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * Roda uma vez quando o app abre (antes de qualquer tela).
 * Já começa a preparar o motor em segundo plano: na primeira vez ele descompacta o Python e o
 * FFmpeg, o que leva alguns segundos. Assim, quando você colar um link, ele já está pronto.
 */
class KlipfyApplication : Application() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    override fun onCreate() {
        super.onCreate()
        Prefs.init(this)
        MediaLibrary.init(this)
        scope.launch { Engine.start(this@KlipfyApplication) }
    }
}
