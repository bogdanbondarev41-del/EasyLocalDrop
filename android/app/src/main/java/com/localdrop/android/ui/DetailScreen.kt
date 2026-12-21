package com.localdrop.android.ui

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ArrowBack
import androidx.compose.material.icons.outlined.Close
import androidx.compose.material.icons.outlined.ContentCopy
import androidx.compose.material.icons.outlined.Download
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material.icons.outlined.Image
import androidx.compose.material.icons.outlined.Info
import androidx.compose.material.icons.outlined.InsertDriveFile
import androidx.compose.material.icons.outlined.Refresh
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import com.localdrop.android.data.DownloadStore
import com.localdrop.android.data.PhoneItem
import com.localdrop.android.util.formatBytes
import com.localdrop.android.util.formatEta
import com.localdrop.android.util.formatSpeed
import com.localdrop.android.util.formatTime
import kotlin.math.roundToInt

@Composable
fun DetailScreen(
    item: PhoneItem,
    state: AppUiState,
    viewModel: LocalDropViewModel,
) {
    BackHandler { viewModel.closeDetail() }
    val context = LocalContext.current
    val clipboard = context.getSystemService(ClipboardManager::class.java)
    val downloadKey = "download:${item.id}"
    val downloadOp = state.operations[downloadKey]
    val isImage = item.kind != "text" && DownloadStore.mimeTypeFor(item.name).startsWith("image/")
    var pendingDownload by remember { mutableStateOf(false) }
    val storagePermission = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (granted && pendingDownload) {
            pendingDownload = false
            viewModel.downloadItem(item)
        } else if (!granted) {
            pendingDownload = false
            viewModel.showMessage("Без доступа к памяти файл не сохранить")
        }
    }

    fun startDownload() {
        if (downloadOp != null) return
        if (Build.VERSION.SDK_INT <= Build.VERSION_CODES.P &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            pendingDownload = true
            storagePermission.launch(Manifest.permission.WRITE_EXTERNAL_STORAGE)
        } else {
            viewModel.downloadItem(item)
        }
    }

    fun copyPreview() {
        val preview = state.preview ?: return
        clipboard?.setPrimaryClip(ClipData.newPlainText(preview.name, preview.preview))
        viewModel.showMessage(
            if (preview.truncated) {
                "Скопированы первые ${preview.previewChars} символов"
            } else {
                "Текст скопирован"
            },
        )
    }

    Scaffold(
        modifier = Modifier.fillMaxSize(),
        containerColor = LdBg,
        contentWindowInsets = WindowInsets(0, 0, 0, 0),
        topBar = {
            DetailTopBar(item = item, onBack = viewModel::closeDetail)
        },
        bottomBar = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(LdSurface)
                    .navigationBarsPadding(),
            ) {
                Hairline()
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(horizontal = 16.dp, vertical = 12.dp),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    if (item.isText) {
                        SecondaryButton(
                            text = "Скачать TXT",
                            onClick = { startDownload() },
                            modifier = Modifier.weight(1f),
                            enabled = downloadOp == null,
                            loading = downloadOp != null,
                            icon = Icons.Outlined.Download,
                        )
                        PrimaryButton(
                            text = "Скопировать",
                            onClick = { copyPreview() },
                            modifier = Modifier.weight(1f),
                            enabled = state.preview != null,
                            icon = Icons.Outlined.ContentCopy,
                        )
                    } else {
                        PrimaryButton(
                            text = when {
                                isImage -> "Скачать в галерею"
                                else -> "Скачать в Downloads"
                            },
                            onClick = { startDownload() },
                            modifier = Modifier.fillMaxWidth(),
                            enabled = downloadOp == null,
                            loading = downloadOp != null,
                            icon = Icons.Outlined.Download,
                        )
                    }
                }
            }
        },
    ) { padding ->
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding)
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp)
                .padding(top = 8.dp, bottom = 24.dp),
        ) {
            val meta = buildList {
                formatTime(item.createdAt).takeIf { it.isNotBlank() }?.let { add(it) }
                if (item.size > 0) add(formatBytes(item.size))
                if (item.downloadedAt != null) add("скачано")
            }.joinToString(" · ")
            if (meta.isNotBlank()) {
                Text(meta, style = MaterialTheme.typography.bodySmall, color = LdTextMuted)
                Spacer(Modifier.height(14.dp))
            }

            if (item.isText) {
                TextPreviewBody(state = state, onRetry = viewModel::retryPreview)
            } else {
                FileBody(item = item, isImage = isImage, meta = meta)
            }

            if (downloadOp != null) {
                Spacer(Modifier.height(16.dp))
                DownloadProgressCard(
                    op = downloadOp,
                    onCancel = { viewModel.cancelTransfer(downloadOp.key) },
                )
            }
        }
    }
}

