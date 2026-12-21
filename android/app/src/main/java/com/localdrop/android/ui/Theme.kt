package com.localdrop.android.ui

import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.localdrop.android.R

private data class LdPalette(
    val bg: Color,
    val surface: Color,
    val surfaceRaised: Color,
    val line: Color,
    val lineStrong: Color,
    val text: Color,
    val textSecondary: Color,
    val textMuted: Color,
    val accent: Color,
    val accentSoft: Color,
    val ink: Color,
    val ok: Color,
    val danger: Color,
    val dangerSoft: Color,
)

private val DarkPalette = LdPalette(
    bg = Color(0xFF0B0A09),
    surface = Color(0xFF141311),
    surfaceRaised = Color(0xFF1B1916),
    line = Color(0x17F4EFE6),
    lineStrong = Color(0x2AF4EFE6),
    text = Color(0xFFF4EFE6),
    textSecondary = Color(0xFFB8B0A4),
    textMuted = Color(0xFF877F74),
    accent = Color(0xFFF2A44A),
    accentSoft = Color(0x24F2A44A),
    ink = Color(0xFF17130D),
    ok = Color(0xFF77C99A),
    danger = Color(0xFFEF7B6D),
    dangerSoft = Color(0x1FEF7B6D),
)

private val LightPalette = LdPalette(
    bg = Color(0xFFF6F1E8),
    surface = Color(0xFFFFFDF8),
    surfaceRaised = Color(0xFFF0E9DE),
    line = Color(0x1F17130D),
    lineStrong = Color(0x3317130D),
    text = Color(0xFF1C1711),
    textSecondary = Color(0xFF5B5145),
    textMuted = Color(0xFF756B60),
    accent = Color(0xFFB7620B),
    accentSoft = Color(0x22B7620B),
    ink = Color(0xFFFFFFFF),
    ok = Color(0xFF2F7D57),
    danger = Color(0xFFB43B2E),
    dangerSoft = Color(0x1FB43B2E),
)

private val LdPaletteState = mutableStateOf(DarkPalette)

val LdBg: Color get() = LdPaletteState.value.bg
val LdSurface: Color get() = LdPaletteState.value.surface
val LdSurfaceRaised: Color get() = LdPaletteState.value.surfaceRaised
val LdLine: Color get() = LdPaletteState.value.line
val LdLineStrong: Color get() = LdPaletteState.value.lineStrong
val LdText: Color get() = LdPaletteState.value.text
val LdTextSecondary: Color get() = LdPaletteState.value.textSecondary
val LdTextMuted: Color get() = LdPaletteState.value.textMuted
val LdAccent: Color get() = LdPaletteState.value.accent
val LdAccentSoft: Color get() = LdPaletteState.value.accentSoft
val LdInk: Color get() = LdPaletteState.value.ink
val LdOk: Color get() = LdPaletteState.value.ok
val LdDanger: Color get() = LdPaletteState.value.danger
val LdDangerSoft: Color get() = LdPaletteState.value.dangerSoft

val PlexSans = FontFamily(
    Font(R.font.ibm_plex_sans, FontWeight.Normal),
    Font(R.font.ibm_plex_sans, FontWeight.Medium),
    Font(R.font.ibm_plex_sans, FontWeight.SemiBold),
)

val LdMono = FontFamily.Monospace

private val LdTypography = Typography(
    displaySmall = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.SemiBold,
        fontSize = 32.sp,
        lineHeight = 38.sp,
        letterSpacing = (-0.4).sp,
    ),
    headlineMedium = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.SemiBold,
        fontSize = 26.sp,
        lineHeight = 32.sp,
        letterSpacing = (-0.2).sp,
    ),
    titleLarge = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.SemiBold,
        fontSize = 22.sp,
        lineHeight = 28.sp,
    ),
    titleMedium = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Medium,
        fontSize = 17.sp,
        lineHeight = 24.sp,
    ),
    titleSmall = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Medium,
        fontSize = 15.sp,
        lineHeight = 20.sp,
    ),
    bodyLarge = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Normal,
        fontSize = 16.sp,
        lineHeight = 24.sp,
    ),
    bodyMedium = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Normal,
        fontSize = 14.sp,
        lineHeight = 20.sp,
    ),
    bodySmall = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Normal,
        fontSize = 12.sp,
        lineHeight = 16.sp,
    ),
    labelLarge = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Medium,
        fontSize = 14.sp,
        lineHeight = 20.sp,
    ),
    labelMedium = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Medium,
        fontSize = 12.sp,
        lineHeight = 16.sp,
    ),
    labelSmall = TextStyle(
        fontFamily = PlexSans,
        fontWeight = FontWeight.Medium,
        fontSize = 11.sp,
        lineHeight = 16.sp,
    ),
)

private val LdShapes = Shapes(
    extraSmall = RoundedCornerShape(8.dp),
    small = RoundedCornerShape(10.dp),
    medium = RoundedCornerShape(14.dp),
    large = RoundedCornerShape(18.dp),
    extraLarge = RoundedCornerShape(24.dp),
)

@Composable
fun LocalDropTheme(
    darkTheme: Boolean = true,
    content: @Composable () -> Unit,
) {
    val p = if (darkTheme) DarkPalette else LightPalette
    if (LdPaletteState.value != p) LdPaletteState.value = p
    val scheme = if (darkTheme) {
        darkColorScheme(
            primary = p.accent, onPrimary = p.ink, primaryContainer = p.accentSoft,
            onPrimaryContainer = p.accent, secondary = p.text, onSecondary = p.ink,
            secondaryContainer = p.surfaceRaised, onSecondaryContainer = p.text,
            tertiary = p.accent, onTertiary = p.ink,
            background = p.bg, onBackground = p.text, surface = p.bg, onSurface = p.text,
            surfaceVariant = p.surfaceRaised, onSurfaceVariant = p.textSecondary,
            outline = p.lineStrong, outlineVariant = p.line,
            error = p.danger, onError = p.ink, errorContainer = p.dangerSoft, onErrorContainer = p.danger,
            scrim = Color.Black, inverseSurface = p.text, inverseOnSurface = p.bg,
            inversePrimary = p.accent, surfaceTint = p.accent,
        )
    } else {
        lightColorScheme(
            primary = p.accent, onPrimary = p.ink, primaryContainer = p.accentSoft,
            onPrimaryContainer = p.accent, secondary = p.text, onSecondary = p.ink,
            secondaryContainer = p.surfaceRaised, onSecondaryContainer = p.text,
            tertiary = p.accent, onTertiary = p.ink,
            background = p.bg, onBackground = p.text, surface = p.bg, onSurface = p.text,
            surfaceVariant = p.surfaceRaised, onSurfaceVariant = p.textSecondary,
            outline = p.lineStrong, outlineVariant = p.line,
            error = p.danger, onError = p.ink, errorContainer = p.dangerSoft, onErrorContainer = p.danger,
            scrim = Color.Black, inverseSurface = p.text, inverseOnSurface = p.bg,
            inversePrimary = p.accent, surfaceTint = p.accent,
        )
    }
    MaterialTheme(
        colorScheme = scheme,
        typography = LdTypography,
        shapes = LdShapes,
        content = content,
    )
}
