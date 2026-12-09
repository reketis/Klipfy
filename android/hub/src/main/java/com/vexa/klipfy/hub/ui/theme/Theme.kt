package com.vexa.klipfy.hub.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable

// O Klipfy é sempre escuro (igual ao do PC), com o azul oceano como cor principal.
private val KlipfyColors = darkColorScheme(
    primary = Accent,
    onPrimary = TextMain,
    primaryContainer = AccentSoft,
    onPrimaryContainer = AccentText,
    secondary = AccentLine,
    onSecondary = TextMain,
    background = Bg,
    onBackground = TextMain,
    surface = Bg,
    onSurface = TextMain,
    surfaceVariant = Panel2,
    onSurfaceVariant = Muted,
    surfaceContainer = Sidebar,
    surfaceContainerLow = Panel,
    surfaceContainerHigh = Panel2,
    surfaceContainerHighest = Panel3,
    outline = Line2,
    outlineVariant = Line,
    error = Red,
    onError = TextMain
)

@Composable
fun HubTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = KlipfyColors, typography = Typography, content = content)
}
