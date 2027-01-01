package com.classicred.tv

import android.app.Application
import android.content.Context
import android.os.Build
import android.provider.Settings
import coil.ImageLoader
import coil.ImageLoaderFactory
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import org.json.JSONTokener
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.SocketTimeoutException
import java.net.URL
import java.net.URLEncoder

class App : Application(), ImageLoaderFactory {
    override fun onCreate() { super.onCreate(); Api.start(this) }
    override fun newImageLoader() = ImageLoader.Builder(this).crossfade(200).respectCacheHeaders(false).build()

    companion object {
        /** For things that must finish even if their screen closes, such as saving where you stopped. */
        val background = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    }
}

class ApiError(val code: Int, message: String) : IOException(message)

fun JSONObject.str(key: String): String? = if (isNull(key)) null else optString(key).ifEmpty { null }
fun JSONObject.int(key: String): Int? = if (isNull(key)) null else optInt(key)
fun JSONObject.list(key: String): List<JSONObject> = optJSONArray(key).objects()
fun JSONArray?.objects(): List<JSONObject> = if (this == null) emptyList() else (0 until length()).mapNotNull { optJSONObject(it) }
fun JSONArray?.strings(): List<String> = if (this == null) emptyList() else (0 until length()).map { optString(it) }
fun json(vararg pairs: Pair<String, Any?>) = JSONObject().apply { pairs.forEach { (k, v) -> put(k, v ?: JSONObject.NULL) } }

/** Talks to Jellyfin and to the For You, Discover and Captions plugins on it. */
object Api {
    private lateinit var app: Context
    private val prefs get() = app.getSharedPreferences("server", Context.MODE_PRIVATE)
    private lateinit var deviceId: String
    val device get() = deviceId
    var base = ""; private set
    var token = ""; private set
    var userId = ""; private set
    var userName = ""; private set
    var canCaption = false; private set
    val signedIn get() = token.isNotEmpty()

    fun start(context: Context) {
        app = context.applicationContext
        base = prefs.getString("base", "")!!; token = prefs.getString("token", "")!!; userId = prefs.getString("userId", "")!!
        userName = prefs.getString("userName", "")!!; canCaption = prefs.getBoolean("canCaption", false)
        deviceId = prefs.getString("device", null) ?: java.util.UUID.randomUUID().toString().also { prefs.edit().putString("device", it).apply() }
    }

    private fun clean(s: String) = s.filter { it in ' '..'~' && it != '"' && it != '\\' && it != ',' }.ifBlank { "TV" }
    private val deviceName: String get() = clean(Settings.Global.getString(app.contentResolver, "device_name") ?: Build.MODEL ?: "TV")
    fun authorization(withToken: Boolean = true) = "MediaBrowser Client=\"Classic Red TV\", Device=\"$deviceName\", DeviceId=\"$deviceId\", Version=\"${BuildConfig.VERSION_NAME}\"" +
        if (withToken && signedIn) ", Token=\"$token\"" else ""

    private fun query(q: Map<String, Any?>) = q.filterValues { it != null }.entries.joinToString("&") { URLEncoder.encode(it.key, "UTF-8") + "=" + URLEncoder.encode(it.value.toString(), "UTF-8") }.let { if (it.isEmpty()) "" else "?$it" }

    suspend fun call(method: String, path: String, q: Map<String, Any?> = emptyMap(), body: JSONObject? = null, timeout: Int = 30000, server: String = base): Any? = withContext(Dispatchers.IO) {
        val c = URL(server + path + query(q)).openConnection() as HttpURLConnection
        try {
            c.requestMethod = method; c.connectTimeout = 8000; c.readTimeout = timeout
            // The sign-in only ever goes to the server it belongs to.
            c.setRequestProperty("Authorization", authorization(server == base)); c.setRequestProperty("Accept", "application/json")
            if (body != null) { c.doOutput = true; c.setRequestProperty("Content-Type", "application/json"); c.outputStream.use { it.write(body.toString().toByteArray()) } }
            else if (method == "POST") { c.doOutput = true; c.setFixedLengthStreamingMode(0); c.outputStream.close() }
            val code = c.responseCode
            val text = (if (code < 400) c.inputStream else c.errorStream)?.bufferedReader()?.use { it.readText() }.orEmpty()
            if (code >= 400) {
                val said = runCatching { JSONObject(text).str("Message") }.getOrNull()
                throw ApiError(code, said ?: when (code) { 401 -> "You've been signed out. Sign in again in Settings."; 403 -> "Your account isn't allowed to do this."; 404 -> "Jellyfin couldn't find this."; else -> "Jellyfin had a problem ($code)." })
            }
            if (text.isBlank()) null else runCatching { JSONTokener(text).nextValue() }.getOrNull()
        } catch (e: ApiError) { throw e
        } catch (e: SocketTimeoutException) { throw ApiError(0, "Jellyfin took too long to answer.")
        } catch (e: IOException) { throw ApiError(0, "Can't reach Jellyfin. Check that it's running and that the TV is on the same network.")
        } finally { c.disconnect() }
    }

