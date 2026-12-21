package com.localdrop.android.ui

import android.app.Application
import androidx.test.core.app.ApplicationProvider
import androidx.lifecycle.viewModelScope
import com.localdrop.android.data.OutboxStore
import com.localdrop.android.data.SavedPc
import com.localdrop.android.data.SessionStore
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.net.ServerSocket
import java.util.Collections

/**
 * End-to-end check of the Android outbox: the PC is down, the user sends a text,
 * it is persisted (not shown as a diagnostics error), then the PC comes back on
 * the same port and the queued text is delivered automatically.
 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class OfflineQueueTest {
    @Test
    fun textSentWhilePcIsOfflineIsQueuedAndDeliveredWhenPcReturns() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Application>()
        val port = ServerSocket(0).use { it.localPort }
        val base = "http://127.0.0.1:$port"
        val store = OutboxStore(app)
        // Clean any leftovers from another test in the same sandbox.
        store.list().forEach { store.delete(it.key) }

        SessionStore(app).savePc(SavedPc(base, "test-token", "TEST-PC", "Vivo Test"))
        val vm = LocalDropViewModel(app)
        try {
            withTimeout(15_000) {
                vm.ui.first { !it.booting && it.connected && it.refreshError != null && !it.online }
            }
            assertTrue("offline state has no error dialog", vm.ui.value.errorDialog == null)

            val text = "Оффлайн-текст: уйдёт сам, когда ПК вернётся"
            vm.updateDraft(text)
            vm.sendText()

            val queuedState = withTimeout(8_000) {
                vm.ui.first { state -> state.operations.values.any { it.queued } }
            }
            val queued = queuedState.operations.values.single { it.queued }
            assertEquals("text", queued.kind)
            assertEquals("upload", queued.direction)
            assertTrue("queued operation has no error dialog", queuedState.errorDialog == null)
            assertEquals("", queuedState.textDraft)

            val persisted = store.list().single()
            assertEquals(queued.key, persisted.key)
            assertEquals(text, store.readText(queued.key))

            // PC comes back on the same address/port.
            val delivered = Collections.synchronizedList(mutableListOf<RecordedRequest>())
            val server = MockWebServer()
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val path = request.path.orEmpty()
                    return when {
                        path.startsWith("/api/state") -> MockResponse().setResponseCode(200)
                            .setHeader("Content-Type", "application/json; charset=utf-8")
                            .setBody("""{"deviceId":"d1","deviceName":"Vivo Test","pcName":"TEST-PC","items":[],"transfers":[],"now":1}""")
                        path.startsWith("/api/events") -> MockResponse().setResponseCode(200)
                            .setHeader("Content-Type", "text/event-stream")
                            .setBody("retry: 1500\n\n")
                        path.startsWith("/api/text") -> {
                            delivered.add(request)
                            MockResponse().setResponseCode(200)
                                .setHeader("Content-Type", "application/json; charset=utf-8")
                                .setBody("""{"ok":true,"id":"${queued.key}","name":"Текст","size":1,"kind":"text"}""")
                        }
                        else -> MockResponse().setResponseCode(404).setBody("""{"error":"not found"}""")
                    }
                }
            }
            server.start(port)
            try {
                withTimeout(20_000) {
                    vm.ui.first { state ->
                        state.operations.values.none { it.queued || it.key == queued.key } &&
                            store.list().isEmpty() && delivered.isNotEmpty()
                    }
                }
                val request = delivered.single()
                assertTrue(request.path.orEmpty().contains("id=${queued.key}"))
                assertEquals(text, request.body.readUtf8())
                assertEquals("web", request.getHeader("X-LocalDrop-Client"))
                assertTrue(store.list().isEmpty())
                assertFalse(vm.ui.value.operations.containsKey(queued.key))
            } finally {
                server.shutdown()
            }
        } finally {
            runCatching { vm.viewModelScope.cancel() }
        }
    }
}
