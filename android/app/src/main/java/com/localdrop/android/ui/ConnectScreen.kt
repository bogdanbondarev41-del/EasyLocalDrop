package com.localdrop.android.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.ArrowBack
import androidx.compose.material.icons.outlined.Computer
import androidx.compose.material.icons.outlined.ContentPaste
import androidx.compose.material.icons.outlined.ErrorOutline
import androidx.compose.material.icons.outlined.LinkOff
import androidx.compose.material.icons.outlined.QrCodeScanner
import androidx.compose.material.icons.outlined.Send
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.localdrop.android.data.DiscoveredPc
import com.localdrop.android.data.SavedPc

@Composable
fun ConnectScreen(
    state: AppUiState,
    viewModel: LocalDropViewModel,
    onScan: () -> Unit,
    showBack: Boolean = false,
    onBack: (() -> Unit)? = null,
) {
    BackHandler(enabled = showBack) { onBack?.invoke() }
    var manualInput by rememberSaveable { mutableStateOf("") }
    val clipboard = LocalClipboardManager.current

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(LdBg)
            .windowInsetsPadding(WindowInsets.safeDrawing)
            .imePadding()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 24.dp),
    ) {
        Spacer(Modifier.height(16.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (showBack) {
                CircleIconButton(
                    icon = Icons.Outlined.ArrowBack,
                    contentDescription = "Назад",
                    onClick = { onBack?.invoke() },
                    size = 36.dp,
                )
                Spacer(Modifier.width(10.dp))
            }
            BrandMark(32.dp)
            Spacer(Modifier.width(10.dp))
            Text("EasyLocalDrop", style = MaterialTheme.typography.titleLarge, color = LdText)
            if (!showBack) {
                Spacer(Modifier.weight(1f))
                Text("локальная сеть", style = MaterialTheme.typography.bodySmall, color = LdTextMuted)
            }
        }

        val pending = state.pairingPending
        if (pending != null) {
            Spacer(Modifier.height(24.dp))
            WaitingForConfirmation(pending = pending, onCancel = viewModel::cancelPairing)
            Spacer(Modifier.height(24.dp))
        } else {
            if (!showBack) {
                ConnectionArt(
                    modifier = Modifier
                        .fillMaxWidth()
                        .height(176.dp)
                        .semantics { contentDescription = "Компьютер и телефон связаны по локальной сети" },
                )
            } else {
                Spacer(Modifier.height(20.dp))
            }

            Text(
                if (showBack) "Добавить компьютер" else "Подключись\nк компьютеру",
                style = MaterialTheme.typography.displaySmall,
                color = LdText,
            )
            Spacer(Modifier.height(10.dp))
            Text(
                "Один QR — и файлы с текстом летят напрямую по Wi‑Fi. Без облака и браузера.",
                style = MaterialTheme.typography.bodyLarge,
                color = LdTextSecondary,
            )
            Spacer(Modifier.height(18.dp))

            if (state.revoked) {
                NoticeCard(
                    icon = Icons.Outlined.LinkOff,
                    title = "ПК отключил телефон",
                    body = "Компьютер больше не принимает этот телефон. Отсканируй новый QR в окне EasyLocalDrop на ПК или введи IP, чтобы подключиться снова.",
                    tint = LdAccent,
                    background = LdAccentSoft,
                    borderColor = LdAccent.copy(alpha = 0.3f),
                )
                Spacer(Modifier.height(10.dp))
            } else if (state.connectError != null) {
                NoticeCard(
                    icon = Icons.Outlined.ErrorOutline,
                    title = "Не получилось подключиться",
                    body = state.connectError,
                    tint = LdDanger,
                    background = LdDangerSoft,
                    borderColor = LdDanger.copy(alpha = 0.3f),
                )
                Spacer(Modifier.height(10.dp))
            }

            if (state.pendingShareCount > 0) {
                NoticeCard(
                    icon = Icons.Outlined.Send,
                    title = "Ждут отправки: ${state.pendingShareCount}",
                    body = "Подключись к ПК — сразу отправлю всё, чем поделились",
                )
                Spacer(Modifier.height(10.dp))
            }

            PrimaryButton(
                text = "Сканировать QR",
                onClick = onScan,
                modifier = Modifier.fillMaxWidth(),
                enabled = !state.pairing,
                loading = state.pairing,
                icon = Icons.Outlined.QrCodeScanner,
            )

            val saved = state.pcs
            if (saved.isNotEmpty()) {
                Spacer(Modifier.height(20.dp))
                SectionLabel("Сохранённые компьютеры")
                Spacer(Modifier.height(8.dp))
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    saved.forEach { pc ->
                        SavedPcCard(
                            pc = pc,
                            current = pc.baseUrl == state.baseUrl,
                            onClick = { viewModel.switchPc(pc.baseUrl) },
                        )
                    }
                }
            }

            val nearby = state.discoveredPcs.distinctBy { it.baseUrl }
            if (nearby.isNotEmpty()) {
                Spacer(Modifier.height(20.dp))
                SectionLabel("Рядом в сети")
                Spacer(Modifier.height(8.dp))
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    nearby.forEach { pc ->
                        val savedMatch = state.pcs.firstOrNull { it.baseUrl == pc.baseUrl }
                        DiscoveredPcCard(
                            pc = pc,
                            saved = savedMatch != null,
                            onClick = {
                                if (savedMatch != null) viewModel.switchPc(savedMatch.baseUrl)
                                else viewModel.connectManual(pc.baseUrl)
                            },
                        )
                    }
                }
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(vertical = 20.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Box(Modifier.weight(1f).height(1.dp).background(LdLine))
                Text(
                    "или без QR",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                    modifier = Modifier.padding(horizontal = 12.dp),
                )
                Box(Modifier.weight(1f).height(1.dp).background(LdLine))
            }

            SectionLabel("IP компьютера или ссылка из QR")
            Spacer(Modifier.height(8.dp))
            OutlinedTextField(
                value = manualInput,
                onValueChange = { manualInput = it.replace("\n", "").trim() },
                modifier = Modifier.fillMaxWidth(),
                placeholder = {
                    Text("192.168.0.118 или http://…/p/…", color = LdTextMuted, maxLines = 1)
                },
                singleLine = true,
                shape = RoundedCornerShape(12.dp),
                textStyle = MaterialTheme.typography.bodyMedium,
                keyboardOptions = KeyboardOptions(
                    keyboardType = KeyboardType.Uri,
                    imeAction = ImeAction.Done,
                ),
                keyboardActions = KeyboardActions(
                    onDone = {
                        if (manualInput.isNotBlank() && !state.pairing) viewModel.connectManual(manualInput)
                    },
                ),
                trailingIcon = {
                    IconButton(
                        onClick = {
                            val pasted = clipboard.getText()?.text?.trim().orEmpty()
                            if (pasted.isNotEmpty()) manualInput = pasted else viewModel.showMessage("Буфер обмена пуст")
                        },
                        enabled = !state.pairing,
                    ) {
                        Icon(Icons.Outlined.ContentPaste, contentDescription = "Вставить из буфера", tint = LdTextSecondary)
                    }
                },
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = LdAccent,
                    unfocusedBorderColor = LdLineStrong,
                    focusedContainerColor = LdSurface,
                    unfocusedContainerColor = LdSurface,
                    focusedTextColor = LdText,
                    unfocusedTextColor = LdText,
                    cursorColor = LdAccent,
                ),
            )
            Spacer(Modifier.height(10.dp))
            SecondaryButton(
                text = "Подключиться по IP",
                onClick = { viewModel.connectManual(manualInput) },
                modifier = Modifier.fillMaxWidth(),
                enabled = manualInput.isNotBlank() && !state.pairing,
            )
            Spacer(Modifier.height(16.dp))
            Text(
                "IP — это отдельный способ без QR: порт можно не указывать, по умолчанию 17654. Новое подключение по умолчанию подтверждается на ПК; подтверждение можно выключить в настройках EasyLocalDrop на компьютере.",
                style = MaterialTheme.typography.bodySmall,
                color = LdTextMuted,
                textAlign = TextAlign.Start,
            )
            Spacer(Modifier.height(24.dp))
        }
    }
}

