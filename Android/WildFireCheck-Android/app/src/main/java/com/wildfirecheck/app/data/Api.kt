package com.wildfirecheck.app.data

import android.content.Context
import com.wildfirecheck.app.BuildConfig
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.FormBody
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.RequestBody.Companion.asRequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject
import java.io.IOException
import java.util.Locale
import java.util.concurrent.TimeUnit

class ApiException(message: String) : Exception(message)

/** Talks to the WildFireCheck server. All data lives on the server; the app only reads it and shows it. */
object Api {
    val baseUrl: String = BuildConfig.BASE_URL

    private val client = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(25, TimeUnit.SECONDS)
        .build()

    private lateinit var session: Session
    fun init(context: Context) {
        session = Session(context.applicationContext)
    }

    val token: String? get() = session.token
    fun saveToken(t: String) { session.token = t }
    fun clearToken() { session.token = null }

    // ------------------------------------------------------------ fires & alerts (MobileApi.ashx)

    suspend fun fires(lat: Double, lon: Double, radius: Double): List<Fire> {
        val o = get("MobileApi.ashx", mapOf("action" to "fires", "lat" to num(lat), "lon" to num(lon), "radius" to num(radius)))
        ensureOk(o, "Couldn't load fires.")
        return o.optJSONArray("fires").mapObjects(Fire::from)
    }

    suspend fun me(): Me {
        val o = get("MobileApi.ashx", mapOf("action" to "me"))
        return Me(AppUser.from(o.optJSONObject("user")), Subscription.from(o.optJSONObject("subscription")), o.optInt("unread"), o.optBoolean("push"), o.optInt("chatUnread"))
    }

    suspend fun alerts(): List<AlertItem> {
        val o = get("MobileApi.ashx", mapOf("action" to "alerts"))
        ensureOk(o, "Couldn't load alerts.")
        return o.optJSONArray("alerts").mapObjects(AlertItem::from)
    }

    /** Unread alerts (bell) and unread chat messages (Chat tab) */
    suspend fun badge(): Pair<Int, Int> {
        val o = get("MobileApi.ashx", mapOf("action" to "badge"))
        return o.optInt("unread") to o.optInt("chatUnread")
    }

    suspend fun markAlertsRead() { post("MobileApi.ashx", "markread", emptyMap()) }

    /**
     * Alert sign-up: ZIP code + radius (5/10/25/50 mi). [gps] = exact point from "Use my current location"
     * (otherwise the server uses the ZIP's centre). [address] keeps an older street-address sign-up as it is.
     */
    suspend fun subscribe(zip: String?, radius: Int, emailAlerts: Boolean, gps: LatLon? = null, address: String? = null, addressPoint: LatLon? = null): String {
        val form = mutableMapOf("zip" to (zip ?: ""), "radius" to radius.toString(), "emailAlerts" to if (emailAlerts) "1" else "0")
        if (address != null && addressPoint != null) {
            form["address"] = address; form["lat"] = num(addressPoint.lat); form["lon"] = num(addressPoint.lon)
        } else if (gps != null) {
            form["source"] = "gps"; form["lat"] = num(gps.lat); form["lon"] = num(gps.lon)
        }
        val o = post("MobileApi.ashx", "subscribe", form)
        ensureOk(o, "Couldn't save your alert address.")
        return o.str("message") ?: "Saved."
    }

    suspend fun unsubscribe(): String {
        val o = post("MobileApi.ashx", "unsubscribe", emptyMap())
        ensureOk(o, "Couldn't turn off alerts.")
        return o.str("message") ?: "Alerts are turned off."
    }

    suspend fun registerDevice(pushToken: String) { post("MobileApi.ashx", "registerdevice", mapOf("token" to pushToken, "platform" to "android")) }

    suspend fun unregisterDevice(pushToken: String) { post("MobileApi.ashx", "unregisterdevice", mapOf("token" to pushToken)) }

    // ------------------------------------------------------------ sign-in (same email code as the website chat)

    suspend fun requestCode(email: String): String {
        val o = post("CommunityApi.ashx", "requestcode", mapOf("email" to email))
        ensureOk(o, "Couldn't send the code.")
        return o.str("message") ?: "We emailed you a 6-digit code."
    }

