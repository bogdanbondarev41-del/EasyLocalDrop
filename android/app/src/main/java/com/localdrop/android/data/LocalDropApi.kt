package com.localdrop.android.data

import okhttp3.Call
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import okio.BufferedSink
import org.json.JSONException
import org.json.JSONObject
import java.io.IOException
import java.io.InputStream
import java.util.concurrent.TimeUnit

data class ApiSession(val baseUrl: String, val token: String)

class PairingException(message: String) : Exception(message)

class PairingEndpointMissingException : Exception("Pairing API is not available")

class ApiException(val statusCode: Int, override val message: String) : IOException(message)

class UnauthorizedException(message: String) : IOException(message)

class ProgressRequestBody(
    private val length: Long,
    private val mediaType: MediaType?,
    private val openStream: () -> InputStream,
    private val onProgress: (Long) -> Unit,
) : RequestBody() {
    override fun contentLength(): Long = length
    override fun contentType(): MediaType? = mediaType

    override fun writeTo(sink: BufferedSink) {
        openStream().use { input ->
            val buffer = ByteArray(64 * 1024)
            var sent = 0L
            var lastReport = 0L
            while (true) {
                val read = input.read(buffer)
                if (read == -1) break
                if (read == 0) continue
                sink.write(buffer, 0, read)
                sent += read
                val now = System.nanoTime()
                if (now - lastReport >= 120_000_000L || sent == length) {
                    lastReport = now
                    onProgress(sent)
                }
            }
        }
    }
}

class LocalDropApi {
    private val client = OkHttpClient.Builder()
        .followRedirects(false)
        .followSslRedirects(false)
        .connectTimeout(5, TimeUnit.SECONDS)
        .readTimeout(35, TimeUnit.SECONDS)
        .writeTimeout(30, TimeUnit.SECONDS)
        .retryOnConnectionFailure(true)
        .build()

    @Volatile
    private var session: ApiSession? = null

    @Volatile
    private var eventCall: Call? = null

    fun setSession(session: ApiSession?) {
        this.session = session
    }

    fun currentSession(): ApiSession? = session

    fun pair(rawLink: String): ApiSession {
        val link = rawLink.trim()
        val url = link.toHttpUrlOrNull()
            ?: throw PairingException("Это не ссылка. Вставь ссылку из QR-кода на ПК")
        if (url.scheme != "http" && url.scheme != "https") {
            throw PairingException("Нужна HTTP-ссылка из QR-кода на ПК")
        }
        val path = url.encodedPath.trimEnd('/')
        val isPair = path.startsWith("/p/") && path.length > 3
        val isHandoff = path.startsWith("/handoff/") && path.length > 9
        if (!isPair && !isHandoff) {
            throw PairingException("Нужна ссылка из QR-кода вида http://…/p/…")
        }

        val request = Request.Builder()
            .url(url)
            .header("User-Agent", USER_AGENT)
            .header("Accept", "text/html,application/xhtml+xml")
            .get()
            .build()
        val response = client.newCall(request).execute()
        response.use {
            val code = it.code
            if (code == 410) {
                throw PairingException("QR-код просрочен или уже использован. Обнови его на ПК и отсканируй заново")
            }
            if (code == 404) {
                throw PairingException("ПК не узнал эту ссылку. Открой свежий QR-код в окне EasyLocalDrop")
            }
            if (code in 300..399) {
                val cookie = it.headers("Set-Cookie").firstOrNull { value ->
                    value.trimStart().startsWith("ld_session=")
                } ?: throw PairingException("ПК не выдал сессию. Проверь адрес и попробуй ещё раз")
                val token = cookie.substringAfter("ld_session=").substringBefore(';').trim().trim('"')
                if (token.isEmpty()) {
                    throw PairingException("ПК выдал пустую сессию. Попробуй новый QR-код")
                }
                val base = url.newBuilder()
                    .encodedPath("/")
                    .query(null)
                    .fragment(null)
                    .build()
                    .toString()
                    .trimEnd('/')
                return ApiSession(base, token)
            }
            if (code == 200) {
                throw PairingException("Эта ссылка открывает страницу, а не подключает приложение. Нужна ссылка из QR-кода")
            }
            throw PairingException(parseErrorBody(it.body?.string()) ?: "Не удалось подключиться (код $code)")
        }
    }

