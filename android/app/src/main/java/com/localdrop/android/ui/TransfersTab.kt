package com.localdrop.android.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.Upload
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.localdrop.android.util.formatBytes
import com.localdrop.android.util.formatEta
import com.localdrop.android.util.formatSpeed
import kotlin.math.roundToInt

@Composable
fun TransfersTab(
    state: AppUiState,
    rows: List<ActiveTransferRow>,
    viewModel: LocalDropViewModel,
) {
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 24.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        if (!state.online && state.refreshError != null) {
            item(key = "offline") {
                OfflineStrip()
            }
        }
        item(key = "heading") {
            TabHeading(
                title = "Передачи",
                meta = if (rows.isNotEmpty()) rows.size.toString() else null,
                subtitle = "Активные загрузки с ПК и отправки на компьютер",
            )
        }
        if (rows.isEmpty()) {
            item(key = "empty") {
                EmptyState(
                    icon = Icons.Outlined.CheckCircle,
                    title = "Ничего не передаётся",
                    body = "Загрузки с ПК и отправки на компьютер появятся здесь с прогрессом и кнопкой отмены.",
                )
            }
        } else {
            items(rows, key = { it.cancelId }) { row ->
                TransferCard(row = row, onCancel = { viewModel.cancelTransfer(row.cancelId) })
            }
        }
    }
}

@Composable
private fun TransferCard(
    row: ActiveTransferRow,
    onCancel: () -> Unit,
) {
    val isUpload = row.direction == "upload"
    val fraction = if (row.totalBytes > 0L) {
        (row.bytes.toFloat() / row.totalBytes.toFloat()).coerceIn(0f, 1f)
    } else {
        0f
    }
    val percent = if (row.totalBytes > 0L) "${(fraction * 100f).roundToInt()}%" else "…"
    val eta = formatEta((row.totalBytes - row.bytes).coerceAtLeast(0L), row.bytesPerSecond)
    val queued = row.queued
    val directionText = when {
        queued -> "Ждёт ПК"
        isUpload -> "Отправка на ПК"
        else -> "Загрузка с ПК"
    }
    val whatText = if (row.kind == "text") "текст" else "файл"
    val icon = if (isUpload) Icons.Outlined.Upload else Icons.Outlined.Download

    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(14.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(modifier = Modifier.padding(16.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                IconBadge(icon = icon, size = 38.dp, iconSize = 19.dp)
                Spacer(Modifier.width(12.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        row.name.ifBlank { if (row.kind == "text") "Текст" else "Файл" },
                        style = MaterialTheme.typography.titleSmall,
                        color = LdText,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                    )
                    Spacer(Modifier.height(2.dp))
                    Text(
                        "$directionText · $whatText",
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                    )
                }
            }
            Spacer(Modifier.height(14.dp))
            if (queued) {
                Text(
                    "Отправится автоматически, когда ПК появится в сети. ${formatBytes(row.totalBytes)}",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                )
            } else {
                if (row.totalBytes > 0L) {
                    LinearProgressIndicator(
                        progress = { fraction },
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(6.dp)
                            .clip(RoundedCornerShape(3.dp)),
                        color = LdAccent,
                        trackColor = LdLine,
                    )
                } else {
                    LinearProgressIndicator(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(6.dp)
                            .clip(RoundedCornerShape(3.dp)),
                        color = LdAccent,
                        trackColor = LdLine,
                    )
                }
                Spacer(Modifier.height(8.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        percent,
                        style = MaterialTheme.typography.labelMedium,
                        color = LdText,
                        fontFamily = LdMono,
                    )
                    Spacer(Modifier.width(10.dp))
                    Text(
                        "${formatBytes(row.bytes)} из ${formatBytes(row.totalBytes)}",
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f),
                    )
                    if (row.bytesPerSecond > 0.0) {
                        Text(
                            formatSpeed(row.bytesPerSecond),
                            style = MaterialTheme.typography.bodySmall,
                            color = LdTextSecondary,
                            fontFamily = LdMono,
                        )
                    }
                }
                if (eta.isNotEmpty()) {
                    Spacer(Modifier.height(4.dp))
                    Text(
                        "Осталось ~$eta",
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                    )
                }
            }
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.End,
            ) {
                TextButton(onClick = onCancel) {
                    Icon(
                        Icons.Outlined.Close,
                        contentDescription = null,
                        tint = LdTextSecondary,
                        modifier = Modifier.size(16.dp),
                    )
                    Spacer(Modifier.width(6.dp))
                    Text("Отменить", style = MaterialTheme.typography.labelMedium, color = LdTextSecondary)
                }
            }
        }
    }
}
