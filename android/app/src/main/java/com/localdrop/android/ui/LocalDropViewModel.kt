package com.localdrop.android.ui

import android.app.Application
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.OpenableColumns
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.localdrop.android.BuildConfig
import com.localdrop.android.data.ApiException
import com.localdrop.android.data.ApiSession
import com.localdrop.android.data.CompressionMode
import com.localdrop.android.data.DiscoveredPc
import com.localdrop.android.data.DownloadHandle
import com.localdrop.android.data.DownloadStore
import com.localdrop.android.data.ImageCompressor
import com.localdrop.android.data.LanDiscovery
import com.localdrop.android.data.LocalDropApi
import com.localdrop.android.data.OutboxEntry
import com.localdrop.android.data.OutboxStore
import com.localdrop.android.data.PairingEndpointMissingException
import com.localdrop.android.data.PairingException
import com.localdrop.android.data.PairingStart
import com.localdrop.android.data.PhoneItem
import com.localdrop.android.data.PhoneState
import com.localdrop.android.data.PhoneTransfer
import com.localdrop.android.data.ProgressRequestBody
import com.localdrop.android.data.SavedPc
import com.localdrop.android.data.SessionStore
import com.localdrop.android.data.SettingsStore
import com.localdrop.android.data.TextPreview
import com.localdrop.android.data.ThemeMode
import com.localdrop.android.data.UnauthorizedException
import com.localdrop.android.data.UserSettings
import com.localdrop.android.util.NotificationHelper
import com.localdrop.android.util.newGuidN
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import okhttp3.Call
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import java.io.ByteArrayInputStream
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.net.ConnectException
import java.net.SocketTimeoutException
import java.net.UnknownHostException
import java.time.OffsetDateTime
import java.util.concurrent.ConcurrentHashMap

enum class HomeTab { INBOX, SEND, TRANSFERS }

private enum class QueuedSendOutcome { Sent, Offline, Unauthorized, Failed }

data class LocalOperation(
    val key: String,
    val transferId: String?,
    val itemId: String,
    val name: String,
    val direction: String,
    val kind: String,
    val bytes: Long = 0L,
    val totalBytes: Long = 0L,
    val bytesPerSecond: Double = 0.0,
    val startedAt: Long = System.currentTimeMillis(),
    val queued: Boolean = false,
)

data class PendingPairingUi(
    val baseUrl: String,
    val requestId: String,
    val secret: String,
    val pcName: String,
    val deviceName: String,
    val expiresAt: Long,
    val legacyLink: String? = null,
)

data class AppErrorInfo(
    val title: String,
    val message: String,
    val diagnostic: String,
)

data class AppUiState(
    val booting: Boolean = true,
    val connected: Boolean = false,
    val online: Boolean = false,
    val revoked: Boolean = false,
    val pairing: Boolean = false,
    val pairingPending: PendingPairingUi? = null,
    val connectError: String? = null,
    val baseUrl: String? = null,
    val activeBaseUrl: String? = null,
    val pcs: List<SavedPc> = emptyList(),
    val discoveredPcs: List<DiscoveredPc> = emptyList(),
    val deviceName: String? = null,
    val pcName: String? = null,
    val items: List<PhoneItem> = emptyList(),
    val transfers: List<PhoneTransfer> = emptyList(),
    val operations: Map<String, LocalOperation> = emptyMap(),
    val selectedItemId: String? = null,
    val preview: TextPreview? = null,
    val previewLoading: Boolean = false,
    val previewError: String? = null,
    val tab: HomeTab = HomeTab.INBOX,
    val textDraft: String = "",
    val pendingShareCount: Int = 0,
    val loadedOnce: Boolean = false,
    val refreshError: String? = null,
    val themeMode: ThemeMode = ThemeMode.DARK,
    val compressionMode: CompressionMode = CompressionMode.NONE,
    val autoThresholdMb: Int = 5,
    val errorDialog: AppErrorInfo? = null,
)

sealed interface UiEvent {
    data class Message(val text: String) : UiEvent
}

sealed interface SharePayload {
    data class Text(val text: String, val title: String?) : SharePayload
    data class File(val uri: Uri, val name: String?) : SharePayload
}

class LocalDropViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application
    private val sessionStore = SessionStore(app)
    private val settingsStore = SettingsStore(app)
    private val api = LocalDropApi()
    private val downloadStore = DownloadStore(app)
    private val notifications = NotificationHelper(app)
    private val discovery = LanDiscovery(app)
    private val outbox = OutboxStore(app)

    private val _ui = MutableStateFlow(AppUiState())
    val ui = _ui.asStateFlow()

    private val _events = MutableSharedFlow<UiEvent>(extraBufferCapacity = 32)
    val events = _events.asSharedFlow()

    private val refreshMutex = Mutex()
    private val drainMutex = Mutex()
    private val activeCalls = ConcurrentHashMap<String, Call>()
    private val pendingShares = mutableListOf<SharePayload>()
    private var sseJob: Job? = null
    private var pollJob: Job? = null
    private var pairPollJob: Job? = null
    private var drainJob: Job? = null
    private var knownIncomingIds: MutableSet<String>? = null
    private var unauthorizedHandled = false

    init {
        viewModelScope.launch(Dispatchers.IO) {
            val auth = runCatching { sessionStore.read() }.getOrNull() ?: com.localdrop.android.data.StoredAuth()
            val settings = runCatching { settingsStore.read() }.getOrDefault(UserSettings())
            val active = auth.pcs.firstOrNull { it.baseUrl == auth.activeBaseUrl }
            val queuedOps = outboxOperations()
            if (active != null) {
                val session = ApiSession(active.baseUrl, active.token)
                api.setSession(session)
                unauthorizedHandled = false
                _ui.update {
                    it.copy(
                        booting = false,
                        connected = true,
                        baseUrl = active.baseUrl,
                        activeBaseUrl = active.baseUrl,
                        pcs = auth.pcs,
                        pcName = active.pcName,
                        deviceName = active.deviceName,
                        revoked = false,
                        pendingShareCount = pendingCount(),
                        themeMode = settings.themeMode,
                        compressionMode = settings.compressionMode,
                        autoThresholdMb = settings.autoThresholdMb,
                        operations = queuedOps,
                    )
                }
                startSync()
                refreshState()
                if (_ui.value.connected) processPendingShares()
            } else {
                _ui.update {
                    it.copy(
                        booting = false,
                        revoked = auth.revoked,
                        pcs = auth.pcs,
                        pendingShareCount = pendingCount(),
                        themeMode = settings.themeMode,
                        compressionMode = settings.compressionMode,
                        autoThresholdMb = settings.autoThresholdMb,
                        operations = queuedOps,
                    )
                }
            }
        }
        viewModelScope.launch {
            settingsStore.settings.collect { s ->
                _ui.update { current ->
                    if (current.themeMode == s.themeMode &&
                        current.compressionMode == s.compressionMode &&
                        current.autoThresholdMb == s.autoThresholdMb
                    ) {
                        current
                    } else {
                        current.copy(
                            themeMode = s.themeMode,
                            compressionMode = s.compressionMode,
                            autoThresholdMb = s.autoThresholdMb,
                        )
                    }
                }
            }
        }
        discovery.start(viewModelScope)
        viewModelScope.launch {
            discovery.peers.collect { peers ->
                _ui.update { if (it.discoveredPcs == peers) it else it.copy(discoveredPcs = peers) }
            }
        }
    }

    private fun pendingCount(): Int = synchronized(pendingShares) { pendingShares.size }

    private fun emitMessage(text: String) {
        _events.tryEmit(UiEvent.Message(text))
    }

    fun updateDraft(value: String) {
        _ui.update { it.copy(textDraft = value) }
    }

    fun showMessage(text: String) {
        emitMessage(text)
    }

    fun dismissError() {
        _ui.update { it.copy(errorDialog = null) }
    }

    fun selectTab(tab: HomeTab) {
        _ui.update { it.copy(tab = tab) }
    }

    fun manualRefresh() {
        viewModelScope.launch(Dispatchers.IO) { refreshState() }
    }

    // ---------------------------------------------------------------------
    // Settings
    // ---------------------------------------------------------------------

    fun setThemeMode(mode: ThemeMode) {
        _ui.update { it.copy(themeMode = mode) }
        viewModelScope.launch(Dispatchers.IO) { runCatching { settingsStore.setThemeMode(mode) } }
    }

    fun setCompressionMode(mode: CompressionMode) {
        _ui.update { it.copy(compressionMode = mode) }
        viewModelScope.launch(Dispatchers.IO) { runCatching { settingsStore.setCompressionMode(mode) } }
    }

    fun setAutoThresholdMb(megabytes: Int) {
        val value = megabytes.coerceIn(1, 200)
        _ui.update { it.copy(autoThresholdMb = value) }
        viewModelScope.launch(Dispatchers.IO) { runCatching { settingsStore.setAutoThresholdMb(value) } }
    }

    // ---------------------------------------------------------------------
    // Errors and diagnostics
    // ---------------------------------------------------------------------

    private fun showError(
        title: String,
        message: String,
        code: String,
        throwable: Throwable? = null,
        host: String? = null,
        extra: String? = null,
    ) {
        val target = host ?: _ui.value.baseUrl ?: "неизвестен"
        val url = target.takeIf { it.startsWith("http") }?.toHttpUrlOrNull()
        val diagnostic = buildString {
            appendLine("EasyLocalDrop diagnostics")
            appendLine("Версия: ${BuildConfig.VERSION_NAME} (${BuildConfig.VERSION_CODE})")
            appendLine("Код ошибки: $code")
            appendLine("Время: ${OffsetDateTime.now().withNano(0)}")
            appendLine("ПК: $target")
            appendLine("IP: ${url?.host ?: "неизвестен"}")
            appendLine("Порт: ${url?.port ?: "неизвестен"}")
            appendLine("Android: ${Build.VERSION.RELEASE} · ${Build.MANUFACTURER} ${Build.MODEL}")
            if (!extra.isNullOrBlank()) appendLine("Операция: $extra")
            if (!throwable?.message.isNullOrBlank()) appendLine("Детали: ${throwable?.message}")
        }.trimEnd()
        _ui.update { it.copy(errorDialog = AppErrorInfo(title, message, diagnostic)) }
    }

    private fun networkErrorCode(e: Throwable): String = when (e) {
        is UnauthorizedException -> "LD-AUTH-01"
        is ApiException -> "LD-HTTP-${e.statusCode}"
        is PairingException -> "LD-PAIR-01"
        is SocketTimeoutException -> "LD-CONN-TIMEOUT"
        is ConnectException -> "LD-CONN-REFUSED"
        is UnknownHostException -> "LD-CONN-HOST"
        is IOException -> "LD-NET-01"
        else -> "LD-APP-01"
    }

    private fun humanNetworkMessage(e: Throwable): String = when (e) {
        is SocketTimeoutException -> "ПК не ответил вовремя. Проверь, что он включён, EasyLocalDrop запущен, а телефон в той же Wi‑Fi."
        is ConnectException -> "ПК отклонил подключение. Проверь IP и порт в окне EasyLocalDrop на компьютере."
        is UnknownHostException -> "Не удалось найти такой адрес. Проверь IP компьютера."
        else -> "Не удалось связаться с ПК. Проверь, что телефон в той же Wi‑Fi, а EasyLocalDrop запущен."
    }

    private fun failConnect(
        title: String,
        message: String,
        code: String,
        throwable: Throwable? = null,
        host: String? = null,
    ) {
        _ui.update { it.copy(pairing = false, pairingPending = null, connectError = message) }
        showError(title, message, code, throwable, host)
    }

    // ---------------------------------------------------------------------
    // Pairing and PCs
    // ---------------------------------------------------------------------

    fun connect(rawLink: String) {
        if (_ui.value.pairing || _ui.value.pairingPending != null) return
        val link = rawLink.trim()
        if (link.isEmpty()) {
            val message = "Вставь ссылку из QR-кода или отсканируй его"
            _ui.update { it.copy(connectError = message) }
            showError("Нужна ссылка", message, "LD-CONN-INPUT")
            return
        }
        val url = link.toHttpUrlOrNull()
        if (url == null || (url.scheme != "http" && url.scheme != "https")) {
            failConnect("Неверная ссылка", "Это не ссылка из QR-кода. Нужен адрес вида http://192.168.0.118:17654/p/…", "LD-CONN-INPUT")
            return
        }
        val path = url.encodedPath.trimEnd('/')
        if (path.startsWith("/handoff/") && path.length > 9) {
            legacyPair(link)
            return
        }
        if (!path.startsWith("/p/") || path.length <= 3) {
            failConnect("Неверная ссылка", "Это не ссылка из QR-кода EasyLocalDrop. Открой свежий QR в окне программы на ПК.", "LD-CONN-INPUT", host = link)
            return
        }
        val code = path.removePrefix("/p/")
        val base = url.newBuilder().encodedPath("/").query(null).fragment(null).build().toString().trimEnd('/')
        _ui.update { it.copy(pairing = true, connectError = null, revoked = false, errorDialog = null) }
        viewModelScope.launch(Dispatchers.IO) {
            try {
                val result = api.requestPairing(base, code, LocalDropApi.deviceDisplayName())
                handlePairingStart(result, legacyLink = link)
            } catch (e: PairingEndpointMissingException) {
                legacyPair(link)
            } catch (e: PairingException) {
                failConnect("Не удалось подключиться", e.message ?: "ПК не принял подключение", "LD-PAIR-01", e, base)
            } catch (e: IOException) {
                failConnect("ПК не отвечает", humanNetworkMessage(e), networkErrorCode(e), e, base)
            } catch (e: Exception) {
                failConnect("Не удалось подключиться", e.message ?: "Не получилось подключиться к ПК", "LD-APP-01", e, base)
            }
        }
    }

    fun connectManual(rawInput: String) {
        val input = rawInput.trim()
        if (input.isEmpty()) {
            val message = "Введи IP компьютера, например 192.168.0.118"
            _ui.update { it.copy(connectError = message) }
            showError("Нужен адрес", message, "LD-CONN-INPUT")
            return
        }
        if (input.contains("/p/") || input.contains("/handoff/")) {
            connect(input)
            return
        }
        if (_ui.value.pairing || _ui.value.pairingPending != null) return
        val base = LocalDropApi.normalizeHostInput(input)
        if (base == null) {
            val message = "Не понял адрес. Введи IP компьютера, например 192.168.0.118 или 192.168.0.118:17654"
            _ui.update { it.copy(connectError = message) }
            showError("Неверный адрес", message, "LD-CONN-INPUT")
            return
        }
        _ui.update { it.copy(pairing = true, connectError = null, revoked = false, errorDialog = null) }
        viewModelScope.launch(Dispatchers.IO) {
            try {
                val health = api.health(base)
                if (!health.isEasyLocalDrop) {
                    failConnect(
                        "Старая версия на ПК",
                        "По этому адресу работает старый LocalDrop, который не умеет подключаться по IP. Обнови программу на ПК до EasyLocalDrop 1.2 или отсканируй QR-код.",
                        "LD-PAIR-OLD",
                        host = base,
                    )
                    return@launch
                }
                val result = api.requestPairing(base, null, LocalDropApi.deviceDisplayName())
                handlePairingStart(result, legacyLink = null)
            } catch (e: PairingEndpointMissingException) {
                failConnect(
                    "Старая версия на ПК",
                    "На компьютере старая версия без подключения по IP. Обнови EasyLocalDrop на ПК до 1.2 или отсканируй QR-код.",
                    "LD-PAIR-OLD", e, base,
                )
            } catch (e: PairingException) {
                failConnect("Не удалось подключиться", e.message ?: "ПК не принял запрос", "LD-PAIR-01", e, base)
            } catch (e: IOException) {
                failConnect("ПК не отвечает", humanNetworkMessage(e), networkErrorCode(e), e, base)
            } catch (e: Exception) {
                failConnect("Не удалось подключиться", e.message ?: "Не получилось подключиться к ПК", "LD-APP-01", e, base)
            }
        }
    }

    private fun legacyPair(link: String) {
        if (_ui.value.pairing && _ui.value.pairingPending == null) {
            // connect() already put the UI into busy state; legacy fallback may also be called from handoff.
        } else {
            _ui.update { it.copy(pairing = true, connectError = null, revoked = false, errorDialog = null) }
        }
        viewModelScope.launch(Dispatchers.IO) {
            try {
                val session = api.pair(link)
                finishPaired(session, "Компьютер")
            } catch (e: PairingException) {
                failConnect("Не удалось подключиться", e.message ?: "ПК не принял ссылку", "LD-PAIR-LEGACY", e)
            } catch (e: IOException) {
                failConnect("ПК не отвечает", humanNetworkMessage(e), networkErrorCode(e), e)
            } catch (e: Exception) {
                failConnect("Не удалось подключиться", e.message ?: "Не получилось подключиться к ПК", "LD-APP-01", e)
            }
        }
    }

    private fun handlePairingStart(result: PairingStart, legacyLink: String?) {
        when (result) {
            is PairingStart.Approved -> finishPaired(result.session, result.pcName)
            is PairingStart.Pending -> {
                val pending = PendingPairingUi(
                    baseUrl = result.baseUrl,
                    requestId = result.requestId,
                    secret = result.secret,
                    pcName = result.pcName,
                    deviceName = result.deviceName,
                    expiresAt = result.expiresAt.takeIf { it > System.currentTimeMillis() }
                        ?: (System.currentTimeMillis() + 180_000L),
                    legacyLink = legacyLink,
                )
                _ui.update { it.copy(pairing = false, pairingPending = pending, connectError = null) }
                beginPolling(pending)
            }
        }
    }

    private fun beginPolling(pending: PendingPairingUi) {
        pairPollJob?.cancel()
        pairPollJob = viewModelScope.launch(Dispatchers.IO) {
            var consecutiveNetworkErrors = 0
            while (isActive && _ui.value.pairingPending?.requestId == pending.requestId) {
                if (System.currentTimeMillis() >= pending.expiresAt) {
                    failConnect(
                        "Время ожидания вышло",
                        "Запрос на подключение действовал 3 минуты. Получи новый QR-код на ПК или введи IP снова.",
                        "LD-PAIR-EXPIRED", host = pending.baseUrl,
                    )
                    return@launch
                }
                try {
                    val poll = api.pollPairing(pending.baseUrl, pending.requestId, pending.secret)
                    consecutiveNetworkErrors = 0
                    when (poll.status) {
                        "approved" -> {
                            val token = poll.token
                            if (token.isNullOrBlank()) {
                                failConnect(
                                    "ПК подтвердил, но не выдал доступ",
                                    "Попробуй ещё раз: получи новый QR-код на ПК или введи IP заново.",
                                    "LD-PAIR-TOKEN", host = pending.baseUrl,
                                )
                            } else {
                                finishPaired(
                                    ApiSession(pending.baseUrl, token),
                                    pending.pcName,
                                    pending.deviceName,
                                )
                            }
                            return@launch
                        }
                        "rejected" -> {
                            failConnect(
                                "Подключение отклонено",
                                "На компьютере отклонили запрос. Получи новый QR-код или попробуй ввести IP снова.",
                                "LD-PAIR-REJECTED", host = pending.baseUrl,
                            )
                            return@launch
                        }
                        "expired" -> {
                            failConnect(
                                "Время ожидания вышло",
                                "Запрос на подключение устарел. Получи новый QR-код на ПК или введи IP снова.",
                                "LD-PAIR-EXPIRED", host = pending.baseUrl,
                            )
                            return@launch
                        }
                        else -> delay(900)
                    }
                } catch (e: PairingException) {
                    failConnect("Подключение не состоялось", e.message ?: "Запрос на подключение устарел", "LD-PAIR-EXPIRED", e, pending.baseUrl)
                    return@launch
                } catch (e: IOException) {
                    consecutiveNetworkErrors += 1
                    if (consecutiveNetworkErrors >= 4 && System.currentTimeMillis() >= pending.expiresAt - 1500L) {
                        failConnect("ПК перестал отвечать", humanNetworkMessage(e), networkErrorCode(e), e, pending.baseUrl)
                        return@launch
                    }
                    delay(1300)
                } catch (e: Exception) {
                    failConnect("Не удалось подтвердить подключение", e.message ?: "Попробуй ещё раз", "LD-APP-01", e, pending.baseUrl)
                    return@launch
                }
            }
        }
    }

    fun cancelPairing() {
        pairPollJob?.cancel()
        pairPollJob = null
        _ui.update { it.copy(pairingPending = null, pairing = false, connectError = null) }
    }

    private fun finishPaired(session: ApiSession, pcNameHint: String, deviceNameHint: String? = null) {
        pairPollJob?.cancel()
        pairPollJob = null
        val previous = _ui.value
        val saved = SavedPc(
            baseUrl = session.baseUrl,
            token = session.token,
            pcName = pcNameHint.ifBlank { previous.pcs.firstOrNull { it.baseUrl == session.baseUrl }?.pcName ?: "Компьютер" },
            deviceName = deviceNameHint?.ifBlank { null } ?: LocalDropApi.deviceDisplayName(),
        )
        val updatedPcs = if (previous.pcs.any { it.baseUrl == saved.baseUrl }) {
            previous.pcs.map { if (it.baseUrl == saved.baseUrl) saved else it }
        } else {
            previous.pcs + saved
        }
        api.setSession(session)
        unauthorizedHandled = false
        viewModelScope.launch(Dispatchers.IO) { runCatching { sessionStore.savePc(saved) } }
        _ui.update {
            AppUiState(
                booting = false,
                connected = true,
                baseUrl = session.baseUrl,
                activeBaseUrl = session.baseUrl,
                pcs = updatedPcs,
                pcName = saved.pcName,
                deviceName = saved.deviceName,
                tab = HomeTab.INBOX,
                textDraft = it.textDraft,
                pendingShareCount = pendingCount(),
                themeMode = it.themeMode,
                compressionMode = it.compressionMode,
                autoThresholdMb = it.autoThresholdMb,
                discoveredPcs = it.discoveredPcs,
                operations = outboxOperations(),
            )
        }
        knownIncomingIds = null
        startSync()
        viewModelScope.launch(Dispatchers.IO) {
            refreshState()
            if (_ui.value.connected) processPendingShares()
        }
    }

    fun switchPc(baseUrl: String) {
        val pc = _ui.value.pcs.firstOrNull { it.baseUrl == baseUrl } ?: return
        if (pc.baseUrl == _ui.value.baseUrl) return
        stopSync()
        cancelActiveCalls()
        pairPollJob?.cancel()
        pairPollJob = null
        val previous = _ui.value
        val session = ApiSession(pc.baseUrl, pc.token)
        api.setSession(session)
        unauthorizedHandled = false
        knownIncomingIds = null
        _ui.update {
            AppUiState(
                booting = false,
                connected = true,
                baseUrl = pc.baseUrl,
                activeBaseUrl = pc.baseUrl,
                pcs = previous.pcs,
                pcName = pc.pcName,
                deviceName = pc.deviceName,
                tab = HomeTab.INBOX,
                textDraft = previous.textDraft,
                pendingShareCount = pendingCount(),
                themeMode = previous.themeMode,
                compressionMode = previous.compressionMode,
                autoThresholdMb = previous.autoThresholdMb,
                discoveredPcs = previous.discoveredPcs,
                operations = outboxOperations(),
            )
        }
        viewModelScope.launch(Dispatchers.IO) { runCatching { sessionStore.setActive(pc.baseUrl) } }
        startSync()
        viewModelScope.launch(Dispatchers.IO) {
            refreshState()
            if (_ui.value.connected) processPendingShares()
        }
        emitMessage("Отправка пойдёт на ${pc.displayName}")
    }

    /**
     * User-initiated "disconnect from this PC" button. Clears the local session right away
     * (so the connect screen appears instantly and a new pairing cannot race it), asks the
     * PC to revoke this phone in the background, and drops queued items for that PC.
     */
    fun disconnectFromPc() {
        val previous = _ui.value
        val baseUrl = previous.baseUrl ?: previous.activeBaseUrl ?: return
        val pcName = previous.pcName?.takeIf { it.isNotBlank() } ?: "ПК"
        val oldSession = previous.pcs.firstOrNull { it.baseUrl == baseUrl }
            ?.let { ApiSession(it.baseUrl, it.token) }
        stopSync()
        cancelActiveCalls()
        drainJob?.cancel()
        drainJob = null
        pairPollJob?.cancel()
        pairPollJob = null
        knownIncomingIds = null
        unauthorizedHandled = false
        api.setSession(null)
        val remainingPcs = previous.pcs.filterNot { it.baseUrl == baseUrl }
        _ui.update {
            AppUiState(
                booting = false,
                connected = false,
                revoked = false,
                pcs = remainingPcs,
                pendingShareCount = pendingCount(),
                textDraft = previous.textDraft,
                themeMode = previous.themeMode,
                compressionMode = previous.compressionMode,
                autoThresholdMb = previous.autoThresholdMb,
                discoveredPcs = previous.discoveredPcs,
            )
        }
        emitMessage("Телефон отключён от «$pcName»")
        viewModelScope.launch(Dispatchers.IO) {
            if (oldSession != null) runCatching { api.disconnectSelf(oldSession) }
            runCatching { sessionStore.forgetPc(baseUrl) }
            runCatching { outbox.list().forEach { outbox.delete(it.key) } }
        }
    }

    private fun startSync() {
        stopSync()
        sseJob = viewModelScope.launch(Dispatchers.IO) {
            var attempt = 0
            while (isActive && _ui.value.connected) {
                try {
                    api.streamEvents(
                        onChanged = { viewModelScope.launch(Dispatchers.IO) { refreshState() } },
                        onOpen = {
                            attempt = 0
                            _ui.update { if (it.connected) it.copy(online = true, refreshError = null) else it }
                        },
                    )
                    if (isActive) delay(1500)
                } catch (e: UnauthorizedException) {
                    handleUnauthorized()
                    break
                } catch (e: IOException) {
                    if (!isActive) break
                    _ui.update { if (it.connected) it.copy(online = false) else it }
                    attempt += 1
                    delay(minOf(1500L * attempt, 5000L))
                } catch (e: Exception) {
                    if (!isActive) break
                    attempt += 1
                    delay(minOf(1500L * attempt, 5000L))
                }
            }
        }
        pollJob = viewModelScope.launch(Dispatchers.IO) {
            while (isActive && _ui.value.connected) {
                delay(3000)
                if (_ui.value.connected) refreshState()
            }
        }
    }

    private fun stopSync() {
        sseJob?.cancel()
        pollJob?.cancel()
        api.cancelEvents()
        sseJob = null
        pollJob = null
    }

    private fun cancelActiveCalls() {
        activeCalls.values.forEach { runCatching { it.cancel() } }
        activeCalls.clear()
    }

    private fun handleUnauthorized() {
        if (unauthorizedHandled) return
        unauthorizedHandled = true
        val previous = _ui.value
        val revokedBase = previous.baseUrl
        api.setSession(null)
        stopSync()
        cancelActiveCalls()
        pairPollJob?.cancel()
        pairPollJob = null
        knownIncomingIds = null
        val remainingPcs = previous.pcs.filterNot { it.baseUrl == revokedBase }
        _ui.update {
            AppUiState(
                booting = false,
                connected = false,
                revoked = true,
                pcs = remainingPcs,
                pendingShareCount = pendingCount(),
                textDraft = previous.textDraft,
                themeMode = previous.themeMode,
                compressionMode = previous.compressionMode,
                autoThresholdMb = previous.autoThresholdMb,
                discoveredPcs = previous.discoveredPcs,
                connectError = null,
                operations = outboxOperations(),
            )
        }
        viewModelScope.launch(Dispatchers.IO) { runCatching { sessionStore.markRevoked(revokedBase) } }
        // The PC simply removed this phone from its device list. That's not a crash or an error
        // worth a diagnostics dialog — show a calm notice on the connect screen instead.
        emitMessage("ПК отключил телефон")
    }

    private suspend fun refreshState() {
        if (!_ui.value.connected) return
        refreshMutex.withLock {
            if (!_ui.value.connected) return@withLock
            try {
                val state: PhoneState = api.getState()
                val incoming = state.items.filter { it.fromPc }
                val known = knownIncomingIds
                if (known == null) {
                    knownIncomingIds = incoming.map { it.id }.toMutableSet()
                } else {
                    incoming.filter { it.id !in known }.forEach { notifications.notifyIncoming(it) }
                    known.addAll(incoming.map { it.id })
                }
                var metaToPersist: SavedPc? = null
                _ui.update { current ->
                    if (!current.connected) return@update current
                    val operations = current.operations.mapValues { (_, op) ->
                        if (op.direction == "download" && op.transferId == null) {
                            val match = state.transfers.firstOrNull {
                                it.direction == "download" && it.itemId == op.itemId
                            }
                            if (match != null) op.copy(transferId = match.id) else op
                        } else {
                            op
                        }
                    }
                    val newPcName = state.pcName.ifBlank { current.pcName ?: "Компьютер" }
                    val newDeviceName = state.deviceName.ifBlank { current.deviceName ?: LocalDropApi.deviceDisplayName() }
                    val updatedPcs = current.pcs.map { pc ->
                        if (pc.baseUrl == current.baseUrl && (pc.pcName != newPcName || pc.deviceName != newDeviceName)) {
                            val updated = pc.copy(pcName = newPcName, deviceName = newDeviceName)
                            metaToPersist = updated
                            updated
                        } else {
                            pc
                        }
                    }
                    current.copy(
                        items = state.items,
                        transfers = state.transfers,
                        deviceName = newDeviceName,
                        pcName = newPcName,
                        pcs = updatedPcs,
                        operations = operations,
                        online = true,
                        refreshError = null,
                        loadedOnce = true,
                    )
                }
                metaToPersist?.let { pc ->
                    viewModelScope.launch(Dispatchers.IO) {
                        runCatching { sessionStore.updatePcMeta(pc.baseUrl, pc.pcName, pc.deviceName) }
                    }
                }
                // The PC is reachable again: deliver anything that waited in the outbox.
                if (_ui.value.connected) scheduleOutboxDrain()
            } catch (e: UnauthorizedException) {
                handleUnauthorized()
            } catch (e: IOException) {
                _ui.update { if (it.connected) it.copy(online = false, refreshError = "Нет связи с ПК") else it }
            } catch (e: Exception) {
                _ui.update { if (it.connected) it.copy(online = false, refreshError = "Нет связи с ПК") else it }
            }
        }
    }

    // ---------------------------------------------------------------------
    // Text preview
    // ---------------------------------------------------------------------

    fun openItem(item: PhoneItem) {
        _ui.update {
            it.copy(
                selectedItemId = item.id,
                preview = null,
                previewError = null,
                previewLoading = item.isText,
            )
        }
        if (item.isText) loadPreview(item.id)
    }

    private fun loadPreview(itemId: String) {
        viewModelScope.launch(Dispatchers.IO) {
            try {
                val preview = api.getTextPreview(itemId)
                _ui.update {
                    if (it.selectedItemId == itemId) {
                        it.copy(preview = preview, previewLoading = false, previewError = null)
                    } else {
                        it
                    }
                }
                refreshState()
            } catch (e: UnauthorizedException) {
                handleUnauthorized()
            } catch (e: Exception) {
                val message = e.message ?: "Не удалось открыть текст"
                _ui.update {
                    if (it.selectedItemId == itemId) {
                        it.copy(previewLoading = false, previewError = message)
                    } else {
                        it
                    }
                }
            }
        }
    }

    fun retryPreview() {
        val id = _ui.value.selectedItemId ?: return
        _ui.update { it.copy(previewLoading = true, previewError = null) }
        loadPreview(id)
    }

    fun closeDetail() {
        _ui.update { it.copy(selectedItemId = null, preview = null, previewLoading = false, previewError = null) }
        viewModelScope.launch(Dispatchers.IO) { refreshState() }
    }

    // ---------------------------------------------------------------------
    // Share target
    // ---------------------------------------------------------------------

    fun handleShareIntent(intent: Intent?) {
        if (intent == null) return
        val payloads = parseShareIntent(intent)
        if (payloads.isEmpty()) {
            emitMessage("В этом «Поделиться» нет файла или текста")
            return
        }
        if (!_ui.value.connected) {
            synchronized(pendingShares) { pendingShares.addAll(payloads) }
            val count = pendingCount()
            _ui.update { it.copy(pendingShareCount = count) }
            if (_ui.value.booting) return
            val text = if (_ui.value.revoked) {
                "Доступ отозван. Подключись заново — отправлю сразу после подтверждения"
            } else {
                "Подключись к ПК — сразу отправлю ${payloads.size} ${pluralPayloads(payloads.size)}"
            }
            emitMessage(text)
            return
        }
        _ui.update {
            it.copy(
                tab = HomeTab.TRANSFERS,
                selectedItemId = null,
                preview = null,
                previewLoading = false,
                previewError = null,
            )
        }
        payloads.forEach { payload ->
            when (payload) {
                is SharePayload.Text -> sendTextInternal(payload.text, payload.title)
                is SharePayload.File -> uploadFileInternal(payload.uri, payload.name)
            }
        }
    }

    private fun pluralPayloads(n: Int): String = when {
        n % 10 == 1 && n % 100 != 11 -> "элемент"
        n % 10 in 2..4 && n % 100 !in 12..14 -> "элемента"
        else -> "элементов"
    }

    private fun parseShareIntent(intent: Intent): List<SharePayload> {
        val action = intent.action ?: return emptyList()
        if (action == Intent.ACTION_SEND) {
            val text = intent.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
            val uri = extractStreamUris(intent).firstOrNull()
            val result = mutableListOf<SharePayload>()
            if (!text.isNullOrBlank() && (intent.type?.startsWith("text/") == true || uri == null)) {
                result.add(SharePayload.Text(text, intent.getStringExtra(Intent.EXTRA_SUBJECT)))
            }
            if (uri != null) result.add(SharePayload.File(uri, null))
            return result
        }
        if (action == Intent.ACTION_SEND_MULTIPLE) {
            return extractStreamUris(intent).map { SharePayload.File(it, null) }
        }
        return emptyList()
    }

    private fun extractStreamUris(intent: Intent): List<Uri> {
        val result = mutableListOf<Uri>()
        val clip = intent.clipData
        if (clip != null) {
            for (i in 0 until clip.itemCount) clip.getItemAt(i).uri?.let { result.add(it) }
        }
        if (result.isEmpty()) {
            val raw = intent.extras?.get(Intent.EXTRA_STREAM)
            when (raw) {
                is Uri -> result.add(raw)
                is ArrayList<*> -> raw.filterIsInstance<Uri>().forEach { result.add(it) }
                is Array<*> -> raw.filterIsInstance<Uri>().forEach { result.add(it) }
            }
        }
        return result
    }

    private fun processPendingShares() {
        val shares = synchronized(pendingShares) {
            val copy = pendingShares.toList()
            pendingShares.clear()
            copy
        }
        if (shares.isEmpty()) return
        _ui.update { it.copy(pendingShareCount = 0, tab = HomeTab.TRANSFERS) }
        shares.forEach { payload ->
            when (payload) {
                is SharePayload.Text -> sendTextInternal(payload.text, payload.title)
                is SharePayload.File -> uploadFileInternal(payload.uri, payload.name)
            }
        }
    }

    // ---------------------------------------------------------------------
    // Uploads
    // ---------------------------------------------------------------------

    private fun outboxOperations(): Map<String, LocalOperation> =
        runCatching { outbox.list() }.getOrDefault(emptyList()).associate { entry ->
            entry.key to entry.toQueuedOperation()
        }

    private fun OutboxEntry.toQueuedOperation() = LocalOperation(
        key = key,
        transferId = key,
        itemId = key,
        name = name,
        direction = "upload",
        kind = kind,
        bytes = 0L,
        totalBytes = size,
        startedAt = createdAt,
        queued = true,
    )

    /** Make sure every persisted outbox item is shown in state.operations (e.g. after re-pairing). */
    private fun ensureQueuedOperations(entries: List<OutboxEntry> = runCatching { outbox.list() }.getOrDefault(emptyList())) {
        if (entries.isEmpty()) return
        _ui.update { current ->
            val missing = entries.filter { it.key !in current.operations }
            if (missing.isEmpty()) current
            else current.copy(operations = current.operations + missing.associate { it.key to it.toQueuedOperation() })
        }
    }

    fun sendText() {
        val text = _ui.value.textDraft
        if (text.isEmpty()) {
            emitMessage("Сначала введи текст")
            return
        }
        sendTextInternal(text, null, fromDraft = true)
    }

    private fun sendTextInternal(text: String, title: String?, fromDraft: Boolean = false) {
        if (text.isEmpty()) return
        val key = newGuidN()
        val bytes = text.toByteArray(Charsets.UTF_8)
        val op = LocalOperation(
            key = key,
            transferId = key,
            itemId = key,
            name = title?.takeIf { it.isNotBlank() } ?: "Текст",
            direction = "upload",
            kind = "text",
            totalBytes = bytes.size.toLong(),
        )
        _ui.update { it.copy(operations = it.operations + (key to op)) }
        viewModelScope.launch(Dispatchers.IO) {
            if (!_ui.value.online) {
                // We already know the PC is unreachable; don't wait for another connect timeout.
                queueText(key, text, title, fromDraft)
                return@launch
            }
            try {
                val body = ProgressRequestBody(
                    length = bytes.size.toLong(),
                    mediaType = "text/plain; charset=utf-8".toMediaType(),
                    openStream = { ByteArrayInputStream(bytes) },
                    onProgress = { sent -> updateOperation(key) { it.copy(bytes = sent) } },
                )
                val call = api.newTextCall(key, title, body)
                activeCalls[key] = call
                call.execute().use { response ->
                    val responseText = response.body?.string()
                    if (!response.isSuccessful) throw api.errorFor(response.code, responseText)
                }
                _ui.update { current ->
                    current.copy(
                        operations = current.operations - key,
                        textDraft = if (fromDraft && current.textDraft == text) "" else current.textDraft,
                    )
                }
                emitMessage("Текст отправлен на ПК")
                refreshState()
            } catch (e: UnauthorizedException) {
                _ui.update { it.copy(operations = it.operations - key) }
                handleUnauthorized()
            } catch (e: Exception) {
                val canceled = _ui.value.operations[key] == null || activeCalls[key]?.isCanceled() == true
                if (canceled) {
                    _ui.update { it.copy(operations = it.operations - key) }
                    emitMessage("Отправка отменена")
                } else if (e is ApiException) {
                    _ui.update { it.copy(operations = it.operations - key) }
                    showError("Не удалось отправить текст", e.message, "LD-TEXT-${e.statusCode}", e, extra = "Отправка текста на ПК")
                } else if (e is IOException) {
                    // PC is offline / unreachable: keep the text and send it automatically
                    // once the PC is back instead of showing a scary diagnostics dialog.
                    queueText(key, text, title, fromDraft)
                } else {
                    _ui.update { it.copy(operations = it.operations - key) }
                    showError("Не удалось отправить текст", e.message ?: "Не получилось отправить текст на ПК.", "LD-TEXT-01", e)
                }
            } finally {
                activeCalls.remove(key)
            }
        }
    }

    private fun queueText(key: String, text: String, title: String?, fromDraft: Boolean) {
        try {
            val entry = outbox.saveText(key, text, title)
            _ui.update { current ->
                current.copy(
                    operations = current.operations + (key to entry.toQueuedOperation()),
                    online = false,
                    refreshError = "Нет связи с ПК",
                    textDraft = if (fromDraft && current.textDraft == text) "" else current.textDraft,
                )
            }
            emitMessage("ПК не в сети — текст в очереди, отправлю сам, когда появится связь")
        } catch (ex: Exception) {
            _ui.update { it.copy(operations = it.operations - key) }
            showError(
                "Не удалось отправить текст",
                "ПК не в сети, и сохранить текст в очередь тоже не получилось.",
                "LD-OUTBOX-01", ex, extra = "Отправка текста на ПК",
            )
        }
    }

    fun uploadFiles(uris: List<Uri>) {
        if (uris.isEmpty()) return
        if (!_ui.value.connected) {
            emitMessage("Сначала подключи телефон к ПК")
            return
        }
        _ui.update { it.copy(tab = HomeTab.TRANSFERS) }
        uris.forEach { uploadFileInternal(it) }
    }

    private fun uploadFileInternal(uri: Uri, nameOverride: String? = null) {
        val key = newGuidN()
        viewModelScope.launch(Dispatchers.IO) {
            val cleanupFiles = mutableListOf<File>()
            var uploadingName = nameOverride ?: "файл"
            var queuedName: String? = null
            var queuedOpenStream: (() -> InputStream)? = null
            try {
                val (queriedName, queriedSize) = queryFileMeta(uri)
                var name = DownloadStore.sanitizeFileName(
                    nameOverride?.takeIf { it.isNotBlank() }
                        ?: queriedName?.takeIf { it.isNotBlank() }
                        ?: uri.lastPathSegment?.substringAfterLast('/')
                        ?: "file",
                )
                uploadingName = name
                val resolver = app.contentResolver
                var length: Long
                var openStream: () -> InputStream
                var sourceTemp: File? = null
                if (queriedSize != null && queriedSize >= 0) {
                    length = queriedSize
                    openStream = {
                        resolver.openInputStream(uri) ?: throw IOException("Не удалось открыть файл")
                    }
                } else {
                    val temp = File(app.cacheDir, "share_$key.bin")
                    cleanupFiles.add(temp)
                    sourceTemp = temp
                    val input = resolver.openInputStream(uri) ?: throw IOException("Не удалось открыть файл")
                    input.use { source -> temp.outputStream().use { target -> source.copyTo(target) } }
                    length = temp.length()
                    openStream = { temp.inputStream() }
                }

                val settings = _ui.value
                if (ImageCompressor.shouldCompress(settings.compressionMode, settings.autoThresholdMb, length)) {
                    val mime = runCatching { resolver.getType(uri) }.getOrNull() ?: DownloadStore.mimeTypeFor(name)
                    if (ImageCompressor.isCompressibleImage(name, mime)) {
                        val compressed = ImageCompressor.compress(app, uri, sourceTemp, name, key)
                        if (compressed != null) {
                            if (compressed.length() < length) {
                                cleanupFiles.add(compressed)
                                name = DownloadStore.sanitizeFileName(ImageCompressor.compressedName(name))
                                uploadingName = name
                                length = compressed.length()
                                openStream = { compressed.inputStream() }
                            } else {
                                compressed.delete()
                            }
                        }
                    }
                }

                queuedName = name
                queuedOpenStream = openStream
                if (!_ui.value.online) {
                    queueUpload(key, name, openStream, uploadingName)
                    return@launch
                }
                val op = LocalOperation(
                    key = key,
                    transferId = key,
                    itemId = key,
                    name = name,
                    direction = "upload",
                    kind = "file",
                    totalBytes = length,
                )
                _ui.update { it.copy(operations = it.operations + (key to op)) }
                val body = ProgressRequestBody(
                    length = length,
                    mediaType = "application/octet-stream".toMediaType(),
                    openStream = openStream,
                    onProgress = { sent -> updateOperation(key) { it.copy(bytes = sent) } },
                )
                val call = api.newUploadCall(key, name, body)
                activeCalls[key] = call
                call.execute().use { response ->
                    val responseText = response.body?.string()
                    if (!response.isSuccessful) throw api.errorFor(response.code, responseText)
                }
                _ui.update { it.copy(operations = it.operations - key) }
                emitMessage("Файл отправлен: $name")
                refreshState()
            } catch (e: UnauthorizedException) {
                _ui.update { it.copy(operations = it.operations - key) }
                handleUnauthorized()
            } catch (e: Exception) {
                val canceled = _ui.value.operations[key] == null || activeCalls[key]?.isCanceled() == true
                if (canceled) {
                    _ui.update { it.copy(operations = it.operations - key) }
                    emitMessage("Отправка отменена")
                } else if (e is ApiException) {
                    _ui.update { it.copy(operations = it.operations - key) }
                    showError(
                        "Не удалось отправить файл",
                        e.message,
                        "LD-UPLOAD-${e.statusCode}",
                        e,
                        extra = "Отправка файла: $uploadingName",
                    )
                } else if (e is IOException) {
                    // PC is offline / unreachable: copy the payload into the durable
                    // outbox and let the retry loop deliver it when the PC is back.
                    val streamOpener = queuedOpenStream
                    if (streamOpener != null && queuedName != null) {
                        queueUpload(key, queuedName, streamOpener, uploadingName)
                    } else {
                        _ui.update { it.copy(operations = it.operations - key) }
                        showError(
                            "Не удалось отправить файл",
                            "Файл не ушёл на ПК. Проверь, что телефон в той же Wi‑Fi, и попробуй снова.",
                            networkErrorCode(e), e, extra = "Отправка файла: $uploadingName",
                        )
                    }
                } else {
                    _ui.update { it.copy(operations = it.operations - key) }
                    showError(
                        "Не удалось отправить файл",
                        e.message ?: "Не получилось подготовить файл к отправке.",
                        "LD-FILE-01", e, extra = "Отправка файла: $uploadingName",
                    )
                }
            } finally {
                activeCalls.remove(key)
                cleanupFiles.forEach { runCatching { it.delete() } }
            }
        }
    }

    private fun queueUpload(key: String, name: String, openStream: () -> InputStream, uploadingName: String) {
        try {
            val entry = outbox.saveFile(key, name, openStream)
            _ui.update { current ->
                current.copy(
                    operations = current.operations + (key to entry.toQueuedOperation()),
                    online = false,
                    refreshError = "Нет связи с ПК",
                )
            }
            emitMessage("ПК не в сети — файл в очереди, отправлю сам, когда появится связь")
        } catch (ex: Exception) {
            _ui.update { it.copy(operations = it.operations - key) }
            showError(
                "Не удалось отправить файл",
                "ПК не в сети, и поставить файл в очередь тоже не получилось.",
                "LD-OUTBOX-01", ex, extra = "Отправка файла: $uploadingName",
            )
        }
    }

    private fun queryFileMeta(uri: Uri): Pair<String?, Long?> {
        var name: String? = null
        var size: Long? = null
        try {
            app.contentResolver.query(
                uri,
                arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE),
                null,
                null,
                null,
            )?.use { cursor ->
                if (cursor.moveToFirst()) {
                    val nameIndex = cursor.getColumnIndex(OpenableColumns.DISPLAY_NAME)
                    val sizeIndex = cursor.getColumnIndex(OpenableColumns.SIZE)
                    if (nameIndex >= 0 && !cursor.isNull(nameIndex)) name = cursor.getString(nameIndex)
                    if (sizeIndex >= 0 && !cursor.isNull(sizeIndex)) size = cursor.getLong(sizeIndex)
                }
            }
        } catch (_: Exception) {
            // Some share providers do not support queries; fall back to stream length.
        }
        return name to size
    }

    // ---------------------------------------------------------------------
    // Outbox: deliver queued uploads once the PC is reachable again
    // ---------------------------------------------------------------------

    private fun scheduleOutboxDrain() {
        if (!_ui.value.connected) return
        if (drainJob?.isActive == true) return
        if (_ui.value.operations.values.none { it.queued }) return
        drainJob = viewModelScope.launch(Dispatchers.IO) {
            try {
                drainOutbox()
            } catch (_: Exception) {
                // Never let a background retry take the app down; the next refresh retries again.
            }
        }
    }

    private suspend fun drainOutbox() {
        var sentAny = false
        drainMutex.withLock {
            val entries = runCatching { outbox.list() }.getOrDefault(emptyList())
            if (entries.isEmpty()) return@withLock
            ensureQueuedOperations(entries)
            for (entry in entries) {
                if (!currentCoroutineContext().isActive || !_ui.value.connected) break
                val op = _ui.value.operations[entry.key] ?: continue
                if (!op.queued) continue
                when (trySendQueued(entry)) {
                    QueuedSendOutcome.Sent -> {
                        sentAny = true
                        runCatching { outbox.delete(entry.key) }
                        _ui.update { it.copy(operations = it.operations - entry.key) }
                        emitMessage(if (entry.isText) "Текст отправлен на ПК" else "Файл отправлен: ${entry.name}")
                    }
                    QueuedSendOutcome.Offline -> {
                        _ui.update { it.copy(online = false, refreshError = "Нет связи с ПК") }
                        break
                    }
                    QueuedSendOutcome.Unauthorized -> {
                        handleUnauthorized()
                        break
                    }
                    QueuedSendOutcome.Failed -> {
                        runCatching { outbox.delete(entry.key) }
                        _ui.update { it.copy(operations = it.operations - entry.key) }
                    }
                }
            }
        }
        if (sentAny && _ui.value.connected && _ui.value.online) refreshState()
    }

    private fun trySendQueued(entry: OutboxEntry): QueuedSendOutcome {
        val key = entry.key
        val payload = outbox.payloadFile(key)
        if (!payload.exists()) {
            showError(
                "Не удалось отправить", "Сохранённый в очереди файл пропал.",
                "LD-OUTBOX-02", host = _ui.value.baseUrl,
            )
            return QueuedSendOutcome.Failed
        }
        try {
            val body = ProgressRequestBody(
                length = entry.size,
                mediaType = if (entry.isText) "text/plain; charset=utf-8".toMediaType() else "application/octet-stream".toMediaType(),
                openStream = { payload.inputStream() },
                onProgress = { sent -> updateOperation(key) { it.copy(bytes = sent) } },
            )
            val call = if (entry.isText) api.newTextCall(key, entry.title, body) else api.newUploadCall(key, entry.name, body)
            activeCalls[key] = call
            call.execute().use { response ->
                val responseText = response.body?.string()
                if (!response.isSuccessful) throw api.errorFor(response.code, responseText)
            }
            return QueuedSendOutcome.Sent
        } catch (e: UnauthorizedException) {
            return QueuedSendOutcome.Unauthorized
        } catch (e: java.io.FileNotFoundException) {
            showError(
                "Не удалось отправить файл", "Файл из очереди больше недоступен.",
                "LD-OUTBOX-02", e, extra = "Отправка из очереди: ${entry.name}",
            )
            return QueuedSendOutcome.Failed
        } catch (e: ApiException) {
            // 409 means the earlier attempt actually reached the PC and only its response
            // was lost — the queued item is already there, so treat it as delivered.
            if (e.statusCode == 409) return QueuedSendOutcome.Sent
            _ui.update { it.copy(operations = it.operations - key) }
            showError(
                if (entry.isText) "Не удалось отправить текст" else "Не удалось отправить файл",
                e.message, if (entry.isText) "LD-TEXT-${e.statusCode}" else "LD-UPLOAD-${e.statusCode}",
                e, extra = "Отправка из очереди: ${entry.name}",
            )
            return QueuedSendOutcome.Failed
        } catch (e: IOException) {
            // Still offline (or the PC restarted mid-upload): keep the payload and retry later.
            updateOperation(key) { it.copy(bytes = 0L, bytesPerSecond = 0.0, queued = true) }
            return QueuedSendOutcome.Offline
        } catch (e: Exception) {
            _ui.update { it.copy(operations = it.operations - key) }
            showError(
                if (entry.isText) "Не удалось отправить текст" else "Не удалось отправить файл",
                e.message ?: "Не получилось отправить сохранённое в очереди.",
                "LD-OUTBOX-01", e, extra = "Отправка из очереди: ${entry.name}",
            )
            return QueuedSendOutcome.Failed
        } finally {
            activeCalls.remove(key)
        }
    }

    // ---------------------------------------------------------------------
    // Downloads and cancellation
    // ---------------------------------------------------------------------

    fun downloadItem(item: PhoneItem) {
        if (!item.fromPc) return
        val key = "download:${item.id}"
        if (_ui.value.operations.containsKey(key)) return
        val op = LocalOperation(
            key = key,
            transferId = null,
            itemId = item.id,
            name = item.name,
            direction = "download",
            kind = item.kind,
            totalBytes = item.size,
        )
        _ui.update { it.copy(operations = it.operations + (key to op)) }
        viewModelScope.launch(Dispatchers.IO) {
            var handle: DownloadHandle? = null
            var call: Call? = null
            try {
                val dest = downloadStore.open(item.name, item.kind)
                handle = dest
                call = api.newDownloadCall(item.id)
                activeCalls[key] = call
                call.execute().use { response ->
                    if (!response.isSuccessful) {
                        throw api.errorFor(response.code, response.body?.string())
                    }
                    val body = response.body ?: throw IOException("Пустой ответ ПК")
                    val total = body.contentLength().takeIf { it >= 0 } ?: item.size
                    updateOperation(key) { it.copy(totalBytes = total) }
                    val input = body.byteStream()
                    val buffer = ByteArray(64 * 1024)
                    var bytes = 0L
                    var lastReport = 0L
                    val startedNs = System.nanoTime()
                    while (true) {
                        val read = input.read(buffer)
                        if (read == -1) break
                        if (read == 0) continue
                        dest.output.write(buffer, 0, read)
                        bytes += read
                        val now = System.nanoTime()
                        if (now - lastReport >= 120_000_000L) {
                            lastReport = now
                            val speed = bytes / ((now - startedNs) / 1_000_000_000.0)
                            updateOperation(key) { it.copy(bytes = bytes, bytesPerSecond = speed) }
                        }
                    }
                    if (total >= 0 && bytes != total) throw IOException("Файл скачан не полностью")
                    val elapsed = (System.nanoTime() - startedNs) / 1_000_000_000.0
                    updateOperation(key) {
                        it.copy(
                            bytes = bytes,
                            totalBytes = if (total > 0) total else bytes,
                            bytesPerSecond = if (elapsed > 0) bytes / elapsed else 0.0,
                        )
                    }
                }
                downloadStore.commit(dest)
                handle = null
                _ui.update { it.copy(operations = it.operations - key) }
                emitMessage(
                    when {
                        dest.isImage -> "Сохранено в галерею · EasyLocalDrop"
                        item.isText -> "TXT сохранён в Download/EasyLocalDrop"
                        else -> "Файл сохранён в Download/EasyLocalDrop"
                    },
                )
                refreshState()
            } catch (e: UnauthorizedException) {
                handle?.let { runCatching { downloadStore.abort(it) } }
                _ui.update { it.copy(operations = it.operations - key) }
                handleUnauthorized()
            } catch (e: Exception) {
                handle?.let { runCatching { downloadStore.abort(it) } }
                val canceled = _ui.value.operations[key] == null || call?.isCanceled() == true
                _ui.update { it.copy(operations = it.operations - key) }
                if (canceled) {
                    emitMessage("Скачивание отменено")
                } else if (e is ApiException) {
                    showError("Не удалось скачать файл", e.message, "LD-DOWNLOAD-${e.statusCode}", e, extra = "Скачивание: ${item.name}")
                } else if (e is IOException) {
                    showError(
                        "Не удалось скачать файл",
                        "Файл не скачался полностью. Проверь связь с ПК и попробуй снова — недокачанный файл уже удалён.",
                        networkErrorCode(e), e, extra = "Скачивание: ${item.name}",
                    )
                } else {
                    showError(
                        "Не удалось сохранить файл",
                        e.message ?: "На телефоне не нашлось места или доступа для сохранения файла.",
                        "LD-DOWNLOAD-01", e, extra = "Скачивание: ${item.name}",
                    )
                }
            } finally {
                activeCalls.remove(key)
                handle?.let { runCatching { downloadStore.abort(it) } }
            }
        }
    }

    fun cancelTransfer(id: String) {
        val state = _ui.value
        val serverTransfer = state.transfers.firstOrNull { it.id == id }
        val localOp = state.operations.values.firstOrNull { op ->
            op.transferId == id || op.key == id ||
                (serverTransfer != null && op.itemId == serverTransfer.itemId && op.direction == serverTransfer.direction)
        }
        val serverId = serverTransfer?.id ?: localOp?.transferId
        val wasQueued = localOp?.queued == true
        localOp?.let { op ->
            activeCalls[op.key]?.cancel()
            _ui.update { it.copy(operations = it.operations - op.key) }
            if (op.queued) {
                viewModelScope.launch(Dispatchers.IO) { runCatching { outbox.delete(op.key) } }
            }
        }
        viewModelScope.launch(Dispatchers.IO) {
            if (serverId != null && !wasQueued) {
                try {
                    api.cancelTransfer(serverId)
                } catch (e: UnauthorizedException) {
                    handleUnauthorized()
                } catch (_: Exception) {
                    // The transfer may have just finished; the next state refresh settles the UI.
                }
            }
            refreshState()
        }
    }

    private fun updateOperation(key: String, transform: (LocalOperation) -> LocalOperation) {
        _ui.update { state ->
            val op = state.operations[key] ?: return@update state
            state.copy(operations = state.operations + (key to transform(op)))
        }
    }

    override fun onCleared() {
        discovery.stop()
        pairPollJob?.cancel()
        stopSync()
        cancelActiveCalls()
        super.onCleared()
    }
}