@Composable
private fun DetailTopBar(
    item: PhoneItem,
    onBack: () -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .background(LdBg)
            .statusBarsPadding()
            .padding(horizontal = 12.dp)
            .padding(top = 8.dp, bottom = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        CircleIconButton(
            icon = Icons.Outlined.ArrowBack,
            contentDescription = "Назад",
            onClick = onBack,
            size = 40.dp,
        )
        Spacer(Modifier.width(12.dp))
        Column(modifier = Modifier.weight(1f)) {
            Text(
                when {
                    item.isText -> "Текст с ПК"
                    DownloadStore.mimeTypeFor(item.name).startsWith("image/") -> "Фото с ПК"
                    else -> "Файл с ПК"
                },
                style = MaterialTheme.typography.labelMedium,
                color = LdTextMuted,
            )
            Spacer(Modifier.height(1.dp))
            Text(
                item.name.ifBlank { "Без названия" },
                style = MaterialTheme.typography.titleMedium,
                color = LdText,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
        }
    }
}

@Composable
private fun TextPreviewBody(
    state: AppUiState,
    onRetry: () -> Unit,
) {
    val preview = state.preview
    when {
        state.previewLoading -> {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(240.dp),
                contentAlignment = Alignment.Center,
            ) {
                CircularProgressIndicator(color = LdAccent, strokeWidth = 2.dp)
            }
        }
        state.previewError != null -> {
            NoticeCard(
                icon = Icons.Outlined.ErrorOutline,
                title = "Не удалось открыть текст",
                body = state.previewError,
                tint = LdDanger,
                background = LdDangerSoft,
                borderColor = LdDanger.copy(alpha = 0.3f),
            )
            Spacer(Modifier.height(12.dp))
            SecondaryButton(
                text = "Повторить",
                onClick = onRetry,
                modifier = Modifier.fillMaxWidth(),
                icon = Icons.Outlined.Refresh,
            )
        }
        preview != null -> {
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(14.dp),
                color = LdSurface,
                border = BorderStroke(1.dp, LdLine),
            ) {
                SelectionContainer {
                    Text(
                        text = preview.preview,
                        modifier = Modifier.padding(16.dp),
                        style = MaterialTheme.typography.bodyMedium.copy(
                            fontFamily = LdMono,
                            fontSize = 13.sp,
                            lineHeight = 20.sp,
                        ),
                        color = LdText,
                    )
                }
            }
            if (preview.truncated) {
                Spacer(Modifier.height(12.dp))
                NoticeCard(
                    icon = Icons.Outlined.Info,
                    title = "Показано начало",
                    body = "В превью первые ${preview.previewChars} символов. Полный текст — в TXT.",
                )
            }
        }
        else -> {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(160.dp),
                contentAlignment = Alignment.Center,
            ) {
                Text("Текст пуст", style = MaterialTheme.typography.bodyMedium, color = LdTextMuted)
            }
        }
    }
}

@Composable
private fun FileBody(
    item: PhoneItem,
    isImage: Boolean,
    meta: String,
) {
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(18.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 20.dp, vertical = 32.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            IconBadge(
                icon = if (isImage) Icons.Outlined.Image else Icons.Outlined.InsertDriveFile,
                tint = LdAccent,
                background = LdAccentSoft,
                size = 72.dp,
                iconSize = 34.dp,
            )
            Spacer(Modifier.height(16.dp))
            Text(
                item.name.ifBlank { "Без названия" },
                style = MaterialTheme.typography.titleMedium,
                color = LdText,
                textAlign = TextAlign.Center,
            )
            if (meta.isNotBlank()) {
                Spacer(Modifier.height(6.dp))
                Text(
                    meta,
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                    textAlign = TextAlign.Center,
                )
            }
        }
    }
    Spacer(Modifier.height(16.dp))
    Text(
        if (isImage) {
            "Файл лежит на ПК. Сохраню его в галерею телефона, в альбом EasyLocalDrop."
        } else {
            "Файл лежит на ПК. Сохраню его в папку Download/EasyLocalDrop на телефоне."
        },
        style = MaterialTheme.typography.bodyMedium,
        color = LdTextSecondary,
    )
}

@Composable
private fun DownloadProgressCard(
    op: LocalOperation,
    onCancel: () -> Unit,
) {
    val fraction = if (op.totalBytes > 0L) {
        (op.bytes.toFloat() / op.totalBytes.toFloat()).coerceIn(0f, 1f)
    } else {
        0f
    }
    val eta = formatEta((op.totalBytes - op.bytes).coerceAtLeast(0L), op.bytesPerSecond)
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(14.dp),
        color = LdSurfaceRaised,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(modifier = Modifier.padding(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(
                    "Скачивание с ПК",
                    style = MaterialTheme.typography.titleSmall,
                    color = LdTextSecondary,
                    modifier = Modifier.weight(1f),
                )
                Text(
                    if (op.totalBytes > 0L) "${(fraction * 100f).roundToInt()}%" else "…",
                    style = MaterialTheme.typography.labelMedium,
                    color = LdText,
                    fontFamily = LdMono,
                )
            }
            Spacer(Modifier.height(10.dp))
            if (op.totalBytes > 0L) {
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
                Spacer(Modifier.width(8.dp))
                TextButton(
                    onClick = onCancel,
                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 0.dp),
                ) {
                    Icon(
                        Icons.Outlined.Close,
                        contentDescription = null,
                        tint = LdTextSecondary,
                        modifier = Modifier.size(16.dp),
                    )
                    Spacer(Modifier.width(4.dp))
                    Text("Отменить", style = MaterialTheme.typography.labelMedium, color = LdTextSecondary)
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
    }
}