    /** Returns the server reply: ok + token, or needsName, or an error message. */
    suspend fun verifyCode(email: String, code: String, name: String?): JSONObject =
        post("CommunityApi.ashx", "verifycode", mapOf("email" to email, "code" to code, "name" to (name ?: "")))

    suspend fun signOut() {
        try { post("CommunityApi.ashx", "signout", emptyMap()) } catch (_: Exception) { }
    }

    // ------------------------------------------------------------ community chat (CommunityApi.ashx)

    suspend fun groups(lat: Double, lon: Double): List<ChatGroup> {
        val o = get("CommunityApi.ashx", mapOf("action" to "groups", "lat" to num(lat), "lon" to num(lon)))
        ensureOk(o, "Couldn't load groups.")
        return o.optJSONArray("groups").mapObjects(ChatGroup::from)
    }

    suspend fun group(slug: String): GroupInfo {
        val o = get("CommunityApi.ashx", mapOf("action" to "group", "g" to slug))
        ensureOk(o, "This group doesn't exist or was removed.")
        val g = o.getJSONObject("group")
        val me = o.optJSONObject("me")
        return GroupInfo(
            slug = g.optString("slug"), name = g.str("name") ?: "Group", description = g.str("description"),
            joined = me?.optBoolean("joined") ?: false, removed = me?.optBoolean("removed") ?: false, isOwner = me?.optBoolean("isOwner") ?: false,
            notify = if (me == null || me.isNull("notify")) null else me.optBoolean("notify"),
        )
    }

    /** One check of a group: new messages, ids removed recently, and who is typing right now */
    data class MessagesPage(val messages: List<ChatMessage>, val removed: List<Long>, val typing: List<String>)

    /** New messages after [after], plus ids that were removed recently and the names of people typing */
    suspend fun messages(slug: String, after: Long): MessagesPage {
        val o = get("CommunityApi.ashx", mapOf("action" to "messages", "g" to slug, "after" to after.toString()))
        ensureOk(o, "Couldn't load messages.")
        val removed = o.optJSONArray("removed")
        val ids = if (removed == null) emptyList() else (0 until removed.length()).map { removed.optLong(it) }
        val ty = o.optJSONArray("typing")
        val names = if (ty == null) emptyList() else (0 until ty.length()).mapNotNull { ty.optString(it).takeIf { n -> n.isNotBlank() } }
        return MessagesPage(o.optJSONArray("messages").mapObjects(ChatMessage::from), ids, names)
    }

    /** "I'm typing" — shown to the others in the group for a few seconds. Errors are ignored. */
    suspend fun typing(slug: String) {
        try { post("CommunityApi.ashx", "typing", mapOf("g" to slug)) } catch (_: Exception) { }
    }

    /** Starts a new neighborhood group (the creator becomes its organizer). Returns the new group's slug. */
    suspend fun createGroup(name: String, description: String, place: String, lat: Double, lon: Double, radius: Double): String {
        val o = post("CommunityApi.ashx", "creategroup", mapOf(
            "name" to name, "description" to description, "place" to place,
            "lat" to num(lat), "lon" to num(lon), "radius" to num(radius),
        ))
        ensureOk(o, "Couldn't create the group.")
        return o.str("slug") ?: throw ApiException("Couldn't create the group.")
    }

    suspend fun join(slug: String, lat: Double, lon: Double) = ensureOk(post("CommunityApi.ashx", "join", mapOf("g" to slug, "lat" to num(lat), "lon" to num(lon))), "Couldn't join the group.")

    /** Message with a photo, GIF or video (see MediaPrep). Uses long timeouts: a video can take minutes on mobile data. */
    suspend fun postMedia(slug: String, body: String, media: MediaPrep.Prepared): Unit = withContext(Dispatchers.IO) {
        val form = MultipartBody.Builder().setType(MultipartBody.FORM)
            .addFormDataPart("g", slug)
            .addFormDataPart("body", body)
            .addFormDataPart("kind", media.kind)
            .addFormDataPart("image", media.fileName, media.file.asRequestBody(media.mime.toMediaType()))
            .apply { media.poster?.let { addFormDataPart("poster", "poster.jpg", it.toRequestBody("image/jpeg".toMediaType())) } }
            .build()
        val req = builder("CommunityApi.ashx", mapOf("action" to "post")).post(form).build()
        val o = try {
            uploadClient.newCall(req).execute().use { res ->
                if (res.code == 413 || res.code == 404) throw ApiException("That ${media.kind} is too large to upload.")
                if (res.code == 401) { clearToken(); throw ApiException("Please sign in again.") }
                val text = res.body?.string().orEmpty()
                try { JSONObject(text) } catch (e: Exception) { throw ApiException("The upload didn't finish (HTTP ${res.code}). Please try again.") }
            }
        } catch (e: IOException) {
            throw ApiException("The upload stopped. Check your internet connection and try again.")
        }
        ensureOk(o, "Couldn't send your ${media.kind}.")
    }

