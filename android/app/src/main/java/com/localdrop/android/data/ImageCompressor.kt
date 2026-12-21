package com.localdrop.android.data

import android.content.Context
import android.graphics.Bitmap
import android.graphics.ImageDecoder
import android.net.Uri
import java.io.File
import java.io.FileOutputStream
import kotlin.math.max
import kotlin.math.roundToInt

object ImageCompressor {
    private val compressibleExtensions = setOf(
        "jpg", "jpeg", "jfif", "png", "webp", "bmp", "heic", "heif",
    )

    fun shouldCompress(mode: CompressionMode, thresholdMb: Int, sizeBytes: Long): Boolean {
        return when (mode) {
            CompressionMode.NONE -> false
            CompressionMode.COMPRESS -> true
            CompressionMode.AUTO -> sizeBytes >= thresholdMb.toLong() * 1024L * 1024L
        }
    }

    fun isCompressibleImage(name: String, mimeType: String?): Boolean {
        val ext = name.substringAfterLast('.', "").lowercase()
        if (ext == "gif" || ext == "svg") return false
        if (ext in compressibleExtensions) return true
        val mime = mimeType?.lowercase().orEmpty()
        return mime.startsWith("image/") && !mime.contains("gif") && !mime.contains("svg")
    }

    fun compressedName(originalName: String): String {
        val base = originalName.substringBeforeLast('.', originalName).ifBlank { "photo" }
        return "$base.jpg"
    }

    fun compress(
        context: Context,
        uri: Uri,
        sourceFile: File?,
        originalName: String,
        key: String,
    ): File? {
        val output = File(context.cacheDir, "compressed_$key.jpg")
        var bitmap: Bitmap? = null
        return try {
            val source = if (sourceFile != null) {
                ImageDecoder.createSource(sourceFile)
            } else {
                ImageDecoder.createSource(context.contentResolver, uri)
            }
            bitmap = ImageDecoder.decodeBitmap(source) { decoder, info, _ ->
                decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
                val width = info.size.width
                val height = info.size.height
                val longest = max(width, height)
                if (longest > 2560) {
                    val scale = 2560f / longest
                    decoder.setTargetSize(
                        (width * scale).roundToInt().coerceAtLeast(1),
                        (height * scale).roundToInt().coerceAtLeast(1),
                    )
                }
            }
            if (bitmap == null) {
                output.delete()
                null
            } else {
                FileOutputStream(output).use { stream ->
                    if (!bitmap.compress(Bitmap.CompressFormat.JPEG, 82, stream)) {
                        output.delete()
                        return null
                    }
                }
                output.takeIf { it.exists() && it.length() > 0L }
            }
        } catch (_: Exception) {
            output.delete()
            null
        } finally {
            runCatching { bitmap?.recycle() }
        }
    }
}
