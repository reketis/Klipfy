package com.vexa.klipfy.service

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.vexa.klipfy.MainActivity
import com.vexa.klipfy.R
import com.vexa.klipfy.core.JobQueue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

/**
 * Serviço "em primeiro plano": enquanto a fila roda, o Android não fecha o Klipfy, mesmo minimizado.
 * Em troca, ele mostra uma notificação com o progresso. Quando a fila termina, ele se desliga sozinho.
 */
class QueueService : Service() {

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val channelId = "fila"
    private val notifId = 42
    private var watching = false   // o "observador" da fila só é ligado uma vez

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        val nm = getSystemService(NotificationManager::class.java)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            nm.createNotificationChannel(NotificationChannel(channelId, "Downloads e conversões", NotificationManager.IMPORTANCE_LOW))
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        ServiceCompat.startForeground(
            this, notifId, build("Klipfy", "Preparando a fila…", -1),
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC else 0
        )
        if (watching) return START_NOT_STICKY
        watching = true
        scope.launch {
            JobQueue.state.collectLatest { s ->
                val running = s.items.firstOrNull { it.status == JobQueue.Status.Running }
                val done = s.items.count { it.isFinished }
                val total = s.items.size
                if (!s.running && s.activeCount == 0) {
                    // Fila acabou: desliga o serviço (a notificação some).
                    ServiceCompat.stopForeground(this@QueueService, ServiceCompat.STOP_FOREGROUND_REMOVE)
                    stopSelf()
                    return@collectLatest
                }
                val title = when {
                    s.pauseText != null -> "Pausa anti-bloqueio"
                    running != null -> running.title
                    else -> "Klipfy"
                }
                val text = s.pauseText ?: "$done de $total • ${running?.statusText ?: "na fila"}"
                val p = running?.progress?.toInt() ?: -1
                getSystemService(NotificationManager::class.java).notify(notifId, build(title, text, p))
            }
        }
        return START_NOT_STICKY
    }

    private fun build(title: String, text: String, progress: Int) =
        NotificationCompat.Builder(this, channelId)
            .setSmallIcon(R.drawable.ic_stat_klipfy)
            .setContentTitle(title)
            .setContentText(text)
            .setOnlyAlertOnce(true)
            .setOngoing(true)
            .setProgress(100, progress.coerceAtLeast(0), progress < 0)
            .setContentIntent(
                PendingIntent.getActivity(
                    this, 0, Intent(this, MainActivity::class.java).putExtra("openQueue", true),
                    PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
                )
            )
            .build()

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }
}
