package com.localdrop.android.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ArrowDropDown
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.Computer
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.material.icons.outlined.SwapVert
import androidx.compose.material.icons.outlined.Upload
import androidx.compose.material.icons.outlined.WifiOff
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp

data class ActiveTransferRow(
    val cancelId: String,
    val name: String,
    val direction: String,
    val kind: String,
    val bytes: Long,
    val totalBytes: Long,
    val bytesPerSecond: Double,
    val queued: Boolean = false,
)

fun activeTransferRows(state: AppUiState): List<ActiveTransferRow> {
    val server = state.transfers
    val serverKeys = server.map { it.itemId to it.direction }.toSet()
    val serverRows = server.map { t ->
        ActiveTransferRow(
            cancelId = t.id,
            name = t.name,
            direction = t.direction,
            kind = t.kind,
            bytes = t.bytes,
            totalBytes = t.totalBytes,
            bytesPerSecond = t.bytesPerSecond,
        )
    }
    val localRows = state.operations.values.filter { op ->
        (op.itemId to op.direction) !in serverKeys
    }.map { op ->
        ActiveTransferRow(
            cancelId = op.key,
            name = op.name,
            direction = op.direction,
            kind = op.kind,
            bytes = op.bytes,
            totalBytes = op.totalBytes,
            bytesPerSecond = op.bytesPerSecond,
            queued = op.queued,
        )
    }
    return serverRows + localRows
}

@Composable
fun HomeScreen(
    state: AppUiState,
    viewModel: LocalDropViewModel,
    onAddPc: () -> Unit,
    onOpenSettings: () -> Unit,
) {
    val selected = state.items.firstOrNull { it.id == state.selectedItemId }
    if (selected != null) {
        DetailScreen(item = selected, state = state, viewModel = viewModel)
        return
    }
    var switcherOpen by rememberSaveable { mutableStateOf(false) }

    BackHandler(enabled = state.tab != HomeTab.INBOX) {
        viewModel.selectTab(HomeTab.INBOX)
    }
    val rows = remember(state.transfers, state.operations) { activeTransferRows(state) }

    Scaffold(
        modifier = Modifier.fillMaxSize(),
        containerColor = LdBg,
        contentWindowInsets = WindowInsets(0, 0, 0, 0),
        topBar = {
            HomeTopBar(
                state = state,
                onRefresh = viewModel::manualRefresh,
                onOpenSwitcher = { switcherOpen = true },
                onOpenSettings = onOpenSettings,
            )
        },
        bottomBar = {
            HomeBottomBar(
                selected = state.tab,
                activeCount = rows.size,
                onSelect = viewModel::selectTab,
            )
        },
    ) { padding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding),
        ) {
            when (state.tab) {
                HomeTab.INBOX -> InboxTab(state = state, viewModel = viewModel)
                HomeTab.SEND -> SendTab(state = state, viewModel = viewModel)
                HomeTab.TRANSFERS -> TransfersTab(state = state, rows = rows, viewModel = viewModel)
            }
        }
    }
    if (switcherOpen) {
        PcSwitcherDialog(
            state = state,
            onDismiss = { switcherOpen = false },
            onSelect = { baseUrl ->
                switcherOpen = false
                viewModel.switchPc(baseUrl)
            },
            onAddPc = {
                switcherOpen = false
                onAddPc()
            },
        )
    }
}

