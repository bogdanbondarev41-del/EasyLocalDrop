package com.localdrop.android.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.CheckCircle
import androidx.compose.material.icons.outlined.FolderOpen
import androidx.compose.material.icons.outlined.Image
import androidx.compose.material.icons.outlined.InsertDriveFile
import androidx.compose.material.icons.outlined.Notes
import androidx.compose.material.icons.outlined.Send
import androidx.compose.material.icons.outlined.UploadFile
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.localdrop.android.data.DownloadStore
import com.localdrop.android.data.PhoneItem
import com.localdrop.android.util.formatBytes
import com.localdrop.android.util.formatEta
import com.localdrop.android.util.formatSpeed
import com.localdrop.android.util.formatTime
import com.localdrop.android.util.plural
import kotlin.math.roundToInt

@Composable
fun SendTab(
    state: AppUiState,
    viewModel: LocalDropViewModel,
) {
    val picker = rememberLauncherForActivityResult(
        ActivityResultContracts.OpenMultipleDocuments(),
    ) { uris ->
        viewModel.uploadFiles(uris)
    }
    val outgoing = remember(state.items) { state.items.filter { !it.fromPc }.take(8) }
    val textOps = remember(state.operations) {
        state.operations.values.filter { it.direction == "upload" && it.kind == "text" }
    }

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .imePadding(),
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
                title = "На ПК",
                meta = null,
                subtitle = "Уйдут на ${state.pcName?.takeIf { it.isNotBlank() } ?: "ПК"} по Wi‑Fi",
            )
        }
        item(key = "composer") {
            TextComposer(
                draft = state.textDraft,
                onDraft = viewModel::updateDraft,
                onSend = viewModel::sendText,
            )
        }
        items(textOps, key = { "op-${it.key}" }) { op ->
            CompactUploadCard(op = op, onCancel = { viewModel.cancelTransfer(op.key) })
        }
        item(key = "files") {
            FilePickerCard(onPick = { picker.launch(arrayOf("*/*")) })
        }
        if (outgoing.isNotEmpty()) {
            item(key = "recent-title") {
                Text(
                    "Последние отправки",
                    style = MaterialTheme.typography.titleSmall,
                    color = LdTextSecondary,
                    modifier = Modifier.padding(top = 8.dp),
                )
            }
            items(outgoing, key = { "out-${it.id}" }) { item ->
                OutgoingRow(item)
            }
        }
    }
}

@Composable
private fun TextComposer(
    draft: String,
    onDraft: (String) -> Unit,
    onSend: () -> Unit,
) {
    val count = draft.length
    val countLabel = "$count ${plural(count, "символ", "символа", "символов")}"
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(modifier = Modifier.padding(16.dp)) {
            Text("Текст", style = MaterialTheme.typography.titleSmall, color = LdText)
            Spacer(Modifier.height(10.dp))
            OutlinedTextField(
                value = draft,
                onValueChange = onDraft,
                modifier = Modifier.fillMaxWidth(),
                placeholder = {
                    Text("Что-нибудь написать…", color = LdTextMuted)
                },
                minLines = 5,
                maxLines = 10,
                shape = RoundedCornerShape(12.dp),
                textStyle = MaterialTheme.typography.bodyLarge,
                supportingText = {
                    Text(countLabel, color = LdTextMuted, style = MaterialTheme.typography.bodySmall)
                },
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = LdAccent,
                    unfocusedBorderColor = LdLineStrong,
                    focusedContainerColor = Color.Transparent,
                    unfocusedContainerColor = Color.Transparent,
                    focusedTextColor = LdText,
                    unfocusedTextColor = LdText,
                    cursorColor = LdAccent,
                ),
            )
            Spacer(Modifier.height(8.dp))
            PrimaryButton(
                text = "Отправить текст",
                onClick = onSend,
                modifier = Modifier.fillMaxWidth(),
                enabled = draft.isNotEmpty(),
                icon = Icons.Outlined.Send,
            )
        }
    }
}