    fun health(baseUrl: String): PcHealth {
        val url = publicUrl(baseUrl, "health")
        val request = Request.Builder()
            .url(url)
            .header("User-Agent", USER_AGENT)
            .get()
            .build()
        client.newCall(request).execute().use { response ->
            val body = response.body?.string()
            if (!response.isSuccessful) {
                throw PairingException("По адресу отвечает не EasyLocalDrop (код ${response.code})")
            }
            val obj = try {
                JSONObject(body ?: "")
            } catch (_: JSONException) {
                throw PairingException("По адресу отвечает не EasyLocalDrop")
            }
            if (!obj.optBoolean("ok", false)) throw PairingException("По адресу отвечает не EasyLocalDrop")
            val name = obj.optString("name")
            return PcHealth(
                name = name,
                version = obj.optString("version"),
                pcName = obj.optString("pcName").ifBlank { "Компьютер" },
                confirmPairing = obj.optBoolean("confirmPairing", true),
                isEasyLocalDrop = name == "EasyLocalDrop",
            )
        }
    }

    fun requestPairing(baseUrl: String, code: String?, deviceName: String): PairingStart {
        val payload = JSONObject().apply {
            put("deviceName", deviceName)
            if (!code.isNullOrBlank()) put("code", code)
        }.toString().toByteArray(Charsets.UTF_8)
        val request = Request.Builder()
            .url(publicUrl(baseUrl, "api/pair/request"))
            .header("User-Agent", USER_AGENT)
            .post(payload.toRequestBody("application/json; charset=utf-8".toMediaType()))
            .build()
        client.newCall(request).execute().use { response ->
            val body = response.body?.string()
            if (response.code == 404 || response.code == 405) throw PairingEndpointMissingException()
            if (!response.isSuccessful) {
                val fallback = when (response.code) {
                    410 -> "QR-код просрочен или уже использован. Обнови его на ПК и отсканируй заново"
                    413 -> "Запрос подключения слишком большой"
                    else -> "ПК не принял запрос подключения (код ${response.code})"
                }
                throw PairingException(parseErrorBody(body) ?: fallback)
            }
            val obj = try {
                JSONObject(body ?: "")
            } catch (_: JSONException) {
                throw PairingException("ПК вернул непонятный ответ на запрос подключения")
            }
            when (obj.optString("status")) {
                "approved" -> {
                    val token = obj.optString("token")
                    if (token.isBlank()) throw PairingException("ПК не выдал сессию подключения")
                    return PairingStart.Approved(
                        session = ApiSession(baseUrl, token),
                        pcName = obj.optString("pcName").ifBlank { "Компьютер" },
                    )
                }
                "pending" -> {
                    val requestId = obj.optString("requestId")
                    val secret = obj.optString("secret")
                    if (requestId.isBlank() || secret.isBlank()) {
                        throw PairingException("ПК вернул неполный запрос подключения")
                    }
                    return PairingStart.Pending(
                        baseUrl = baseUrl,
                        requestId = requestId,
                        secret = secret,
                        pcName = obj.optString("pcName").ifBlank { "Компьютер" },
                        expiresAt = parseTimestamp(obj.optString("expiresAt"))?.toEpochMilli() ?: 0L,
                        deviceName = deviceName,
                    )
                }
                else -> throw PairingException("ПК неожиданно ответил: ${obj.optString("status")}")
            }
        }
    }

