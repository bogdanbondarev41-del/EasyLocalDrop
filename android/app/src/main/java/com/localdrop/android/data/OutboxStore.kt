package com.localdrop.android.data

import android.content.Context
import org.json.JSONObject
import java.io.File
import java.io.InputStream

/**
 * One outgoing item that could not be delivered because the PC was offline.
 * The payload is stored on disk so the queue survives app restarts and process death.
 */
data class OutboxEntry(
    val key: String,
    val kind: String,
    val name: String,
    val title: String?,
    val size: Long,
    val createdAt: Long,
) {
    val isText: Boolean get() = kind == "text"
}

/**
 * Durable outbox for "На ПК" sends. Each entry is two files:
 *   <key>.json — metadata, <key>.bin — exact request body (UTF-8 text or file bytes).
 * Metadata is written last, so a half-written payload is never listed as ready to send.
 */
class OutboxStore(context: Context) {
    private val dir = File(context.filesDir, "outbox")

    @Synchronized
    fun list(): List<OutboxEntry> {
        if (!dir.isDirectory) return emptyList()
        val result = mutableListOf<OutboxEntry>()
        dir.listFiles { f -> f.isFile && f.name.endsWith(".json") }?.forEach { file ->
            val entry = runCatching { parse(file) }.getOrNull()
            if (entry == null || !payloadFile(entry.key).exists()) {
                runCatching { file.delete() }
            } else {
                result.add(entry)
            }
        }
        return result.sortedBy { it.createdAt }
    }

    @Synchronized
    fun saveText(key: String, text: String, title: String?): OutboxEntry {
        ensureDir()
        val bytes = text.toByteArray(Charsets.UTF_8)
        val cleanTitle = title?.takeIf { it.isNotBlank() }
        val entry = OutboxEntry(
            key = key,
            kind = "text",
            name = cleanTitle ?: "Текст",
            title = cleanTitle,
            size = bytes.size.toLong(),
            createdAt = System.currentTimeMillis(),
        )
        writeAtomically(payloadFile(key), bytes)
        writeMeta(entry)
        return entry
    }

    @Synchronized
    fun saveFile(key: String, name: String, openStream: () -> InputStream): OutboxEntry {
        ensureDir()
        val payload = payloadFile(key)
        val temp = File(dir, "$key.bin.tmp")
        var total = 0L
        try {
            openStream().use { input ->
                temp.outputStream().use { output ->
                    val buffer = ByteArray(64 * 1024)
                    while (true) {
                        val read = input.read(buffer)
                        if (read == -1) break
                        if (read == 0) continue
                        output.write(buffer, 0, read)
                        total += read
                    }
                }
            }
            if (payload.exists()) payload.delete()
            if (!temp.renameTo(payload)) {
                temp.copyTo(payload, overwrite = true)
                temp.delete()
            }
        } catch (e: Exception) {
            runCatching { temp.delete() }
            throw e
        }
        // Use the real number of copied bytes, not the provider's estimate: Content-Length
        // must match the body exactly or the PC rejects the retry.
        val entry = OutboxEntry(
            key = key,
            kind = "file",
            name = name,
            title = null,
            size = total,
            createdAt = System.currentTimeMillis(),
        )
        writeMeta(entry)
        return entry
    }

    @Synchronized
    fun readText(key: String): String = payloadFile(key).readBytes().toString(Charsets.UTF_8)

    @Synchronized
    fun payloadFile(key: String): File = File(dir, "$key.bin")

    @Synchronized
    fun delete(key: String) {
        runCatching { metaFile(key).delete() }
        runCatching { payloadFile(key).delete() }
    }

    private fun metaFile(key: String) = File(dir, "$key.json")

    private fun ensureDir() {
        if (!dir.isDirectory) dir.mkdirs()
    }

    private fun writeMeta(entry: OutboxEntry) {
        val json = JSONObject()
            .put("key", entry.key)
            .put("kind", entry.kind)
            .put("name", entry.name)
            .put("title", entry.title ?: JSONObject.NULL)
            .put("size", entry.size)
            .put("createdAt", entry.createdAt)
            .toString()
        writeAtomically(metaFile(entry.key), json.toByteArray(Charsets.UTF_8))
    }

    private fun parse(file: File): OutboxEntry? {
        val obj = JSONObject(file.readText(Charsets.UTF_8))
        val key = obj.optString("key").trim()
        if (key.isEmpty()) return null
        val kind = obj.optString("kind")
        if (kind != "text" && kind != "file") return null
        val title = if (obj.isNull("title")) null else obj.optString("title").takeIf { it.isNotBlank() }
        return OutboxEntry(
            key = key,
            kind = kind,
            name = obj.optString("name").ifBlank { if (kind == "text") "Текст" else "Файл" },
            title = title,
            size = obj.optLong("size", 0L).coerceAtLeast(0L),
            createdAt = obj.optLong("createdAt", 0L),
        )
    }

    private fun writeAtomically(target: File, bytes: ByteArray) {
        val temp = File(dir, target.name + ".tmp")
        temp.writeBytes(bytes)
        if (target.exists()) target.delete()
        if (!temp.renameTo(target)) {
            temp.copyTo(target, overwrite = true)
            temp.delete()
        }
    }
}