@Composable
private fun CompactUploadCard(
    op: LocalOperation,
    onCancel: () -> Unit,
) {
    val fraction = if (op.totalBytes > 0L) {
        (op.bytes.toFloat() / op.totalBytes.toFloat()).coerceIn(0f, 1f)
    } else {
        0f
    }
    val eta = formatEta((op.totalBytes - op.bytes).coerceAtLeast(0L), op.bytesPerSecond)
    val queued = op.queued
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(14.dp),
        color = LdSurfaceRaised,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    if (queued) "Ждёт ПК" else "Отправляю текст",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextSecondary,
                    modifier = Modifier.weight(1f),
                )
                if (!queued) {
                    Text(
                        "${(fraction * 100f).roundToInt()}%",
                        style = MaterialTheme.typography.labelMedium,
                        color = LdText,
                        fontFamily = LdMono,
                    )
                }
            }
            Spacer(Modifier.height(8.dp))
            if (queued) {
                Text(
                    "Текст в очереди — отправится сам, когда ПК появится в сети.",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                )
            } else {
                if (op.totalBytes > 0L) {
                    LinearProgressIndicator(
                        progress = { fraction },
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(5.dp)
                            .clip(RoundedCornerShape(3.dp)),
                        color = LdAccent,
                        trackColor = LdLine,
                    )
                } else {
                    LinearProgressIndicator(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(5.dp)
                            .clip(RoundedCornerShape(3.dp)),
                        color = LdAccent,
                        trackColor = LdLine,
                    )
                }
                Spacer(Modifier.height(6.dp))
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        "${formatBytes(op.bytes)} из ${formatBytes(op.totalBytes)}",
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                        modifier = Modifier.weight(1f),
                    )
                    if (op.bytesPerSecond > 0.0) {
                        Text(
                            formatSpeed(op.bytesPerSecond),
                            style = MaterialTheme.typography.bodySmall,
                            color = LdTextSecondary,
                            fontFamily = LdMono,
                        )
                    }
                }
                if (eta.isNotEmpty()) {
                    Spacer(Modifier.height(2.dp))
                    Text(
                        "Осталось ~$eta",
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                    )
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.End) {
                TextButton(
                    onClick = onCancel,
                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 0.dp),
                ) {
                    Text(if (queued) "Убрать" else "Отменить", style = MaterialTheme.typography.labelMedium, color = LdTextSecondary)
                }
            }
        }
    }
}

@Composable
private fun FilePickerCard(onPick: () -> Unit) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(modifier = Modifier.padding(16.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                IconBadge(icon = Icons.Outlined.UploadFile, size = 42.dp, iconSize = 20.dp)
                Spacer(Modifier.width(12.dp))
                Column {
                    Text("Файлы", style = MaterialTheme.typography.titleSmall, color = LdText)
                    Spacer(Modifier.height(2.dp))
                    Text(
                        "Фото, документы и что угодно из памяти",
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                    )
                }
            }
            Spacer(Modifier.height(14.dp))
            SecondaryButton(
                text = "Выбрать файлы",
                onClick = onPick,
                modifier = Modifier.fillMaxWidth(),
                icon = Icons.Outlined.FolderOpen,
            )
            Spacer(Modifier.height(8.dp))
            Text(
                "Можно выбрать несколько файлов сразу",
                style = MaterialTheme.typography.bodySmall,
                color = LdTextMuted,
            )
        }
    }
}

@Composable
private fun OutgoingRow(item: PhoneItem) {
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
    }.joinToString(" · ")
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(12.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Row(
            modifier = Modifier.padding(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            IconBadge(icon = icon, size = 36.dp, iconSize = 18.dp)
            Spacer(Modifier.width(10.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    item.name.ifBlank { "Без названия" },
                    style = MaterialTheme.typography.titleSmall,
                    color = LdText,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                if (meta.isNotBlank()) {
                    Spacer(Modifier.height(2.dp))
                    Text(
                        meta,
                        style = MaterialTheme.typography.bodySmall,
                        color = LdTextMuted,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
            }
            Spacer(Modifier.width(8.dp))
            Icon(
                Icons.Outlined.CheckCircle,
                contentDescription = "Отправлено",
                tint = LdOk,
                modifier = Modifier.size(18.dp),
            )
        }
    }
}