@Composable
private fun SectionLabel(text: String) {
    Text(text, style = MaterialTheme.typography.titleSmall, color = LdTextSecondary)
}

@Composable
private fun WaitingForConfirmation(
    pending: PendingPairingUi,
    onCancel: () -> Unit,
) {
    Text("Подтверди\nна компьютере", style = MaterialTheme.typography.displaySmall, color = LdText)
    Spacer(Modifier.height(12.dp))
    Text(
        "В окне EasyLocalDrop на ПК появился запрос на подключение. Нажми «Подключить» — всё откроется само.",
        style = MaterialTheme.typography.bodyLarge,
        color = LdTextSecondary,
    )
    Spacer(Modifier.height(20.dp))
    Surface(
        modifier = Modifier.fillMaxWidth(),
        shape = RoundedCornerShape(16.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 20.dp, vertical = 22.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
        ) {
            CircularProgressIndicator(modifier = Modifier.size(28.dp), color = LdAccent, strokeWidth = 2.dp)
            Spacer(Modifier.height(16.dp))
            Text(pending.pcName, style = MaterialTheme.typography.titleMedium, color = LdText)
            Spacer(Modifier.height(4.dp))
            Text(
                pending.baseUrl.removePrefix("http://").removePrefix("https://"),
                style = MaterialTheme.typography.bodySmall,
                color = LdTextMuted,
                fontFamily = LdMono,
            )
            Spacer(Modifier.height(12.dp))
            Text(
                "Устройство: ${pending.deviceName}\nЖду подтверждения на ПК…",
                style = MaterialTheme.typography.bodySmall,
                color = LdTextSecondary,
                textAlign = TextAlign.Center,
            )
        }
    }
    Spacer(Modifier.height(16.dp))
    SecondaryButton(text = "Отменить ожидание", onClick = onCancel, modifier = Modifier.fillMaxWidth())
    Spacer(Modifier.height(12.dp))
    Text(
        "Если окно EasyLocalDrop на ПК свёрнуто в трей — нажми на значок в трее или открой программу. Запрос действует 3 минуты.",
        style = MaterialTheme.typography.bodySmall,
        color = LdTextMuted,
    )
}