    suspend fun get(path: String, vararg q: Pair<String, Any?>) = call("GET", path, q.toMap()) as? JSONObject ?: JSONObject()
    suspend fun getList(path: String, vararg q: Pair<String, Any?>) = (call("GET", path, q.toMap()) as? JSONArray).objects()
    suspend fun post(path: String, body: JSONObject? = null, vararg q: Pair<String, Any?>) = call("POST", path, q.toMap(), body, 60000) as? JSONObject ?: JSONObject()

    fun image(itemId: String, type: String, tag: String?, width: Int) = "$base/Items/$itemId/Images/$type" + query(mapOf("tag" to tag, "fillWidth" to width, "quality" to 90))

    /** Accepts what people type: "192.168.1.5", "http://tv.local:8096/" and so on. Returns the address that answered. */
    suspend fun findServer(typed: String): String {
        val t = typed.trim().trimEnd('/').removeSuffix("/web")
        val host = t.substringAfter("://")
        val tries = when {
            t.contains("://") -> if (host.contains(':')) listOf(t) else listOf(t, "$t:8096")
            host.contains(':') -> listOf("http://$t", "https://$t")
            else -> listOf("http://$t:8096", "https://$t", "http://$t")
        }
        for (s in tries) {
            val info = runCatching { call("GET", "/System/Info/Public", server = s, timeout = 8000) as? JSONObject }.getOrNull()
            if (info?.str("Id") != null) return s
        }
        throw ApiError(0, "No Jellyfin server answered at that address.")
    }

    /** Asks the local network which Jellyfin servers are there. */
    suspend fun nearby(): List<Pair<String, String>> = withContext(Dispatchers.IO) {
        val found = linkedMapOf<String, String>()
        runCatching {
            DatagramSocket().use { s ->
                s.broadcast = true; s.soTimeout = 700
                val ask = "Who is JellyfinServer?".toByteArray()
                // The second address is how the Android emulator reaches the PC it runs on.
                val to = listOf("255.255.255.255") + if (Build.HARDWARE.contains("ranchu")) listOf("10.0.2.2") else emptyList()
                for (a in to) runCatching { s.send(DatagramPacket(ask, ask.size, InetAddress.getByName(a), 7359)) }
                val end = System.currentTimeMillis() + 2500
                while (System.currentTimeMillis() < end) runCatching {
                    val p = DatagramPacket(ByteArray(4096), 4096); s.receive(p)
                    val j = JSONObject(String(p.data, 0, p.length))
                    // Inside Docker the server reports an address that only works there, so use where the answer came from.
                    val port = Regex(":(\\d+)$").find(j.str("Address").orEmpty())?.groupValues?.get(1) ?: "8096"
                    found["http://${p.address.hostAddress}:$port"] = j.str("Name") ?: "Jellyfin"
                }
            }
        }
        found.toList()
    }

    fun signIn(server: String, result: JSONObject) {
        val user = result.getJSONObject("User"); val policy = user.optJSONObject("Policy") ?: JSONObject()
        base = server; token = result.getString("AccessToken"); userId = user.getString("Id"); userName = user.str("Name") ?: ""
        canCaption = policy.optBoolean("IsAdministrator") || policy.optBoolean("EnableSubtitleManagement")
        prefs.edit().putString("base", base).putString("token", token).putString("userId", userId).putString("userName", userName).putBoolean("canCaption", canCaption).apply()
    }

    suspend fun signOut() {
        runCatching { call("POST", "/Sessions/Logout", timeout = 5000) }
        token = ""; prefs.edit().remove("token").apply()
    }
}
