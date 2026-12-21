package com.localdrop.android.ui

import android.Manifest
import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Snackbar
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.localdrop.android.data.ThemeMode

@Composable
fun LocalDropRoot(viewModel: LocalDropViewModel) {
    val state by viewModel.ui.collectAsStateWithLifecycle()
    val snackbarHostState = remember { SnackbarHostState() }
    var scannerOpen by rememberSaveable { mutableStateOf(false) }
    var addingPc by rememberSaveable { mutableStateOf(false) }
    var addPcBase by rememberSaveable { mutableStateOf<String?>(null) }
    var settingsOpen by rememberSaveable { mutableStateOf(false) }

    LaunchedEffect(viewModel) {
        viewModel.events.collect { event ->
            when (event) {
                is UiEvent.Message -> {
                    snackbarHostState.currentSnackbarData?.dismiss()
                    snackbarHostState.showSnackbar(event.text)
                }
            }
        }
    }
    LaunchedEffect(state.connected, state.activeBaseUrl) {
        if (!state.connected) {
            settingsOpen = false
            if (state.pairingPending == null && !state.pairing) addingPc = false
        } else if (addingPc && state.activeBaseUrl != addPcBase) {
            addingPc = false
        }
    }
    NotificationPermissionEffect(enabled = state.connected)

    val darkTheme = when (state.themeMode) {
        ThemeMode.DARK -> true
        ThemeMode.LIGHT -> false
        ThemeMode.SYSTEM -> isSystemInDarkTheme()
    }
    val inHome = state.connected && !addingPc && !settingsOpen
    val view = LocalView.current
    if (!view.isInEditMode) {
        SideEffect {
            val window = (view.context as? Activity)?.window ?: return@SideEffect
            WindowCompat.getInsetsController(window, view).apply {
                isAppearanceLightStatusBars = !darkTheme
                isAppearanceLightNavigationBars = !darkTheme
            }
        }
    }

    LocalDropTheme(darkTheme = darkTheme) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(LdBg),
        ) {
            when {
                state.booting -> SplashScreen()
                scannerOpen -> {
                    QrScannerScreen(
                        onBack = { scannerOpen = false },
                        onScanned = { raw ->
                            scannerOpen = false
                            viewModel.connect(raw)
                        },
                    )
                }
                settingsOpen && state.connected && !addingPc -> {
                    SettingsScreen(
                        state = state,
                        viewModel = viewModel,
                        onBack = { settingsOpen = false },
                    )
                }
                !state.connected || addingPc -> {
                    ConnectScreen(
                        state = state,
                        viewModel = viewModel,
                        onScan = { scannerOpen = true },
                        showBack = addingPc && state.connected,
                        onBack = { addingPc = false },
                    )
                }
                else -> {
                    HomeScreen(
                        state = state,
                        viewModel = viewModel,
                        onAddPc = {
                            addPcBase = state.activeBaseUrl
                            addingPc = true
                        },
                        onOpenSettings = { settingsOpen = true },
                    )
                }
            }

            SnackbarHost(
                hostState = snackbarHostState,
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .navigationBarsPadding()
                    .padding(horizontal = 16.dp)
                    .padding(bottom = if (inHome) 96.dp else 16.dp),
            ) { data ->
                Snackbar(
                    snackbarData = data,
                    shape = RoundedCornerShape(12.dp),
                    containerColor = Color(0xFF26221D),
                    contentColor = Color(0xFFF4EFE6),
                    actionColor = LdAccent,
                )
            }
        }
        state.errorDialog?.let { error ->
            ErrorDialog(
                error = error,
                onDismiss = viewModel::dismissError,
                onCopied = { viewModel.showMessage("Диагностика скопирована") },
            )
        }
    }
}

@Composable
private fun SplashScreen() {
    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(LdBg),
        contentAlignment = Alignment.Center,
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            BrandMark(48.dp)
            Spacer(Modifier.height(16.dp))
            Text("EasyLocalDrop", style = MaterialTheme.typography.headlineMedium, color = LdText)
            Spacer(Modifier.height(8.dp))
            Text(
                "Подключаюсь к сохранённой сессии…",
                style = MaterialTheme.typography.bodyMedium,
                color = LdTextMuted,
            )
            Spacer(Modifier.height(24.dp))
            CircularProgressIndicator(
                modifier = Modifier.size(22.dp),
                color = LdAccent,
                strokeWidth = 2.dp,
            )
        }
    }
}

@Composable
private fun ErrorDialog(
    error: AppErrorInfo,
    onDismiss: () -> Unit,
    onCopied: () -> Unit,
) {
    val context = LocalContext.current
    val clipboard = context.getSystemService(ClipboardManager::class.java)
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = LdSurface,
        shape = RoundedCornerShape(18.dp),
        title = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(
                    Icons.Outlined.ErrorOutline,
                    contentDescription = null,
                    tint = LdDanger,
                    modifier = Modifier.size(24.dp),
                )
                Spacer(Modifier.width(10.dp))
                Text(error.title, style = MaterialTheme.typography.titleLarge, color = LdText)
            }
        },
        text = {
            Column {
                Text(error.message, style = MaterialTheme.typography.bodyMedium, color = LdTextSecondary)
                Spacer(Modifier.height(14.dp))
                Surface(
                    modifier = Modifier.fillMaxWidth(),
                    shape = RoundedCornerShape(12.dp),
                    color = LdSurfaceRaised,
                    border = BorderStroke(1.dp, LdLine),
                ) {
                    SelectionContainer {
                        Text(
                            error.diagnostic,
                            modifier = Modifier.padding(12.dp).height(160.dp),
                            style = MaterialTheme.typography.bodySmall.copy(
                                fontFamily = LdMono,
                                fontSize = 11.sp,
                                lineHeight = 16.sp,
                            ),
                            color = LdTextSecondary,
                            overflow = TextOverflow.Clip,
                        )
                    }
                }
                Spacer(Modifier.height(6.dp))
                Text(
                    "Пришли этот текст в поддержку — в нём уже есть IP, порт и код ошибки.",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                )
            }
        },
        confirmButton = {
            TextButton(
                onClick = {
                    clipboard?.setPrimaryClip(ClipData.newPlainText("EasyLocalDrop diagnostics", error.diagnostic))
                    onCopied()
                },
            ) {
                Text("Скопировать диагностику", color = LdAccent, style = MaterialTheme.typography.labelLarge)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text("Закрыть", color = LdTextSecondary, style = MaterialTheme.typography.labelLarge)
            }
        },
    )
}

@Composable
private fun NotificationPermissionEffect(enabled: Boolean) {
    if (Build.VERSION.SDK_INT < 33) return
    val context = LocalContext.current
    val prefs = remember { context.getSharedPreferences("localdrop_ui", Context.MODE_PRIVATE) }
    var asked by rememberSaveable { mutableStateOf(prefs.getBoolean("notif_asked", false)) }
    val launcher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) {
        asked = true
        prefs.edit().putBoolean("notif_asked", true).apply()
    }
    LaunchedEffect(enabled) {
        if (enabled && !asked &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            asked = true
            prefs.edit().putBoolean("notif_asked", true).apply()
            launcher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }
}