    fun pollPairing(baseUrl: String, requestId: String, secret: String): PairingPoll {
        val url = publicUrl(
            baseUrl,
            "api/pair/status",
            mapOf("id" to requestId, "secret" to secret),
        )
        val request = Request.Builder()
            .url(url)
            .header("User-Agent", USER_AGENT)
            .get()
            .build()
        client.newCall(request).execute().use { response ->
            val body = response.body?.string()
            if (response.code == 404) {
                throw PairingException("Запрос на подключение устарел. Получи новый QR на ПК или введи IP снова")
            }
            if (!response.isSuccessful) {
                throw PairingException(parseErrorBody(body) ?: "Не удалось узнать статус подключения (код ${response.code})")
            }
            val obj = try {
                JSONObject(body ?: "")
            } catch (_: JSONException) {
                throw PairingException("ПК вернул непонятный статус подключения")
            }
            return PairingPoll(
                status = obj.optString("status"),
                token = if (obj.isNull("token")) null else obj.optString("token").takeIf { it.isNotBlank() },
                deviceId = if (obj.isNull("deviceId")) null else obj.optString("deviceId").takeIf { it.isNotBlank() },
                expiresAt = parseTimestamp(obj.optString("expiresAt"))?.toEpochMilli() ?: 0L,
            )
        }
    }

    private fun publicUrl(baseUrl: String, path: String, query: Map<String, String?> = emptyMap()): HttpUrl {
        val base = baseUrl.toHttpUrlOrNull() ?: throw PairingException("Некорректный адрес ПК")
        val builder = base.newBuilder().addPathSegments(path.trimStart('/'))
        for ((key, value) in query) if (value != null) builder.addQueryParameter(key, value)
        return builder.build()
    }

    private fun authUrl(path: String, query: Map<String, String?> = emptyMap()): HttpUrl {
        val active = session ?: throw ApiException(0, "Нет подключения к ПК")
        val base = active.baseUrl.toHttpUrlOrNull() ?: throw ApiException(0, "Некорректный адрес ПК")
        val builder = base.newBuilder().addPathSegments(path.trimStart('/'))
        for ((key, value) in query) {
            if (value != null) builder.addQueryParameter(key, value)
        }
        return builder.build()
    }

    private fun authRequest(path: String, query: Map<String, String?> = emptyMap()): Request.Builder {
        val active = session ?: throw ApiException(0, "Нет подключения к ПК")
        return Request.Builder()
            .url(authUrl(path, query))
            .header("User-Agent", USER_AGENT)
            .header("Cookie", "ld_session=${active.token}")
    }

    fun errorFor(code: Int, body: String?): IOException {
        val detail = parseErrorBody(body)
        if (code == 401) {
            return UnauthorizedException(detail ?: "Доступ отозван, отсканируйте новый QR")
        }
        val fallback = when (code) {
            404 -> "ПК не нашёл этот материал"
            409 -> "На ПК возник конфликт имён"
            411 -> "ПК не получил размер файла"
            403 -> "ПК отклонил запрос"
            else -> "Ошибка связи с ПК (код $code)"
        }
        return ApiException(code, detail ?: fallback)
    }

    private fun executeJson(request: Request): String {
        client.newCall(request).execute().use { response ->
            val body = response.body?.string()
            if (!response.isSuccessful) throw errorFor(response.code, body)
            return body ?: ""
        }
    }

    fun getState(): PhoneState {
        val request = authRequest("api/state").get().build()
        return parsePhoneState(executeJson(request))
    }

    fun getTextPreview(itemId: String): TextPreview {
        val request = authRequest("api/items/$itemId/text").get().build()
        return parseTextPreview(executeJson(request))
    }

    fun newDownloadCall(itemId: String): Call {
        val request = authRequest("api/items/$itemId/download").get().build()
        return client.newCall(request)
    }

    fun newUploadCall(id: String, name: String, body: RequestBody): Call {
        val request = authRequest("api/upload", mapOf("id" to id, "name" to name))
            .header("X-LocalDrop-Client", "web")
            .post(body)
            .build()
        return client.newCall(request)
    }

    fun newTextCall(id: String, title: String?, body: RequestBody): Call {
        val request = authRequest("api/text", mapOf("id" to id, "title" to title))
            .header("X-LocalDrop-Client", "web")
            .post(body)
            .build()
        return client.newCall(request)
    }

    fun cancelTransfer(transferId: String) {
        val request = authRequest("api/transfers/$transferId/cancel")
            .header("X-LocalDrop-Client", "web")
            .post(ByteArray(0).toRequestBody(null))
            .build()
        executeJson(request)
    }