@Composable
private fun SavedPcCard(pc: SavedPc, current: Boolean, onClick: () -> Unit) {
    Surface(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(enabled = !current, role = Role.Button, onClick = onClick),
        shape = RoundedCornerShape(14.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, if (current) LdAccentSoft else LdLine),
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            IconBadge(icon = Icons.Outlined.Computer, size = 38.dp, iconSize = 19.dp)
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(pc.displayName, style = MaterialTheme.typography.titleSmall, color = LdText, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(
                    pc.baseUrl.removePrefix("http://").removePrefix("https://"),
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Spacer(Modifier.width(8.dp))
            Text(
                if (current) "Текущий" else "Подключить",
                style = MaterialTheme.typography.labelMedium,
                color = if (current) LdTextMuted else LdAccent,
            )
        }
    }
}

@Composable
private fun DiscoveredPcCard(pc: DiscoveredPc, saved: Boolean, onClick: () -> Unit) {
    Surface(
        modifier = Modifier
            .fillMaxWidth()
            .clickable(role = Role.Button, onClick = onClick),
        shape = RoundedCornerShape(14.dp),
        color = LdSurface,
        border = BorderStroke(1.dp, LdLine),
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            IconBadge(icon = Icons.Outlined.Computer, tint = LdAccent, size = 38.dp, iconSize = 19.dp)
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(pc.pcName, style = MaterialTheme.typography.titleSmall, color = LdText, maxLines = 1, overflow = TextOverflow.Ellipsis)
                Text(
                    "${pc.addressLabel}${if (pc.version.isNotBlank()) " · v${pc.version}" else ""}",
                    style = MaterialTheme.typography.bodySmall,
                    color = LdTextMuted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            Spacer(Modifier.width(8.dp))
            Text(
                if (saved) "Открыть" else "Подключить",
                style = MaterialTheme.typography.labelMedium,
                color = LdAccent,
            )
        }
    }
}

@Composable
private fun ConnectionArt(modifier: Modifier = Modifier) {
    Canvas(modifier = modifier) {
        val w = size.width
        val h = size.height
        val hairline = 1.5.dp.toPx()
        val neutralLine = LdLineStrong
        val pcRect = Rect(w * 0.07f, h * 0.21f, w * 0.52f, h * 0.64f)

        drawRoundRect(
            color = LdSurfaceRaised,
            topLeft = pcRect.topLeft,
            size = pcRect.size,
            cornerRadius = CornerRadius(12.dp.toPx()),
        )
        drawRoundRect(
            color = neutralLine,
            topLeft = pcRect.topLeft,
            size = pcRect.size,
            cornerRadius = CornerRadius(12.dp.toPx()),
            style = Stroke(hairline),
        )
        drawRoundRect(
            color = LdAccent.copy(alpha = 0.75f),
            topLeft = Offset(pcRect.left + 16.dp.toPx(), pcRect.top + 16.dp.toPx()),
            size = Size(pcRect.width * 0.42f, 7.dp.toPx()),
            cornerRadius = CornerRadius(3.dp.toPx()),
        )
        drawRoundRect(
            color = LdText.copy(alpha = 0.18f),
            topLeft = Offset(pcRect.left + 16.dp.toPx(), pcRect.top + 34.dp.toPx()),
            size = Size(pcRect.width * 0.68f, 4.dp.toPx()),
            cornerRadius = CornerRadius(2.dp.toPx()),
        )
        drawRoundRect(
            color = LdText.copy(alpha = 0.12f),
            topLeft = Offset(pcRect.left + 16.dp.toPx(), pcRect.top + 46.dp.toPx()),
            size = Size(pcRect.width * 0.52f, 4.dp.toPx()),
            cornerRadius = CornerRadius(2.dp.toPx()),
        )
        drawRoundRect(
            color = LdLine,
            topLeft = Offset(pcRect.left + 16.dp.toPx(), pcRect.top + 64.dp.toPx()),
            size = Size(pcRect.width - 32.dp.toPx(), pcRect.height - 86.dp.toPx()),
            cornerRadius = CornerRadius(6.dp.toPx()),
        )
        drawLine(
            color = neutralLine,
            start = Offset(pcRect.center.x, pcRect.bottom),
            end = Offset(pcRect.center.x, h * 0.77f),
            strokeWidth = hairline,
        )
        drawRoundRect(
            color = neutralLine,
            topLeft = Offset(pcRect.center.x - w * 0.095f, h * 0.77f),
            size = Size(w * 0.19f, 3.dp.toPx()),
            cornerRadius = CornerRadius(2.dp.toPx()),
        )

        val phoneRect = Rect(w * 0.69f, h * 0.27f, w * 0.88f, h * 0.83f)
        drawRoundRect(
            color = LdSurfaceRaised,
            topLeft = phoneRect.topLeft,
            size = phoneRect.size,
            cornerRadius = CornerRadius(16.dp.toPx()),
        )
        drawRoundRect(
            color = neutralLine,
            topLeft = phoneRect.topLeft,
            size = phoneRect.size,
            cornerRadius = CornerRadius(16.dp.toPx()),
            style = Stroke(hairline),
        )
        drawRoundRect(
            color = LdLine,
            topLeft = Offset(phoneRect.left + 9.dp.toPx(), phoneRect.top + 12.dp.toPx()),
            size = Size(phoneRect.width - 18.dp.toPx(), phoneRect.height * 0.44f),
            cornerRadius = CornerRadius(7.dp.toPx()),
        )
        drawRoundRect(
            color = LdText.copy(alpha = 0.22f),
            topLeft = Offset(phoneRect.left + 16.dp.toPx(), phoneRect.bottom - 26.dp.toPx()),
            size = Size(phoneRect.width * 0.44f, 4.dp.toPx()),
            cornerRadius = CornerRadius(2.dp.toPx()),
        )
        drawCircle(
            color = neutralLine,
            radius = 2.5.dp.toPx(),
            center = Offset(phoneRect.center.x, phoneRect.bottom - 10.dp.toPx()),
        )

        val linkY = h * 0.44f
        drawLine(
            color = LdAccent,
            start = Offset(pcRect.right + 8.dp.toPx(), linkY),
            end = Offset(phoneRect.left - 8.dp.toPx(), linkY),
            strokeWidth = 2.dp.toPx(),
            pathEffect = PathEffect.dashPathEffect(
                floatArrayOf(5.dp.toPx(), 6.dp.toPx()),
                0f,
            ),
        )
        val midX = (pcRect.right + phoneRect.left) / 2f
        val packetW = 28.dp.toPx()
        val packetH = 18.dp.toPx()
        drawRoundRect(
            color = LdAccent,
            topLeft = Offset(midX - packetW / 2f, linkY - packetH - 10.dp.toPx()),
            size = Size(packetW, packetH),
            cornerRadius = CornerRadius(5.dp.toPx()),
        )
        drawLine(
            color = LdInk,
            start = Offset(midX - 6.dp.toPx(), linkY - packetH / 2f - 10.dp.toPx()),
            end = Offset(midX + 6.dp.toPx(), linkY - packetH / 2f - 10.dp.toPx()),
            strokeWidth = 1.5.dp.toPx(),
        )
        drawCircle(
            color = LdAccent.copy(alpha = 0.42f),
            radius = 3.dp.toPx(),
            center = Offset(midX + 30.dp.toPx(), linkY + 22.dp.toPx()),
        )
        drawCircle(
            color = LdAccent.copy(alpha = 0.24f),
            radius = 2.dp.toPx(),
            center = Offset(midX - 34.dp.toPx(), linkY - 26.dp.toPx()),
        )
    }
}
