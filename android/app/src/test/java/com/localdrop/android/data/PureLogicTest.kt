package com.localdrop.android.data

import com.localdrop.android.util.formatBytes
import com.localdrop.android.util.formatEta
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PureLogicTest {
    @Test
    fun manualIpInputIsNormalized() {
        assertEquals("http://192.168.0.118:17654", LocalDropApi.normalizeHostInput("192.168.0.118"))
        assertEquals("http://192.168.0.118:19000", LocalDropApi.normalizeHostInput("192.168.0.118:19000"))
        assertEquals("http://192.168.0.118:17654", LocalDropApi.normalizeHostInput("http://192.168.0.118/"))
        assertEquals("https://pc.local:17654", LocalDropApi.normalizeHostInput("https://pc.local"))
        assertEquals("https://pc.local", LocalDropApi.normalizeHostInput("https://pc.local:443"))
        assertEquals("http://[fe80::1]:17654", LocalDropApi.normalizeHostInput("[fe80::1]"))
        assertNull(LocalDropApi.normalizeHostInput(""))
        assertNull(LocalDropApi.normalizeHostInput("192.168.0.1:notaport"))
        assertNull(LocalDropApi.normalizeHostInput("192.168.0.1:70000"))
    }

    @Test
    fun compressionModesRespectDefaultAndThreshold() {
        assertFalse(ImageCompressor.shouldCompress(CompressionMode.NONE, 5, 500L * 1024 * 1024))
        assertTrue(ImageCompressor.shouldCompress(CompressionMode.COMPRESS, 5, 10))
        val threshold = 5L * 1024 * 1024
        assertFalse(ImageCompressor.shouldCompress(CompressionMode.AUTO, 5, threshold - 1))
        assertTrue(ImageCompressor.shouldCompress(CompressionMode.AUTO, 5, threshold))
        assertEquals(CompressionMode.NONE, CompressionMode.fromStorage(null))
        assertEquals(CompressionMode.NONE, CompressionMode.fromStorage("unknown"))
    }

    @Test
    fun onlyRecompressibleImagesAreMarked() {
        assertTrue(ImageCompressor.isCompressibleImage("photo.JPG", "image/jpeg"))
        assertTrue(ImageCompressor.isCompressibleImage("shot.png", "image/png"))
        assertFalse(ImageCompressor.isCompressibleImage("anim.gif", "image/gif"))
        assertFalse(ImageCompressor.isCompressibleImage("vector.svg", "image/svg+xml"))
        assertFalse(ImageCompressor.isCompressibleImage("doc.pdf", "application/pdf"))
        assertEquals("photo.jpg", ImageCompressor.compressedName("photo.png"))
        assertEquals("photo.jpg", ImageCompressor.compressedName("photo"))
    }

    @Test
    fun etaFormattingIsHumanReadable() {
        assertEquals("", formatEta(1000, 0.0))
        assertEquals("1 с", formatEta(1, 100.0))
        assertEquals("11 с", formatEta(1024 * 1024, 100.0 * 1024))
        assertEquals("1 мин 01 с", formatEta(61, 1.0))
        assertEquals("1 ч 0 мин", formatEta(3600, 1.0))
        assertEquals("1,5 МБ", formatBytes(1572864))
    }

    @Test
    fun stateAndErrorJsonAreParsed() {
        val state = parsePhoneState(
            """{"deviceId":"d1","deviceName":"Vivo","pcName":"PC","items":[{"id":"i1","kind":"text","fromPc":true,"name":"Note","size":12,"snippet":null,"createdAt":"2026-12-21T10:00:00+00:00","downloadedAt":null,"available":true,"active":false}],"transfers":[],"now":1}""",
        )
        assertEquals("Vivo", state.deviceName)
        assertEquals("PC", state.pcName)
        assertEquals(1, state.items.size)
        assertTrue(state.items[0].fromPc)
        assertNull(state.items[0].snippet)
        assertTrue(state.items[0].isText)
        assertEquals("Понятный текст", parseErrorBody("""{"error":"Понятный текст"}"""))
        assertNull(parseErrorBody("not json"))
    }
}