    /**
     * Tells the PC to forget this phone; called when the user disconnects from the phone side.
     * Takes the session explicitly so the local session can already be cleared (no race with re-pairing).
     */
    fun disconnectSelf(session: ApiSession) {
        val base = session.baseUrl.toHttpUrlOrNull() ?: return
        val request = Request.Builder()
            .url(base.newBuilder().addPathSegments("api/disconnect").build())
            .header("User-Agent", USER_AGENT)
            .header("Cookie", "ld_session=${session.token}")
            .header("X-LocalDrop-Client", "web")
            .post(ByteArray(0).toRequestBody(null))
            .build()
        executeJson(request)
    }

    fun streamEvents(onChanged: () -> Unit, onOpen: () -> Unit) {
        val request = authRequest("api/events")
            .header("Accept", "text/event-stream")
            .get()
            .build()
        val call = client.newCall(request)
        eventCall = call
        try {
            call.execute().use { response ->
                if (!response.isSuccessful) {
                    throw errorFor(response.code, response.body?.string())
                }
                onOpen()
                val source = response.body?.source() ?: throw IOException("Пустой поток событий")
                var eventName: String? = null
                while (!call.isCanceled()) {
                    val line = source.readUtf8Line() ?: break
                    when {
                        line.startsWith("event:") -> eventName = line.substringAfter("event:").trim()
                        line.isBlank() -> {
                            if (eventName == "changed") onChanged()
                            eventName = null
                        }
                    }
                }
            }
        } finally {
            if (eventCall === call) eventCall = null
        }
    }

    fun cancelEvents() {
        eventCall?.cancel()
    }

    companion object {
        val USER_AGENT: String
            get() {
                val release = android.os.Build.VERSION.RELEASE ?: "unknown"
                val maker = (android.os.Build.MANUFACTURER ?: "Android")
                    .replaceFirstChar { if (it.isLowerCase()) it.titlecase() else it.toString() }
                val model = android.os.Build.MODEL ?: "device"
                val build = android.os.Build.ID ?: "unknown"
                return "EasyLocalDrop-Android/1.1 (Android $release; $maker $model Build/$build)"
            }

        fun deviceDisplayName(): String {
            val maker = android.os.Build.MANUFACTURER?.trim().orEmpty()
            val model = android.os.Build.MODEL?.trim().orEmpty()
            if (model.isBlank()) return "Android-телефон"
            val makerTitle = maker.replaceFirstChar { if (it.isLowerCase()) it.titlecase() else it.toString() }
            val name = if (maker.isBlank() || model.startsWith(maker, ignoreCase = true)) {
                model
            } else {
                "$makerTitle $model"
            }
            return name.take(40)
        }

        fun normalizeHostInput(raw: String, defaultPort: Int = 17654): String? {
            var input = raw.trim()
            if (input.isEmpty()) return null
            var scheme = "http"
            if (input.startsWith("http://")) {
                input = input.removePrefix("http://")
            } else if (input.startsWith("https://")) {
                scheme = "https"
                input = input.removePrefix("https://")
            }
            val authority = input.substringBefore('/').substringBefore('?').substringBefore('#')
            if (authority.isBlank()) return null
            var host = authority
            var port = defaultPort
            if (authority.startsWith("[")) {
                val close = authority.indexOf(']')
                if (close < 0) return null
                host = authority.substring(0, close + 1)
                val rest = authority.substring(close + 1)
                if (rest.startsWith(":")) {
                    port = rest.substring(1).toIntOrNull() ?: return null
                }
            } else if (authority.count { it == ':' } == 1) {
                host = authority.substringBefore(':')
                port = authority.substringAfter(':').toIntOrNull() ?: return null
            } else if (authority.contains(':')) {
                return null
            }
            if (host.isBlank() || port !in 1..65535) return null
            val parsed = "$scheme://$host:$port".toHttpUrlOrNull() ?: return null
            return parsed.newBuilder().encodedPath("/").query(null).fragment(null).build().toString().trimEnd('/')
        }
    }
}

private fun ByteArray.toRequestBody(contentType: MediaType?): RequestBody =
    object : RequestBody() {
        override fun contentType(): MediaType? = contentType
        override fun contentLength(): Long = size.toLong()
        override fun writeTo(sink: BufferedSink) {
            sink.write(this@toRequestBody)
        }
    }
