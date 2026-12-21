package com.localdrop.android.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.ChevronRight
import androidx.compose.material.icons.outlined.Image
import androidx.compose.material.icons.outlined.Inbox
import androidx.compose.material.icons.outlined.InsertDriveFile
import androidx.compose.material.icons.outlined.Notes
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.localdrop.android.data.DownloadStore
import com.localdrop.android.data.PhoneItem
import com.localdrop.android.util.formatBytes
import com.localdrop.android.util.formatTime

@Composable
fun InboxTab(
    state: AppUiState,
    viewModel: LocalDropViewModel,
) {
    val incoming = remember(state.items) { state.items.filter { it.fromPc } }
    Column(modifier = Modifier.fillMaxSize()) {
        if (!state.online && state.refreshError != null) {
            OfflineStrip()
        }
        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            contentPadding = PaddingValues(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 24.dp),
            verticalArrangement = androidx.compose.foundation.layout.Arrangement.spacedBy(10.dp),
        ) {
            item {
                TabHeading(
                    title = "С ПК",
                    meta = if (incoming.isNotEmpty()) incoming.size.toString() else null,
                    subtitle = "Файлы и текст, которые ждут на телефоне",
                )
            }
            when {
                incoming.isEmpty() && !state.loadedOnce && state.refreshError == null -> {
                    item { ConnectingState() }
                }
                incoming.isEmpty() && !state.loadedOnce && state.refreshError != null -> {
                    item { OfflineEmptyState(onRetry = viewModel::manualRefresh) }
                }
                incoming.isEmpty() -> {
                    item {
                        EmptyState(
                            icon = Icons.Outlined.Inbox,
                            title = "С ПК пока пусто",
                            body = "Отправь файл или текст из окна EasyLocalDrop на компьютере — они появятся здесь сами.",
                        )
                    }
                }
                else -> {
                    items(incoming, key = { it.id }) { item ->
                        InboxCard(item = item, onClick = { viewModel.openItem(item) })
                    }
                }
            }
        }
    }
}

@Composable
private fun InboxCard(
    item: PhoneItem,
    onClick: () -> Unit,
) {
    val isImage = item.kind != "text" &&
        DownloadStore.mimeTypeFor(item.name).startsWith("image/")
    val icon = when {
        item.isText -> Icons.Outlined.Notes
        isImage -> Icons.Outlined.Image
        else -> Icons.Outlined.InsertDriveFile
    }
    val meta = buildList {
        formatTime(item.createdAt).takeIf { it.isNotBlank() }?.let { add(it) }
        if (item.size > 0) add(formatBytes(item.size))
        when {
            !item.available -> add("недоступен")
            item.active -> add("передаётся")
            item.downloadedAt != null -> add("скачано")
        }
    }.joinToString(" · ")

    Surface(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(role = Role.Button, onClick = onClick),
        shape = RoundedCornerShape(14.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Row(
            modifier = Modifier.padding(14.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            IconBadge(icon = icon, size = 42.dp, iconSize = 20.dp)
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = item.name.ifBlank { "Без названия" },
                    style = MaterialTheme.typography.titleSmall,
                    color = LdText,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
                if (item.isText && !item.snippet.isNullOrBlank()) {
                    Spacer(Modifier.size(2.dp))
                    Text(
                        text = item.snippet.replace('\n', ' '),
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextSecondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                if (meta.isNotBlank()) {
                    Spacer(Modifier.size(4.dp))
                    Text(
                        text = meta,
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.width(8.dp))
            Icon(
                imageVector = if (item.downloadedAt != null) {
                    Icons.Outlined.CheckCircle
                } else {
                    Icons.Outlined.ChevronRight
                },
                contentDescription = null,
                tint = if (item.downloadedAt != null) LdOk else LdTextMuted,
                modifier = Modifier.size(20.dp),
            )
        }
    }
}
