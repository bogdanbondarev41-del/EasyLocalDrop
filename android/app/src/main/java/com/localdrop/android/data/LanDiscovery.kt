package com.localdrop.android.data

import android.content.Context
import android.net.wifi.WifiManager
import android.util.Log
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import org.json.JSONObject
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.SocketTimeoutException

data class DiscoveredPc(
    val instanceId: String,
    val pcName: String,
    val host: String,
    val port: Int,
    val version: String,
    val confirmPairing: Boolean,
) {
    val baseUrl: String get() = "http://$host:$port"
    val addressLabel: String get() = "$host:$port"
}

class LanDiscovery(private val context: Context) {
    private data class Entry(val pc: DiscoveredPc, val seenAt: Long)

    private var job: Job? = null
    private val _peers = MutableStateFlow<List<DiscoveredPc>>(emptyList())
    val peers = _peers.asStateFlow()

    fun start(scope: CoroutineScope) {
        if (job?.isActive == true) return
        job = scope.launch(Dispatchers.IO) { receiveLoop() }
    }

    fun stop() {
        job?.cancel()
        job = null
    }

    private suspend fun receiveLoop() {
        val appContext = context.applicationContext
        var multicastLock: WifiManager.MulticastLock? = null
        val wifi = appContext.getSystemService(Context.WIFI_SERVICE) as? WifiManager
        if (wifi != null) {
            runCatching {
                multicastLock = wifi.createMulticastLock("EasyLocalDropDiscovery").apply {
                    setReferenceCounted(false)
                    acquire()
                }
            }
        }
        val socket = try {
            DatagramSocket(null).apply {
                reuseAddress = true
                broadcast = true
                soTimeout = 1200
                bind(InetSocketAddress(17655))
            }
        } catch (e: Exception) {
            Log.w("EasyLocalDrop", "LAN discovery socket unavailable", e)
            runCatching { multicastLock?.release() }
            return
        }

        val known = linkedMapOf<String, Entry>()
        try {
            while (currentCoroutineContext().isActive) {
                try {
                    val packet = DatagramPacket(ByteArray(2048), 2048)
                    socket.receive(packet)
                    val text = String(packet.data, 0, packet.length, Charsets.UTF_8)
                    val obj = JSONObject(text)
                    if (obj.optString("magic") != "EasyLocalDrop") continue
                    val host = packet.address?.hostAddress ?: continue
                    val port = obj.optInt("port", 0)
                    if (port !in 1..65535) continue
                    val id = obj.optString("instanceId").ifBlank { "$host:$port" }
                    known[id] = Entry(
                        pc = DiscoveredPc(
                            instanceId = id,
                            pcName = obj.optString("pcName").ifBlank { "Компьютер" },
                            host = host,
                            port = port,
                            version = obj.optString("version"),
                            confirmPairing = obj.optBoolean("confirmPairing", true),
                        ),
                        seenAt = System.currentTimeMillis(),
                    )
                    publish(known)
                } catch (_: SocketTimeoutException) {
                    val cutoff = System.currentTimeMillis() - 7000
                    val expired = known.filterValues { it.seenAt < cutoff }.keys.toList()
                    if (expired.isNotEmpty()) {
                        expired.forEach(known::remove)
                        publish(known)
                    }
                } catch (_: Exception) {
                    // Ignore malformed or unrelated UDP packets.
                }
            }
        } finally {
            runCatching { socket.close() }
            runCatching { multicastLock?.release() }
        }
    }

    private fun publish(known: Map<String, Entry>) {
        _peers.value = known.values.map { it.pc }.sortedBy { it.pcName.lowercase() }
    }
}
