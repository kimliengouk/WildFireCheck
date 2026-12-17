package com.wildfirecheck.app.data

import android.Manifest
import android.app.AlarmManager
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.os.Build
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.wildfirecheck.app.MainActivity
import com.wildfirecheck.app.R
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.util.concurrent.TimeUnit
import kotlin.math.abs

/*
 * Smart plug (Plug tab), for a Shelly plug (Shelly Plus Plug US). The app talks to the plug directly:
 *   - at home, over Wi-Fi:  http://<plug IP>/rpc/Switch.Set?id=0&on=true&toggle_after=900
 *   - away, through Shelly Cloud:  POST https://<server>/v2/devices/api/set/switch?auth_key=…
 * The off-timer runs ON THE PLUG ("toggle_after"), so it turns off on time even if the phone, the app
 * or the internet is gone.
 *
 * "On till I turn off" has a 2-hour safety limit: the plug is switched on with a 2 h 5 min off-timer and
 * after 2 hours a notification asks "Keep it on?". With no answer the plug turns itself off; "Keep on"
 * restarts the timer for another 2 hours.
 */

enum class PlugConnection(val title: String) { AUTO("Automatic (home Wi-Fi first)"), LOCAL("Home Wi-Fi only"), CLOUD("Shelly Cloud only") }
enum class PlugMode { OFF, TIMED, HOLD }

data class PlugConfig(
    val name: String = "Smart plug",
    val shellyIp: String = "",
    val shellyDeviceId: String = "",
    val shellyServer: String = "",
    val authKey: String = "",
    val connection: PlugConnection = PlugConnection.AUTO,
) {
    val hasLocal get() = shellyIp.isNotBlank()
    val hasCloud get() = shellyDeviceId.isNotBlank() && shellyServer.isNotBlank() && authKey.isNotBlank()
    val isConfigured get() = hasLocal || hasCloud
}

class PlugException(message: String) : Exception(message)

object PlugController {
    const val HOLD_LIMIT_MS = 2 * 60 * 60 * 1000L   // ask after 2 hours
    const val HOLD_GRACE_MS = 5 * 60 * 1000L        // Shelly turns off 5 minutes later if nobody answers
    const val MIN_MINUTES = 1
    const val MAX_MINUTES = 120                     // longer runs use "On till I turn off" (asks every 2 hours)
    const val CHANNEL = "smart_plug"
    const val NOTIFICATION_ID = 4201

