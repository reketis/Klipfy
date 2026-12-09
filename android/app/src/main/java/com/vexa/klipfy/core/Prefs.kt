package com.vexa.klipfy.core

import android.content.Context
import android.content.SharedPreferences
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/**
 * Preferências salvas entre uma abertura e outra (o "Settings" do Klipfy do PC).
 * SharedPreferences = um arquivinho chave/valor que o Android guarda para o app.
 */
object Prefs {
    private lateinit var sp: SharedPreferences

    fun init(context: Context) {
        sp = context.getSharedPreferences("klipfy", Context.MODE_PRIVATE)
    }

    /** Onde salvar: "gallery" (Filmes/Música, aparece na Galeria) ou "downloads" (pasta Download). */
    var saveTo: String
        get() = sp.getString("saveTo", "gallery") ?: "gallery"
        set(v) = sp.edit().putString("saveTo", v).apply()

    /** Última escolha da tela Baixar ("video" / "audio"), para abrir já do seu jeito. */
    var lastKind: String
        get() = sp.getString("lastKind", "") ?: ""
        set(v) = sp.edit().putString("lastKind", v).apply()

    private val today: String get() = SimpleDateFormat("yyyy-MM-dd", Locale.US).format(Date())

    /** O yt-dlp já foi atualizado hoje? (atualiza no máximo uma vez por dia) */
    val updatedToday: Boolean get() = sp.getString("lastUpdate", "") == today
    fun markUpdatedToday() = sp.edit().putString("lastUpdate", today).apply()
}
