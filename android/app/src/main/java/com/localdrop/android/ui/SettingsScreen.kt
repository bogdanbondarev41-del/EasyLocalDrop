package com.localdrop.android.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ArrowBack
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.RadioButton
import androidx.compose.material3.RadioButtonDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.localdrop.android.BuildConfig
import com.localdrop.android.data.CompressionMode
import com.localdrop.android.data.ThemeMode
import kotlin.math.roundToInt

@Composable
fun SettingsScreen(
    state: AppUiState,
    viewModel: LocalDropViewModel,
    onBack: () -> Unit,
) {
    BackHandler(onBack = onBack)
    var confirmDisconnect by rememberSaveable { mutableStateOf(false) }
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(LdBg)
            .windowInsetsPadding(WindowInsets.safeDrawing)
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp),
    ) {
        Spacer(Modifier.height(12.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            CircleIconButton(
                icon = Icons.Outlined.ArrowBack,
                contentDescription = "Назад",
                onClick = onBack,
                size = 40.dp,
            )
            Spacer(Modifier.width(12.dp))
            Text("Настройки", style = MaterialTheme.typography.headlineMedium, color = LdText)
        }
        Spacer(Modifier.height(20.dp))

        Text("Оформление", style = MaterialTheme.typography.titleSmall, color = LdTextSecondary)
        Spacer(Modifier.height(8.dp))
        SettingsCard {
            ThemeMode.entries.forEachIndexed { index, mode ->
                if (index > 0) Hairline()
                RadioRow(
                    title = mode.label,
                    subtitle = when (mode) {
                        ThemeMode.DARK -> "Тёплый тёмный интерфейс"
                        ThemeMode.LIGHT -> "Светлый фон и тёмный текст"
                        ThemeMode.SYSTEM -> "Следовать теме телефона"
                    },
                    selected = state.themeMode == mode,
                    onClick = { viewModel.setThemeMode(mode) },
                )
            }
        }
        Spacer(Modifier.height(20.dp))

        Text("Сжатие фото", style = MaterialTheme.typography.titleSmall, color = LdTextSecondary)
        Spacer(Modifier.height(8.dp))
        SettingsCard {
            CompressionMode.entries.forEachIndexed { index, mode ->
                if (index > 0) Hairline()
                RadioRow(
                    title = mode.label,
                    subtitle = when (mode) {
                        CompressionMode.NONE -> "Оригинал байт в байт. Режим по умолчанию"
                        CompressionMode.COMPRESS -> "Фото пережимаются в JPEG перед отправкой"
                        CompressionMode.AUTO -> "Пережимать фото, только если файл не меньше порога"
                    },
                    selected = state.compressionMode == mode,
                    onClick = { viewModel.setCompressionMode(mode) },
                )
                if (mode == CompressionMode.AUTO && state.compressionMode == CompressionMode.AUTO) {
                    Column(
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(start = 12.dp, end = 12.dp, bottom = 14.dp),
                    ) {
                        Text(
                            "Сжимать файлы от ${state.autoThresholdMb} МБ",
                            style = MaterialTheme.typography.titleSmall,
                            color = LdText,
                        )
                        Slider(
                            value = state.autoThresholdMb.toFloat(),
                            onValueChange = { viewModel.setAutoThresholdMb(it.roundToInt()) },
                            valueRange = 1f..200f,
                            colors = SliderDefaults.colors(
                                thumbColor = LdAccent,
                                activeTrackColor = LdAccent,
                                inactiveTrackColor = LdLineStrong,
                                activeTickColor = Color.Transparent,
                                inactiveTickColor = Color.Transparent,
                            ),
                        )
                        Row(modifier = Modifier.fillMaxWidth()) {
                            Text("1 МБ", style = MaterialTheme.typography.bodySmall, color = LdTextMuted)
                            Spacer(Modifier.weight(1f))
                            Text("200 МБ", style = MaterialTheme.typography.bodySmall, color = LdTextMuted)
                        }
                    }
                }
            }
            Spacer(Modifier.height(2.dp))
            Text(
                "Сжатие пережимает фото в JPEG (качество 82, максимум 2560 px) и меняет имя на .jpg. Если результат не меньше оригинала — уйдёт оригинал. Остальные файлы и принятые с ПК материалы не трогаю.",
                style = MaterialTheme.typography.bodySmall,
                color = LdTextMuted,
                modifier = Modifier.padding(horizontal = 16.dp, vertical = 14.dp),
            )
        }

        Spacer(Modifier.height(20.dp))
        Text("Компьютер", style = MaterialTheme.typography.titleSmall, color = LdTextSecondary)
        Spacer(Modifier.height(8.dp))
        SettingsCard {
            Column(modifier = Modifier.padding(16.dp)) {
                Text(
                    state.pcName?.takeIf { it.isNotBlank() } ?: "Подключённый ПК",
                    style = MaterialTheme.typography.titleSmall,
                    color = LdText,
                )
                if (!state.baseUrl.isNullOrBlank()) {
                    Spacer(Modifier.height(2.dp))
                    Text(state.baseUrl ?: "", style = MaterialTheme.typography.bodySmall, color = LdTextMuted)
                }
                Spacer(Modifier.height(12.dp))
                SecondaryButton(
                    text = "Отключиться от ПК",
                    onClick = { confirmDisconnect = true },
                    modifier = Modifier.fillMaxWidth(),
                )
                Spacer(Modifier.height(8.dp))
                Text(
                    "Телефон забудет этот компьютер. Подключиться снова можно по QR-коду или IP.",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                )
            }
        }

        Spacer(Modifier.height(24.dp))
        Text(
            "EasyLocalDrop ${BuildConfig.VERSION_NAME} · Android",
            style = MaterialTheme.typography.bodySmall,
            color = LdTextMuted,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth(),
        )
        Spacer(Modifier.height(24.dp))
    }

    if (confirmDisconnect) {
        AlertDialog(
            onDismissRequest = { confirmDisconnect = false },
            containerColor = LdSurface,
            titleContentColor = LdText,
            textContentColor = LdTextSecondary,
            shape = RoundedCornerShape(18.dp),
            title = { Text("Отключиться от ПК?") },
            text = {
                Text(
                    "Телефон забудет «${state.pcName?.takeIf { it.isNotBlank() } ?: "ПК"}» и перестанет получать материалы. На компьютере устройство тоже будет отключено.",
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    confirmDisconnect = false
                    viewModel.disconnectFromPc()
                    onBack()
                }) {
                    Text("Отключиться", color = LdDanger)
                }
            },
            dismissButton = {
                TextButton(onClick = { confirmDisconnect = false }) {
                    Text("Отмена", color = LdTextSecondary)
                }
            },
        )
    }
}

@Composable
private fun SettingsCard(content: @Composable () -> Unit) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column { content() }
    }
}

@Composable
private fun RadioRow(
    title: String,
    subtitle: String,
    selected: Boolean,
    onClick: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(role = Role.RadioButton, onClick = onClick)
            .padding(horizontal = 8.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        RadioButton(
            selected = selected,
            onClick = null,
            colors = RadioButtonDefaults.colors(
                selectedColor = LdAccent,
                unselectedColor = LdTextMuted,
            ),
        )
        Spacer(Modifier.width(8.dp))
        Column(modifier = Modifier.weight(1f).padding(vertical = 6.dp)) {
            Text(title, style = MaterialTheme.typography.titleSmall, color = LdText)
            Spacer(Modifier.height(2.dp))
            Text(subtitle, style = MaterialTheme.typography.bodySmall, color = LdTextMuted)
        }
    }
}