    private lateinit var prefs: SharedPreferences
    private val lock = Mutex()
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)

    var config by mutableStateOf(PlugConfig())
        private set
    var isOn by mutableStateOf<Boolean?>(null)
        private set
    var endsAt by mutableStateOf<Long?>(null)   // epoch ms when it turns off by itself
        private set
    var mode by mutableStateOf(PlugMode.OFF)
        private set
    var busy by mutableStateOf(false)
        private set
    var message by mutableStateOf<String?>(null)
        private set
    var error by mutableStateOf<String?>(null)
        private set
    var via by mutableStateOf<String?>(null)
        private set
    /** Minutes last used with "Turn on" (the box starts with it; 15 the first time). */
    var lastMinutes by mutableStateOf(15)
        private set

    private val local = OkHttpClient.Builder().connectTimeout(3, TimeUnit.SECONDS).readTimeout(4, TimeUnit.SECONDS).build()
    private val cloud = OkHttpClient.Builder().connectTimeout(10, TimeUnit.SECONDS).readTimeout(15, TimeUnit.SECONDS).build()

    fun init(context: Context) {
        // Private to this app (MODE_PRIVATE); android:allowBackup="false" keeps it out of backups
        prefs = context.applicationContext.getSharedPreferences("smart_plug", Context.MODE_PRIVATE)
        config = PlugConfig(
            name = prefs.getString("name", "Smart plug") ?: "Smart plug",
            shellyIp = prefs.getString("ip", "") ?: "",
            shellyDeviceId = prefs.getString("deviceId", "") ?: "",
            shellyServer = prefs.getString("server", "") ?: "",
            authKey = prefs.getString("authKey", "") ?: "",
            connection = runCatching { PlugConnection.valueOf(prefs.getString("connection", "AUTO")!!) }.getOrDefault(PlugConnection.AUTO),
        )
        lastMinutes = prefs.getInt("minutes", 15)
        mode = runCatching { PlugMode.valueOf(prefs.getString("mode", "OFF")!!) }.getOrDefault(PlugMode.OFF)
        endsAt = prefs.getLong("endsAt", 0L).takeIf { it > 0 }
        if ((endsAt ?: Long.MAX_VALUE) < System.currentTimeMillis()) { mode = PlugMode.OFF; endsAt = null }
    }

    fun save(c: PlugConfig) {
        config = c
        prefs.edit()
            .putString("name", c.name)
            .putString("ip", c.shellyIp.trim()).putString("deviceId", c.shellyDeviceId.trim())
            .putString("server", c.shellyServer.trim()).putString("authKey", c.authKey.trim())
            .putString("connection", c.connection.name)
            .apply()
        isOn = null; via = null; error = null; message = null
    }

    private fun setState(on: Boolean, m: PlugMode, ends: Long?) {
        isOn = on; mode = m; endsAt = ends
        prefs.edit().putString("mode", m.name).putLong("endsAt", ends ?: 0L).apply()
    }

    // ------------------------------------------------------------ buttons

    /** "Turn on" for the minutes in the box (1–120). */
    suspend fun turnOn(context: Context, minutes: Int): Boolean {
        if (minutes !in MIN_MINUTES..MAX_MINUTES) {
            error = "Enter between $MIN_MINUTES and $MAX_MINUTES minutes. For longer, use On till I turn off."
            return false
        }
        lastMinutes = minutes
        prefs.edit().putInt("minutes", minutes).apply()
        return turnOnFor(context, minutes)
    }

    private suspend fun turnOnFor(context: Context, minutes: Int) = perform("On for $minutes minute${if (minutes == 1) "" else "s"}.") {
        PlugAlarm.cancel(context)
        val seconds = minutes * 60
        shellySet(true, seconds)
        setState(true, PlugMode.TIMED, System.currentTimeMillis() + seconds * 1000L)
    }

    suspend fun turnOnHold(context: Context) = perform("On. After 2 hours you'll be asked whether to keep it on.") { startHold(context) }

    suspend fun keepOn(context: Context) = perform("Kept on for another 2 hours.") { startHold(context) }

    suspend fun turnOff(context: Context) = perform("Off.") {
        PlugAlarm.cancel(context)
        shellySet(false, null)
        setState(false, PlugMode.OFF, null)
    }

    private suspend fun startHold(context: Context) {
        val now = System.currentTimeMillis()
        shellySet(true, ((HOLD_LIMIT_MS + HOLD_GRACE_MS) / 1000).toInt())
        setState(true, PlugMode.HOLD, now + HOLD_LIMIT_MS + HOLD_GRACE_MS)
        PlugAlarm.schedule(context, now + HOLD_LIMIT_MS)
    }

    /** Runs one command at a time; the result goes to message / error. Returns true when it worked. */
    private suspend fun perform(success: String, work: suspend () -> Unit): Boolean = lock.withLock {
        busy = true; error = null; message = null
        try {
            work(); message = success; true
        } catch (e: Exception) {
            error = e.message ?: "Something went wrong."; false
        } finally {
            busy = false
        }
    }

    // ------------------------------------------------------------ status

    suspend fun refresh() {
        if (!config.isConfigured) return
        try {
            val sw = shellyStatus()
            error = null
            val on = sw.optBoolean("output", false)
            val started = sw.optDouble("timer_started_at", 0.0)
            val duration = sw.optDouble("timer_duration", 0.0)
            when {
                on && started > 0 && duration > 0 -> {
                    val hold = abs(duration * 1000 - (HOLD_LIMIT_MS + HOLD_GRACE_MS)) < 1000
                    setState(true, if (hold) PlugMode.HOLD else PlugMode.TIMED, ((started + duration) * 1000).toLong())
                }
                on -> setState(true, PlugMode.HOLD, null) // on without a timer (Shelly app or the button on the plug)
                else -> setState(false, PlugMode.OFF, null)
            }
        } catch (e: Exception) {
            error = e.message
        }
    }

    // ------------------------------------------------------------ Shelly

    private enum class Route { LOCAL, CLOUD }

    private fun routes(): List<Route> = when (config.connection) {
        PlugConnection.LOCAL -> if (config.hasLocal) listOf(Route.LOCAL) else emptyList()
        PlugConnection.CLOUD -> if (config.hasCloud) listOf(Route.CLOUD) else emptyList()
        PlugConnection.AUTO -> listOfNotNull(Route.LOCAL.takeIf { config.hasLocal }, Route.CLOUD.takeIf { config.hasCloud })
    }

    /** Home Wi-Fi first (short timeout), then Shelly Cloud. */
    private suspend fun <T> viaRoutes(work: suspend (Route) -> T): T {
        val list = routes()
        if (list.isEmpty()) throw PlugException("Finish setting up the plug (tap Setup).")
        var last: Exception? = null
        for (r in list) {
            try {
                val result = work(r)
                via = if (r == Route.LOCAL) "home Wi-Fi" else "Shelly Cloud"
                return result
            } catch (e: Exception) { last = e }
        }
        throw last ?: PlugException("Couldn't reach the plug.")
    }

    private suspend fun shellySet(on: Boolean, toggleAfter: Int?) = viaRoutes { route ->
        when (route) {
            Route.LOCAL -> localGet("/rpc/Switch.Set?id=0&on=$on" + (toggleAfter?.let { "&toggle_after=$it" } ?: ""))
            Route.CLOUD -> cloudPost("/v2/devices/api/set/switch", JSONObject().apply {
                put("id", config.shellyDeviceId.trim()); put("channel", 0); put("on", on)
                if (toggleAfter != null) put("toggle_after", toggleAfter)
            })
        }
        Unit
    }

    private suspend fun shellyStatus(): JSONObject = viaRoutes { route ->
        when (route) {
            Route.LOCAL -> localGet("/rpc/Switch.GetStatus?id=0") as JSONObject
            Route.CLOUD -> {
                val reply = cloudPost("/v2/devices/api/get", JSONObject().apply {
                    put("ids", JSONArray().put(config.shellyDeviceId.trim())); put("select", JSONArray().put("status"))
                })
                findSwitch(reply) ?: throw PlugException("Shelly Cloud didn't return the plug's status. Is it online in the Shelly app?")
            }
        }
    }

    private fun clean(s: String) = s.trim().removePrefix("http://").removePrefix("https://").trimEnd('/')

    private suspend fun localGet(path: String): Any = withContext(Dispatchers.IO) {
        val host = clean(config.shellyIp)
        val req = Request.Builder().url("http://$host$path").get().build()
        try {
            local.newCall(req).execute().use { resp ->
                if (resp.code == 401) throw PlugException("The plug has a password set. Turn off its password (Shelly app → plug → Settings → Authentication), or use Shelly Cloud only.")
                val body = resp.body?.string().orEmpty()
                val json = runCatching { JSONObject(body) }.getOrElse { JSONObject() }
                if (json.has("code") && json.has("message")) throw PlugException("Plug said: ${json.optString("message")}")
                json
            }
        } catch (e: IOException) {
            throw PlugException("Couldn't reach the plug on your Wi-Fi ($host).")
        }
    }

    private suspend fun cloudPost(path: String, body: JSONObject): Any = withContext(Dispatchers.IO) {
        val url = "https://${clean(config.shellyServer)}$path".toHttpUrlOrNull()?.newBuilder()
            ?.addQueryParameter("auth_key", config.authKey.trim())?.build()
            ?: throw PlugException("Check the Shelly Cloud server address.")
        val req = Request.Builder().url(url).post(body.toString().toRequestBody("application/json".toMediaType())).build()
        try {
            cloud.newCall(req).execute().use { resp ->
                when {
                    resp.code == 401 || resp.code == 403 -> throw PlugException("Shelly Cloud refused the key. Copy the Authorization cloud key again (it changes when you change your Shelly password).")
                    resp.code == 429 -> throw PlugException("Shelly Cloud allows one command per second. Try again.")
                    resp.code >= 400 -> throw PlugException("Shelly Cloud error ${resp.code}. Check the device ID and that the plug is online in the Shelly app.")
                }
                val text = resp.body?.string().orEmpty().trim()
                when {
                    text.startsWith("[") -> JSONArray(text)
                    text.startsWith("{") -> JSONObject(text)
                    else -> JSONObject()
                }
            }
        } catch (e: IOException) {
            throw PlugException("Couldn't reach Shelly Cloud. Check your internet connection.")
        }
    }

    /** Finds the "switch:0" status object anywhere in a Shelly Cloud reply. */
    private fun findSwitch(any: Any?): JSONObject? {
        when (any) {
            is JSONObject -> {
                any.optJSONObject("switch:0")?.let { return it }
                for (k in any.keys()) findSwitch(any.opt(k))?.let { return it }
            }
            is JSONArray -> for (i in 0 until any.length()) findSwitch(any.opt(i))?.let { return it }
        }
        return null
    }

}

