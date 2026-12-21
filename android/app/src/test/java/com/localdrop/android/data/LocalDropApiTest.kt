package com.localdrop.android.data

import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test

class LocalDropApiTest {
    private lateinit var server: MockWebServer
    private lateinit var base: String

    @Before
    fun setUp() {
        server = MockWebServer()
        server.start()
        base = server.url("/").toString().trimEnd('/')
    }

    @After
    fun tearDown() {
        server.shutdown()
    }

    private fun json(code: Int, body: String): MockResponse =
        MockResponse().setResponseCode(code).setHeader("Content-Type", "application/json; charset=utf-8").setBody(body)

    @Test
    fun healthAndPairingRequestAreParsed() {
        server.enqueue(json(200, """{"ok":true,"name":"EasyLocalDrop","version":"1.2.0","pcName":"TEST-PC","confirmPairing":true}"""))
        server.enqueue(json(200, """{"status":"pending","requestId":"req1","secret":"sec1","pcName":"TEST-PC","expiresAt":"2026-12-21T20:00:00+03:00","confirmPairing":true}"""))
        server.enqueue(json(200, """{"status":"approved","token":"tok-poll","deviceId":"d1","expiresAt":"2026-12-21T20:00:00+03:00"}"""))

        val api = LocalDropApi()
        val health = api.health(base)
        assertTrue(health.isEasyLocalDrop)
        assertEquals("TEST-PC", health.pcName)
        assertTrue(health.confirmPairing)
        assertEquals("/health", server.takeRequest().path)

        val start = api.requestPairing(base, "qr-code", "Vivo V2241A")
        assertTrue(start is PairingStart.Pending)
        val pending = start as PairingStart.Pending
        assertEquals("req1", pending.requestId)
        assertEquals("sec1", pending.secret)
        assertEquals("TEST-PC", pending.pcName)
        assertTrue(pending.expiresAt > 0L)
        val pairRequest = server.takeRequest()
        assertTrue(pairRequest.path.orEmpty().startsWith("/api/pair/request"))
        val sentBody = pairRequest.body.readUtf8()
        assertTrue(sentBody.contains("\"code\":\"qr-code\""))
        assertTrue(sentBody.contains("\"deviceName\":\"Vivo V2241A\""))

        val poll = api.pollPairing(base, "req1", "sec1")
        assertEquals("approved", poll.status)
        assertEquals("tok-poll", poll.token)
        assertEquals("d1", poll.deviceId)
        val statusRequest = server.takeRequest()
        assertTrue(statusRequest.path.orEmpty().startsWith("/api/pair/status"))
        assertTrue(statusRequest.path.orEmpty().contains("id=req1"))
        assertTrue(statusRequest.path.orEmpty().contains("secret=sec1"))
    }

    @Test
    fun approvedAndErrorsAreHandled() {
        server.enqueue(json(200, """{"status":"approved","token":"tok-approved","deviceId":"d1","pcName":"TEST-PC","expiresAt":"2026-12-21T20:00:00+03:00"}"""))
        server.enqueue(json(404, """{"error":"not found"}"""))
        server.enqueue(json(410, """{"error":"QR-код просрочен или уже использован"}"""))
        server.enqueue(json(200, """{"ok":true,"name":"LocalDrop","version":"1.1.1"}"""))

        val api = LocalDropApi()
        val approved = api.requestPairing(base, "qr-code", "Phone") as PairingStart.Approved
        assertEquals("tok-approved", approved.session.token)
        assertEquals(base, approved.session.baseUrl)
        assertEquals("TEST-PC", approved.pcName)

        try {
            api.requestPairing(base, "qr-code", "Phone")
            fail("expected PairingEndpointMissingException")
        } catch (_: PairingEndpointMissingException) {
            // expected fallback path for old servers
        }

        try {
            api.requestPairing(base, "qr-code", "Phone")
            fail("expected PairingException")
        } catch (e: PairingException) {
            assertTrue(e.message.orEmpty().contains("QR-код"))
        }

        assertFalse(api.health(base).isEasyLocalDrop)
    }

    @Test
    fun disconnectSelfSendsSessionAndClientHeader() {
        server.enqueue(json(200, """{"ok":true}"""))
        val api = LocalDropApi()
        // Explicit session: the local session may already be cleared when this background call runs.
        api.disconnectSelf(ApiSession(base, "tok-disconnect"))
        val request = server.takeRequest()
        assertEquals("POST", request.method)
        assertEquals("/api/disconnect", request.path)
        assertEquals("ld_session=tok-disconnect", request.getHeader("Cookie"))
        assertEquals("web", request.getHeader("X-LocalDrop-Client"))
    }
}
