package com.localdrop.android.data

import android.content.Context
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.intPreferencesKey
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map

private val Context.settingsDataStore by preferencesDataStore(name = "localdrop_settings")

enum class ThemeMode(val storageValue: String, val label: String) {
    DARK("dark", "Тёмная"),
    LIGHT("light", "Светлая"),
    SYSTEM("system", "Как в системе");

    companion object {
        fun fromStorage(value: String?): ThemeMode =
            entries.firstOrNull { it.storageValue == value } ?: DARK
    }
}

enum class CompressionMode(val storageValue: String, val label: String) {
    NONE("none", "Без сжатия"),
    COMPRESS("compress", "Сжимать"),
    AUTO("auto", "Авто");

    companion object {
        fun fromStorage(value: String?): CompressionMode =
            entries.firstOrNull { it.storageValue == value } ?: NONE
    }
}

data class UserSettings(
    val themeMode: ThemeMode = ThemeMode.DARK,
    val compressionMode: CompressionMode = CompressionMode.NONE,
    val autoThresholdMb: Int = 5,
)

class SettingsStore(private val context: Context) {
    private val themeKey = stringPreferencesKey("theme_mode")
    private val compressionKey = stringPreferencesKey("compression_mode")
    private val thresholdKey = intPreferencesKey("auto_compress_threshold_mb")

    val settings = context.settingsDataStore.data.map { prefs ->
        UserSettings(
            themeMode = ThemeMode.fromStorage(prefs[themeKey]),
            compressionMode = CompressionMode.fromStorage(prefs[compressionKey]),
            autoThresholdMb = (prefs[thresholdKey] ?: 5).coerceIn(1, 200),
        )
    }

    suspend fun read(): UserSettings = settings.first()

    suspend fun setThemeMode(mode: ThemeMode) {
        context.settingsDataStore.edit { it[themeKey] = mode.storageValue }
    }

    suspend fun setCompressionMode(mode: CompressionMode) {
        context.settingsDataStore.edit { it[compressionKey] = mode.storageValue }
    }

    suspend fun setAutoThresholdMb(megabytes: Int) {
        context.settingsDataStore.edit { it[thresholdKey] = megabytes.coerceIn(1, 200) }
    }
}