/** The 2-hour check: an alarm shows a notification with "Keep on 2 more hours" / "Turn off now". */
object PlugAlarm {
    const val ACTION_CHECK = "com.wildfirecheck.app.PLUG_CHECK"
    const val ACTION_KEEP_ON = "com.wildfirecheck.app.PLUG_KEEP_ON"
    const val ACTION_TURN_OFF = "com.wildfirecheck.app.PLUG_TURN_OFF"

    private fun pending(context: Context, action: String, code: Int): PendingIntent =
        PendingIntent.getBroadcast(context, code, Intent(context, PlugReceiver::class.java).setAction(action),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

    fun schedule(context: Context, atMillis: Long) {
        val am = context.getSystemService(AlarmManager::class.java) ?: return
        // Inexact but allowed while the phone sleeps (no special permission). If it's a little late, the Shelly
        // plug has already switched itself off at 2 h 5 min, and "Keep on" simply turns it back on.
        am.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, atMillis, pending(context, ACTION_CHECK, 1))
    }

    fun cancel(context: Context) {
        context.getSystemService(AlarmManager::class.java)?.cancel(pending(context, ACTION_CHECK, 1))
        NotificationManagerCompat.from(context).cancel(PlugController.NOTIFICATION_ID)
    }

    fun showCheck(context: Context) {
        val c = PlugController.config
        val open = PendingIntent.getActivity(context, 4,
            Intent(context, MainActivity::class.java).putExtra("type", "plug").addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        val text = "It's been on for 2 hours. It turns off by itself in 5 minutes unless you keep it on."
        val n = NotificationCompat.Builder(context, PlugController.CHANNEL)
            .setSmallIcon(R.drawable.ic_stat_flame)
            .setContentTitle("${c.name} is still on")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_REMINDER)
            .setContentIntent(open)
            .setAutoCancel(true)
            .addAction(0, "Keep on 2 more hours", pending(context, ACTION_KEEP_ON, 2))
            .addAction(0, "Turn off now", pending(context, ACTION_TURN_OFF, 3))
            .build()
        val nm = context.getSystemService(NotificationManager::class.java)
        if (nm == null || !nm.areNotificationsEnabled()) return
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        nm.notify(PlugController.NOTIFICATION_ID, n)
    }
}

class PlugReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val app = context.applicationContext
        when (intent.action) {
            PlugAlarm.ACTION_CHECK -> PlugAlarm.showCheck(app)
            PlugAlarm.ACTION_KEEP_ON, PlugAlarm.ACTION_TURN_OFF -> {
                NotificationManagerCompat.from(app).cancel(PlugController.NOTIFICATION_ID)
                val pending = goAsync() // up to ~10 s to send the command
                PlugController.scope.launch {
                    try {
                        if (intent.action == PlugAlarm.ACTION_KEEP_ON) PlugController.keepOn(app) else PlugController.turnOff(app)
                    } finally { pending.finish() }
                }
            }
        }
    }
}
