package com.localdrop.android.data

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.ByteArrayInputStream
import java.io.IOException

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class OutboxStoreTest {
    private lateinit var app: Application
    private lateinit var store: OutboxStore

    @Before
    fun setUp() {
        app = ApplicationProvider.getApplicationContext()
        store = OutboxStore(app)
    }

    @Test
    fun textSurvivesStoreRecreation() {
        val entry = store.saveText("k1", "привет\nмир", "Заголовок")
        assertEquals("text", entry.kind)
        assertEquals("Заголовок", entry.name)
        assertEquals("привет\nмир".toByteArray(Charsets.UTF_8).size.toLong(), entry.size)

        val reopened = OutboxStore(app)
        val listed = reopened.list()
        assertEquals(1, listed.size)
        assertEquals("k1", listed[0].key)
        assertEquals("привет\nмир", reopened.readText("k1"))

        reopened.delete("k1")
        assertTrue(OutboxStore(app).list().isEmpty())
        assertFalse(reopened.payloadFile("k1").exists())
    }

    @Test
    fun fileIsCopiedByteForByteAndUsesActualSize() {
        val bytes = ByteArray(300_000) { (it % 251).toByte() }
        val entry = store.saveFile("f1", "photo.jpg") { ByteArrayInputStream(bytes) }
        assertEquals("file", entry.kind)
        assertEquals(300_000L, entry.size)
        assertTrue(store.payloadFile("f1").readBytes().contentEquals(bytes))
        val listed = OutboxStore(app).list()
        assertEquals(1, listed.size)
        assertEquals("photo.jpg", listed[0].name)
        assertEquals(300_000L, listed[0].size)
    }

    @Test
    fun entryWithoutPayloadIsNotListed() {
        store.saveText("seed", "x", null)
        store.payloadFile("ghost").writeBytes(byteArrayOf(1, 2, 3))
        assertTrue(store.list().none { it.key == "ghost" })
        assertEquals(listOf("seed"), store.list().map { it.key })
    }

    @Test
    fun failedCopyDoesNotLeaveQueueEntry() {
        var thrown = false
        try {
            store.saveFile("bad", "broken.bin") { throw IOException("source gone") }
        } catch (_: IOException) {
            thrown = true
        }
        assertTrue(thrown)
        assertTrue(store.list().isEmpty())
        assertFalse(store.payloadFile("bad").exists())
    }
}