@Composable
private fun HomeTopBar(
    state: AppUiState,
    onRefresh: () -> Unit,
    onOpenSwitcher: () -> Unit,
    onOpenSettings: () -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(LdBg)
            .statusBarsPadding()
            .padding(horizontal = 20.dp)
            .padding(top = 12.dp, bottom = 10.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            BrandMark(30.dp)
            Spacer(Modifier.width(10.dp))
            Text("EasyLocalDrop", style = MaterialTheme.typography.titleLarge, color = LdText)
            Spacer(Modifier.weight(1f))
            CircleIconButton(
                icon = Icons.Outlined.Settings,
                contentDescription = "Настройки",
                onClick = onOpenSettings,
                size = 36.dp,
            )
            Spacer(Modifier.width(4.dp))
            CircleIconButton(
                icon = Icons.Outlined.Refresh,
                contentDescription = "Обновить состояние",
                onClick = onRefresh,
                size = 36.dp,
            )
        }
        Spacer(Modifier.height(8.dp))
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .clip(RoundedCornerShape(10.dp))
                .clickable(role = Role.Button, onClick = onOpenSwitcher)
                .padding(vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            val dotColor = if (state.online) LdOk else LdDanger
            StatusDot(dotColor, 7.dp)
            Spacer(Modifier.width(8.dp))
            val status = when {
                state.online -> "${state.pcName?.takeIf { it.isNotBlank() } ?: "ПК"} на связи"
                state.refreshError != null -> "Нет связи с ПК — пробую снова"
                !state.loadedOnce -> "Подключаюсь к ПК…"
                else -> "Переподключаюсь к ПК…"
            }
            Text(
                text = status,
                style = MaterialTheme.typography.labelMedium,
                color = LdTextSecondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            if (!state.deviceName.isNullOrBlank()) {
                Spacer(Modifier.width(8.dp))
                Text("·", style = MaterialTheme.typography.labelMedium, color = LdTextMuted)
                Spacer(Modifier.width(8.dp))
                Text(
                    state.deviceName,
                    style = MaterialTheme.typography.labelMedium,
                    color = LdTextMuted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Spacer(Modifier.weight(1f))
            Icon(
                Icons.Outlined.ArrowDropDown,
                contentDescription = "Выбрать компьютер",
                tint = LdTextSecondary,
                modifier = Modifier.size(22.dp),
            )
        }
    }
}

@Composable
private fun PcSwitcherDialog(
    state: AppUiState,
    onDismiss: () -> Unit,
    onSelect: (String) -> Unit,
    onAddPc: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = LdSurface,
        titleContentColor = LdText,
        textContentColor = LdTextSecondary,
        shape = RoundedCornerShape(18.dp),
        title = {
            Column {
                Text("Отправлять на компьютер", style = MaterialTheme.typography.titleLarge, color = LdText)
                Spacer(Modifier.height(4.dp))
                Text(
                    "Выбери, какой ПК получит файлы и текст",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                )
            }
        },
        text = {
            Column(verticalArrangement = androidx.compose.foundation.layout.Arrangement.spacedBy(8.dp)) {
                state.pcs.forEach { pc ->
                    val selected = pc.baseUrl == state.baseUrl
                    Surface(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(12.dp))
                            .clickable(enabled = !selected, role = Role.Button) { onSelect(pc.baseUrl) },
                        shape = RoundedCornerShape(12.dp),
                        color = if (selected) LdAccentSoft else LdSurfaceRaised,
                        border = BorderStroke(1.dp, if (selected) LdAccent else LdLine),
                    ) {
                        Row(
                            modifier = Modifier.padding(12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            IconBadge(
                                icon = Icons.Outlined.Computer,
                                tint = if (selected) LdAccent else LdTextSecondary,
                                size = 36.dp,
                                iconSize = 18.dp,
                            )
                            Spacer(Modifier.width(10.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Text(
                                    pc.displayName,
                                    style = MaterialTheme.typography.titleSmall,
                                    color = LdText,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                                Text(
                                    pc.baseUrl.removePrefix("http://").removePrefix("https://"),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = LdTextMuted,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                            if (selected) {
                                Icon(
                                    Icons.Outlined.CheckCircle,
                                    contentDescription = "Выбран",
                                    tint = LdAccent,
                                    modifier = Modifier.size(20.dp),
                                )
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onAddPc) {
                Text("Добавить ПК", color = LdAccent)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text("Закрыть", color = LdTextSecondary)
            }
        },
    )
}

@Composable
private fun HomeBottomBar(
    selected: HomeTab,
    activeCount: Int,
    onSelect: (HomeTab) -> Unit,
) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .background(LdSurface)
            .navigationBarsPadding(),
    ) {
        Hairline()
        NavigationBar(
            modifier = Modifier.height(68.dp),
            containerColor = LdSurface,
            tonalElevation = 0.dp,
            windowInsets = WindowInsets(0, 0, 0, 0),
        ) {
            BottomItem(
                tab = HomeTab.INBOX,
                label = "С ПК",
                icon = Icons.Outlined.Download,
                selected = selected,
                badge = 0,
                onSelect = onSelect,
            )
            BottomItem(
                tab = HomeTab.SEND,
                label = "На ПК",
                icon = Icons.Outlined.Upload,
                selected = selected,
                badge = 0,
                onSelect = onSelect,
            )
            BottomItem(
                tab = HomeTab.TRANSFERS,
                label = "Передачи",
                icon = Icons.Outlined.SwapVert,
                selected = selected,
                badge = activeCount,
                onSelect = onSelect,
            )
        }
    }
}

@Composable
private fun androidx.compose.foundation.layout.RowScope.BottomItem(
    tab: HomeTab,
    label: String,
    icon: ImageVector,
    selected: HomeTab,
    badge: Int,
    onSelect: (HomeTab) -> Unit,
) {
    NavigationBarItem(
        selected = selected == tab,
        onClick = { onSelect(tab) },
        icon = {
            if (badge > 0) {
                BadgedBox(
                    badge = {
                        Badge(
                            containerColor = LdAccent,
                            contentColor = LdInk,
                        ) {
                            Text(
                                badge.coerceAtMost(99).toString(),
                                style = MaterialTheme.typography.labelSmall,
                                fontFamily = LdMono,
                            )
                        }
                    },
                ) {
                    Icon(icon, contentDescription = null, modifier = Modifier.size(22.dp))
                }
            } else {
                Icon(icon, contentDescription = null, modifier = Modifier.size(22.dp))
            }
        },
        label = {
            Text(label, style = MaterialTheme.typography.labelMedium, maxLines = 1)
        },
        alwaysShowLabel = true,
        colors = NavigationBarItemDefaults.colors(
            selectedIconColor = LdAccent,
            selectedTextColor = LdAccent,
            indicatorColor = LdAccentSoft,
            unselectedIconColor = LdTextMuted,
            unselectedTextColor = LdTextMuted,
        ),
    )
}

@Composable
fun TabHeading(
    title: String,
    meta: String?,
    subtitle: String,
) {
    Column(modifier = Modifier.padding(bottom = 2.dp)) {
        Row(verticalAlignment = Alignment.Bottom) {
            Text(title, style = MaterialTheme.typography.headlineMedium, color = LdText)
            if (!meta.isNullOrBlank()) {
                Spacer(Modifier.width(10.dp))
                Text(
                    meta,
                    style = MaterialTheme.typography.labelLarge,
                    color = LdTextMuted,
                    fontFamily = LdMono,
                    modifier = Modifier.padding(bottom = 4.dp),
                )
            }
        }
        Spacer(Modifier.height(4.dp))
        Text(subtitle, style = MaterialTheme.typography.bodyMedium, color = LdTextMuted)
    }
}

@Composable
fun OfflineStrip() {
    Surface(
        modifier = Modifier
            .fillMaxWidth()
            .padding(top = 8.dp),
        shape = MaterialTheme.shapes.medium,
        color = LdSurfaceRaised,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Icon(
                Icons.Outlined.WifiOff,
                contentDescription = null,
                tint = LdDanger,
                modifier = Modifier.size(18.dp),
            )
            Spacer(Modifier.width(10.dp))
            Text(
                "ПК не отвечает. Новые отправки встанут в очередь и уйдут сами, когда он появится.",
                style = MaterialTheme.typography.bodySmall,
                color = LdTextSecondary,
            )
        }
    }
}

@Composable
fun ConnectingState(text: String = "Подключаюсь к ПК…") {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(vertical = 64.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        CircularProgressIndicator(
            modifier = Modifier.size(26.dp),
            color = LdAccent,
            strokeWidth = 2.dp,
        )
        Spacer(Modifier.height(16.dp))
        Text(text, style = MaterialTheme.typography.bodyMedium, color = LdTextMuted)
    }
}

@Composable
fun OfflineEmptyState(onRetry: () -> Unit) {
    Column(
        modifier = Modifier
            .fillMaxWidth()
            .padding(horizontal = 24.dp, vertical = 48.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        IconBadge(
            icon = Icons.Outlined.WifiOff,
            tint = LdDanger,
            size = 64.dp,
            iconSize = 28.dp,
        )
        Spacer(Modifier.height(16.dp))
        Text("ПК не отвечает", style = MaterialTheme.typography.titleMedium, color = LdText)
        Spacer(Modifier.height(8.dp))
        Text(
            "Проверь, что компьютер включён и телефон в той же Wi‑Fi. Я продолжаю пробовать сам.",
            style = MaterialTheme.typography.bodyMedium,
            color = LdTextMuted,
            textAlign = androidx.compose.ui.text.style.TextAlign.Center,
        )
        Spacer(Modifier.height(16.dp))
        SecondaryButton(text = "Повторить", onClick = onRetry)
    }
}
