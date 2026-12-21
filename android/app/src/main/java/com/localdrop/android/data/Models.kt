package com.localdrop.android.data

import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant
import java.time.OffsetDateTime

data class PhoneItem(
    val id: String,
    val kind: String,
    val fromPc: Boolean,
    val name: String,
    val size: Long,
    val snippet: String?,
    val createdAt: String,
    val downloadedAt: String?,
    val available: Boolean,
    val active: Boolean,
) {
    val isText: Boolean get() = kind == "text"
    val createdInstant: Instant? get() = parseTimestamp(createdAt)
}

data class PhoneTransfer(
    val id: String,
    val itemId: String,
    val name: String,
    val direction: String,
    val kind: String,
    val bytes: Long,
    val totalBytes: Long,
    val bytesPerSecond: Double,
    val startedAt: String,
) {
    val isUpload: Boolean get() = direction == "upload"
    val isDownload: Boolean get() = direction == "download"
}

data class PhoneState(
    val deviceId: String,
    val deviceName: String,
    val pcName: String,
    val items: List<PhoneItem>,
    val transfers: List<PhoneTransfer>,
    val now: Long,
)

data class TextPreview(
    val id: String,
    val name: String,
    val size: Long,
    val preview: String,
    val truncated: Boolean,
    val previewChars: Int,
)

data class PcHealth(
    val name: String,
    val version: String,
    val pcName: String,
    val confirmPairing: Boolean,
    val isEasyLocalDrop: Boolean,
)

sealed interface PairingStart {
    data class Approved(val session: ApiSession, val pcName: String) : PairingStart
    data class Pending(
        val baseUrl: String,
        val requestId: String,
        val secret: String,
        val pcName: String,
        val expiresAt: Long,
        val deviceName: String,
    ) : PairingStart
}

data class PairingPoll(
    val status: String,
    val token: String?,
    val deviceId: String?,
    val expiresAt: Long,
)

fun parseTimestamp(value: String?): Instant? {
    if (value.isNullOrBlank()) return null
    return runCatching { OffsetDateTime.parse(value).toInstant() }.getOrNull()
}

private fun JSONObject.strOrNull(name: String): String? =
    if (!has(name) || isNull(name)) null else optString(name)

private fun JSONObject.objOrNull(name: String): JSONObject? =
    if (!has(name) || isNull(name)) null else optJSONObject(name)

private fun JSONArray.objects(): List<JSONObject> =
    (0 until length()).mapNotNull { optJSONObject(it) }

fun parsePhoneState(json: String): PhoneState {
    val root = JSONObject(json)
    val items = (root.optJSONArray("items") ?: JSONArray()).objects().map { item ->
        PhoneItem(
            id = item.optString("id"),
            kind = item.optString("kind"),
            fromPc = item.optBoolean("fromPc", false),
            name = item.optString("name"),
            size = item.optLong("size", 0L),
            snippet = item.strOrNull("snippet"),
            createdAt = item.optString("createdAt"),
            downloadedAt = item.strOrNull("downloadedAt"),
            available = item.optBoolean("available", true),
            active = item.optBoolean("active", false),
        )
    }
    val transfers = (root.optJSONArray("transfers") ?: JSONArray()).objects().map { transfer ->
        PhoneTransfer(
            id = transfer.optString("id"),
            itemId = transfer.optString("itemId"),
            name = transfer.optString("name"),
            direction = transfer.optString("direction"),
            kind = transfer.optString("kind"),
            bytes = transfer.optLong("bytes", 0L),
            totalBytes = transfer.optLong("totalBytes", 0L),
            bytesPerSecond = transfer.optDouble("bytesPerSecond", 0.0),
            startedAt = transfer.optString("startedAt"),
        )
    }
    return PhoneState(
        deviceId = root.optString("deviceId"),
        deviceName = root.optString("deviceName"),
        pcName = root.optString("pcName"),
        items = items,
        transfers = transfers,
        now = root.optLong("now", 0L),
    )
}

fun parseTextPreview(json: String): TextPreview {
    val root = JSONObject(json)
    return TextPreview(
        id = root.optString("id"),
        name = root.optString("name"),
        size = root.optLong("size", 0L),
        preview = root.optString("preview"),
        truncated = root.optBoolean("truncated", false),
        previewChars = root.optInt("previewChars", root.optString("preview").length),
    )
}

fun parseErrorBody(body: String?): String? {
    if (body.isNullOrBlank()) return null
    return runCatching { JSONObject(body).strOrNull("error") }.getOrNull()?.takeIf { it.isNotBlank() }
}
