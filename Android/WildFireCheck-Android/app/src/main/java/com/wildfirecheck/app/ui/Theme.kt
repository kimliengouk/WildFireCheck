package com.wildfirecheck.app.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color

/** WildFireCheck colors (same as the website). */
object Brand {
    val Ember = Color(0xFFEE5A2B)
    val EmberDark = Color(0xFFD4461A)
    val EmberSoft = Color(0xFFFDF0EA)
    val Night = Color(0xFF16181B)
    val Safe = Color(0xFF1D7A4C)
    val Warn = Color(0xFFB45F06)
    val Danger = Color(0xFFD32F2F)
    val Bg = Color(0xFFFAF7F3)
}

@Composable
fun WfcTheme(content: @Composable () -> Unit) {
    val colors = if (isSystemInDarkTheme()) {
        darkColorScheme(primary = Brand.Ember, secondary = Brand.Ember, tertiary = Brand.Safe)
    } else {
        lightColorScheme(
            primary = Brand.Ember,
            onPrimary = Color.White,
            secondary = Brand.EmberDark,
            tertiary = Brand.Safe,
            background = Brand.Bg,
            surface = Color.White,
            surfaceVariant = Color(0xFFF2EDE7),
        )
    }
    MaterialTheme(colorScheme = colors, content = content)
}