    private val uploadClient by lazy {
        client.newBuilder().writeTimeout(5, TimeUnit.MINUTES).readTimeout(2, TimeUnit.MINUTES).build()
    }

    suspend fun postMessage(slug: String, body: String) = ensureOk(post("CommunityApi.ashx", "post", mapOf("g" to slug, "body" to body)), "Couldn't send your message.")

    /** The bell in a chat group: notifications for new messages on/off. Returns the server's message. */
    suspend fun setNotify(slug: String, on: Boolean): String {
        val o = post("CommunityApi.ashx", "setnotify", mapOf("g" to slug, "on" to if (on) "1" else "0"))
        ensureOk(o, "Couldn't change notifications.")
        return o.str("message") ?: if (on) "Notifications on." else "Notifications off."
    }

    suspend fun deleteMessage(id: Long) = ensureOk(post("CommunityApi.ashx", "deletemessage", mapOf("id" to id.toString())), "Couldn't delete the message.")

    suspend fun report(id: Long): String {
        val o = post("CommunityApi.ashx", "report", mapOf("id" to id.toString(), "reason" to "Reported from the app"))
        ensureOk(o, "Couldn't send the report.")
        return o.str("message") ?: "Thanks. Our moderators will take a look."
    }

    /** Full URL for server paths such as "/CommunityImage.ashx?s=t&id=…" */
    fun absolute(path: String): String = if (path.startsWith("http")) path else baseUrl.trimEnd('/') + "/" + path.trimStart('/')

    // ------------------------------------------------------------ plumbing

    private fun num(d: Double) = String.format(Locale.US, "%.6f", d)

    private fun ensureOk(o: JSONObject, fallback: String) {
        if (!o.optBoolean("ok")) throw ApiException(o.str("message") ?: fallback)
    }

    private fun builder(path: String, query: Map<String, String>): Request.Builder {
        val url = (baseUrl.trimEnd('/') + "/" + path).toHttpUrl().newBuilder().apply {
            query.forEach { (k, v) -> addQueryParameter(k, v) }
        }.build()
        return Request.Builder().url(url)
            .header("Accept", "application/json")
            .header("X-WFC-App", "android")
            .apply { token?.let { header("Authorization", "Bearer $it") } }
    }

    private suspend fun get(path: String, query: Map<String, String>): JSONObject = send(builder(path, query).get().build())

    private suspend fun post(path: String, action: String, form: Map<String, String>): JSONObject {
        val body = FormBody.Builder().apply { form.forEach { (k, v) -> add(k, v) } }.build()
        return send(builder(path, mapOf("action" to action)).post(body).build())
    }

    private suspend fun send(req: Request): JSONObject = withContext(Dispatchers.IO) {
        try {
            client.newCall(req).execute().use { res ->
                val text = res.body?.string().orEmpty()
                if (res.code == 401) {
                    clearToken()
                    throw ApiException("Please sign in again.")
                }
                try {
                    JSONObject(text)
                } catch (e: Exception) {
                    throw ApiException(if (res.code >= 500) "The server had a problem (HTTP ${res.code}). Please try again in a minute." else "Unexpected reply from the server (HTTP ${res.code}).")
                }
            }
        } catch (e: IOException) {
            throw ApiException("Can't reach WildFireCheck. Check your internet connection.")
        }
    }
}

/** Sign-in token and small settings, kept in the app's private storage. */
class Session(context: Context) {
    private val prefs = context.getSharedPreferences("wfc", Context.MODE_PRIVATE)

    var token: String?
        get() = prefs.getString("token", null)
        set(value) { prefs.edit().apply { if (value == null) remove("token") else putString("token", value) }.apply() }
}
