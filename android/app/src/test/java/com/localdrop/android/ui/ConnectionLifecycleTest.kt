package com.localdrop.android.ui

import android.app.Application
import androidx.lifecycle.viewModelScope
import androidx.test.core.app.ApplicationProvider
import com.localdrop.android.data.SavedPc
import com.localdrop.android.data.SessionStore
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.net.ServerSocket
import java.util.Collections
import java.util.concurrent.atomic.AtomicBoolean

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ConnectionLifecycleTest {
    private val stateJson =
        """{"deviceId":"d1","deviceName":"Vivo Test","pcName":"TEST-PC","items":[],"transfers":[],"now":1}"""

    private fun freePort(): Int = ServerSocket(0).use { it.localPort }

    private fun stateResponse(): MockResponse = MockResponse().setResponseCode(200)
        .setHeader("Content-Type", "application/json; charset=utf-8")
        .setBody(stateJson)

    private fun sseResponse(): MockResponse = MockResponse().setResponseCode(200)
        .setHeader("Content-Type", "text/event-stream")
        .setBody("retry: 1500\n\n")

    @Test
    fun pcRevocationIsCalmNoticeWithoutDiagnosticsDialog() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Application>()
        val port = freePort()
        val base = "http://127.0.0.1:$port"
        SessionStore(app).savePc(SavedPc(base, "tok", "TEST-PC", "Vivo Test"))
        val revoked = AtomicBoolean(false)
        val server = MockWebServer()
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                val path = request.path.orEmpty()
                if (path.startsWith("/api/state")) {
                    return if (revoked.get()) MockResponse().setResponseCode(401)
                        .setBody("""{"error":"Доступ отозван"}""") else stateResponse()
                }
                if (path.startsWith("/api/events")) {
                    return if (revoked.get()) MockResponse().setResponseCode(401)
                        .setBody("""{"error":"Доступ отозван"}""") else sseResponse()
                }
                return MockResponse().setResponseCode(404).setBody("""{"error":"not found"}""")
            }
        }
        server.start(port)
        val vm = LocalDropViewModel(app)
        try {
            withTimeout(15_000) { vm.ui.first { it.connected && it.online } }

            // The user pressed "Отключить" on the PC — the next authenticated call gets 401.
            revoked.set(true)
            vm.manualRefresh()
            val calm = withTimeout(10_000) { vm.ui.first { it.revoked && !it.connected } }
            assertNull("no diagnostics error dialog on PC-side disconnect", calm.errorDialog)
            assertNull("no generic connect error text", calm.connectError)
            assertTrue("saved PC is forgotten after revocation", calm.pcs.isEmpty())
            assertFalse(calm.connected)

            // Make sure no late error dialog is raised by the SSE reconnect loop either.
            delay(600)
            assertNull(vm.ui.value.errorDialog)
            assertEquals(true, vm.ui.value.revoked)
        } finally {
            server.shutdown()
            runCatching { vm.viewModelScope.cancel() }
        }
    }

    @Test
    fun disconnectFromPhoneRevokesOnPcAndClearsLocalSession() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Application>()
        val port = freePort()
        val base = "http://127.0.0.1:$port"
        SessionStore(app).savePc(SavedPc(base, "tok-123", "TEST-PC", "Vivo Test"))
        val disconnectRequests = Collections.synchronizedList(mutableListOf<RecordedRequest>())
        val server = MockWebServer()
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                val path = request.path.orEmpty()
                return when {
                    path.startsWith("/api/state") -> stateResponse()
                    path.startsWith("/api/events") -> sseResponse()
                    path.startsWith("/api/disconnect") -> {
                        disconnectRequests.add(request)
                        MockResponse().setResponseCode(200)
                            .setHeader("Content-Type", "application/json; charset=utf-8")
                            .setBody("""{"ok":true}""")
                    }
                    else -> MockResponse().setResponseCode(404).setBody("""{"error":"not found"}""")
                }
            }
        }
        server.start(port)
        val vm = LocalDropViewModel(app)
        try {
            withTimeout(15_000) { vm.ui.first { it.connected && it.online } }

            vm.disconnectFromPc()
            val after = withTimeout(5_000) { vm.ui.first { !it.connected } }
            assertFalse(after.connected)
            assertFalse("manual disconnect is not an error state", after.revoked)
            assertTrue("PC removed from saved list", after.pcs.isEmpty())
            assertNull(after.errorDialog)

            withTimeout(8_000) { while (disconnectRequests.isEmpty()) delay(30) }
            val request = disconnectRequests.single()
            assertEquals("POST", request.method)
            assertEquals("/api/disconnect", request.path)
            assertEquals("web", request.getHeader("X-LocalDrop-Client"))
            assertEquals("ld_session=tok-123", request.getHeader("Cookie"))

            withTimeout(5_000) {
                while (true) {
                    val auth = SessionStore(app).read()
                    if (auth.pcs.isEmpty() && auth.activeBaseUrl == null) break
                    delay(30)
                }
            }
            val forgotten = SessionStore(app).read()
            assertTrue(forgotten.pcs.isEmpty())
            assertNull(forgotten.activeBaseUrl)
        } finally {
            server.shutdown()
            runCatching { vm.viewModelScope.cancel() }
        }
    }
}
