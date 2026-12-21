package com.localdrop.android.data

import android.content.ContentResolver
import android.content.ContentValues
import android.content.Context
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.webkit.MimeTypeMap
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.OutputStream

data class DownloadHandle(
    val uri: Uri?,
    val file: File?,
    val output: OutputStream,
    val isImage: Boolean,
    val isLegacy: Boolean,
    val finalName: String,
)

class DownloadStore(private val context: Context) {
    private val resolver: ContentResolver get() = context.contentResolver

    fun open(name: String, kind: String): DownloadHandle {
        val safe = sanitizeFileName(name.ifBlank { "file" })
        val fileName = if (kind == "text" && !safe.endsWith(".txt", ignoreCase = true)) {
            "$safe.txt"
        } else {
            safe
        }
        val mime = if (kind == "text") "text/plain" else mimeTypeFor(fileName)
        val isImage = kind != "text" && mime.startsWith("image/")

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            val values = ContentValues().apply {
                put(MediaStore.MediaColumns.DISPLAY_NAME, fileName)
                put(MediaStore.MediaColumns.MIME_TYPE, mime)
                put(
                    MediaStore.MediaColumns.RELATIVE_PATH,
                    if (isImage) {
                        "${Environment.DIRECTORY_PICTURES}/EasyLocalDrop"
                    } else {
                        "${Environment.DIRECTORY_DOWNLOADS}/EasyLocalDrop"
                    },
                )
                put(MediaStore.MediaColumns.IS_PENDING, 1)
            }
            val collection = if (isImage) {
                MediaStore.Images.Media.EXTERNAL_CONTENT_URI
            } else {
                MediaStore.Downloads.EXTERNAL_CONTENT_URI
            }
            val uri = resolver.insert(collection, values)
                ?: throw IOException("Не удалось создать файл в памяти телефона")
            val output = try {
                resolver.openOutputStream(uri)
            } catch (e: Exception) {
                null
            } ?: run {
                runCatching { resolver.delete(uri, null, null) }
                throw IOException("Не удалось открыть файл для записи")
            }
            return DownloadHandle(uri, null, output, isImage, false, fileName)
        }

        val publicDir = Environment.getExternalStoragePublicDirectory(
            if (isImage) Environment.DIRECTORY_PICTURES else Environment.DIRECTORY_DOWNLOADS,
        )
        val dir = File(publicDir, "EasyLocalDrop")
        if (!dir.exists() && !dir.mkdirs()) {
            throw IOException("Не удалось создать папку EasyLocalDrop")
        }
        val file = uniqueFile(dir, fileName)
        return DownloadHandle(null, file, FileOutputStream(file), isImage, true, file.name)
    }

    fun commit(handle: DownloadHandle) {
        handle.output.flush()
        handle.output.close()
        if (handle.uri != null) {
            val values = ContentValues().apply {
                put(MediaStore.MediaColumns.IS_PENDING, 0)
            }
            resolver.update(handle.uri, values, null, null)
        } else if (handle.file != null) {
            MediaScannerConnection.scanFile(
                context,
                arrayOf(handle.file.absolutePath),
                null,
                null,
            )
        }
    }

    fun abort(handle: DownloadHandle) {
        runCatching { handle.output.close() }
        if (handle.uri != null) {
            runCatching { resolver.delete(handle.uri, null, null) }
        } else {
            runCatching { handle.file?.delete() }
        }
    }

    private fun uniqueFile(dir: File, name: String): File {
        var candidate = File(dir, name)
        if (!candidate.exists()) return candidate
        val dot = name.lastIndexOf('.')
        val base = if (dot > 0) name.substring(0, dot) else name
        val ext = if (dot > 0) name.substring(dot) else ""
        var n = 1
        while (candidate.exists() && n < 10_000) {
            candidate = File(dir, "$base ($n)$ext")
            n += 1
        }
        return candidate
    }

    companion object {
        fun mimeTypeFor(name: String): String {
            val ext = name.substringAfterLast('.', "").lowercase()
            return MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext) ?: "application/octet-stream"
        }

        fun sanitizeFileName(raw: String): String {
            val cleaned = raw
                .replace(Regex("[\\\\/:*?\"<>|\\u0000-\\u001F]"), "_")
                .trim()
                .trimEnd('.')
            return cleaned.ifBlank { "file" }.take(180)
        }
    }
}
