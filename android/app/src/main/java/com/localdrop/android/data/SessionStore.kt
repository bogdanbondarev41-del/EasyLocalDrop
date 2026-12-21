package com.localdrop.android.data

import android.content.Context
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.datastore.preferences.core.edit
import androidx.datastore.preferences.core.stringPreferencesKey
import androidx.datastore.preferences.preferencesDataStore
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import org.json.JSONArray
import org.json.JSONObject

private val Context.authDataStore by preferencesDataStore(name = "localdrop_session")

data class SavedPc(
    val baseUrl: String,
    val token: String,
    val pcName: String = "",
    val deviceName: String = "",
) {
    val displayName: String get() = pcName.ifBlank { baseUrl }
}

data class StoredAuth(
    val pcs: List<SavedPc> = emptyList(),
    val activeBaseUrl: String? = null,
    val revoked: Boolean = false,
) {
    val activePc: SavedPc? get() = pcs.firstOrNull { it.baseUrl == activeBaseUrl }
}

class SessionStore(private val context: Context) {
    private val pcsKey = stringPreferencesKey("pcs_json")
    private val activeKey = stringPreferencesKey("active_base_url")
    private val legacyBaseKey = stringPreferencesKey("base_url")
    private val legacyTokenKey = stringPreferencesKey("token")
    private val revokedKey = booleanPreferencesKey("revoked")

    private fun parsePcs(raw: String?): List<SavedPc> {
        if (raw.isNullOrBlank()) return emptyList()
        return runCatching {
            val array = JSONArray(raw)
            buildList {
                for (i in 0 until array.length()) {
                    val obj = array.optJSONObject(i) ?: continue
                    val base = obj.optString("baseUrl").trim()
                    val token = obj.optString("token").trim()
                    if (base.isNotEmpty() && token.isNotEmpty()) {
                        add(
                            SavedPc(
                                baseUrl = base,
                                token = token,
                                pcName = obj.optString("pcName"),
                                deviceName = obj.optString("deviceName"),
                            ),
                        )
                    }
                }
            }.distinctBy { it.baseUrl }
        }.getOrDefault(emptyList())
    }

    private fun encodePcs(pcs: List<SavedPc>): String {
        val array = JSONArray()
        for (pc in pcs) {
            array.put(
                JSONObject()
                    .put("baseUrl", pc.baseUrl)
                    .put("token", pc.token)
                    .put("pcName", pc.pcName)
                    .put("deviceName", pc.deviceName),
            )
        }
        return array.toString()
    }

    private fun pcsFromPrefs(prefs: androidx.datastore.preferences.core.Preferences): List<SavedPc> {
        if (prefs.contains(pcsKey)) return parsePcs(prefs[pcsKey])
        val base = prefs[legacyBaseKey]
        val token = prefs[legacyTokenKey]
        return if (!base.isNullOrBlank() && !token.isNullOrBlank()) {
            listOf(SavedPc(base, token))
        } else {
            emptyList()
        }
    }

    val auth = context.authDataStore.data.map { prefs ->
        val pcs = pcsFromPrefs(prefs)
        val storedActive = prefs[activeKey]
        val active = storedActive?.takeIf { url -> pcs.any { it.baseUrl == url } }
            ?: if (!prefs[revokedKey].let { it ?: false } && pcs.isNotEmpty()) pcs.first().baseUrl else null
        StoredAuth(pcs = pcs, activeBaseUrl = active, revoked = prefs[revokedKey] ?: false)
    }

    suspend fun read(): StoredAuth = auth.first()

    suspend fun savePc(pc: SavedPc) {
        context.authDataStore.edit { prefs ->
            val existing = pcsFromPrefs(prefs)
            val updated = if (existing.any { it.baseUrl == pc.baseUrl }) {
                existing.map { if (it.baseUrl == pc.baseUrl) pc else it }
            } else {
                existing + pc
            }
            prefs[pcsKey] = encodePcs(updated)
            prefs[activeKey] = pc.baseUrl
            prefs[revokedKey] = false
            prefs.remove(legacyBaseKey)
            prefs.remove(legacyTokenKey)
        }
    }

    suspend fun updatePcMeta(baseUrl: String, pcName: String, deviceName: String) {
        context.authDataStore.edit { prefs ->
            val existing = pcsFromPrefs(prefs)
            var changed = false
            val updated = existing.map { pc ->
                if (pc.baseUrl == baseUrl && (pc.pcName != pcName || pc.deviceName != deviceName)) {
                    changed = true
                    pc.copy(pcName = pcName, deviceName = deviceName)
                } else {
                    pc
                }
            }
            if (changed) prefs[pcsKey] = encodePcs(updated)
        }
    }

    suspend fun setActive(baseUrl: String) {
        context.authDataStore.edit { prefs ->
            val pcs = pcsFromPrefs(prefs)
            if (pcs.none { it.baseUrl == baseUrl }) return@edit
            prefs[pcsKey] = encodePcs(pcs)
            prefs[activeKey] = baseUrl
            prefs[revokedKey] = false
            prefs.remove(legacyBaseKey)
            prefs.remove(legacyTokenKey)
        }
    }

    suspend fun markRevoked(revokedBaseUrl: String?) {
        context.authDataStore.edit { prefs ->
            val pcs = pcsFromPrefs(prefs)
            val remaining = if (revokedBaseUrl.isNullOrBlank()) {
                pcs
            } else {
                pcs.filterNot { it.baseUrl == revokedBaseUrl }
            }
            prefs[pcsKey] = encodePcs(remaining)
            val active = prefs[activeKey]
            if (active.isNullOrBlank() || active == revokedBaseUrl || remaining.none { it.baseUrl == active }) {
                prefs.remove(activeKey)
            }
            prefs[revokedKey] = true
            prefs.remove(legacyBaseKey)
            prefs.remove(legacyTokenKey)
        }
    }

    /** Forget one PC locally (the user pressed "Отключиться от ПК" on the phone). */
    suspend fun forgetPc(baseUrl: String) {
        context.authDataStore.edit { prefs ->
            val pcs = pcsFromPrefs(prefs).filterNot { it.baseUrl == baseUrl }
            prefs[pcsKey] = encodePcs(pcs)
            val active = prefs[activeKey]
            if (active.isNullOrBlank() || active == baseUrl) prefs.remove(activeKey)
            if (pcs.isEmpty()) prefs[revokedKey] = false
            prefs.remove(legacyBaseKey)
            prefs.remove(legacyTokenKey)
        }
    }
}
