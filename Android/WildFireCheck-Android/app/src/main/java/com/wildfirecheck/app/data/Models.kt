package com.wildfirecheck.app.data

import org.json.JSONArray
import org.json.JSONObject
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import kotlin.math.roundToInt

// JSON shapes returned by https://www.wildfirecheck.com/MobileApi.ashx and /CommunityApi.ashx.

data class Fire(
    val id: String,
    val name: String,
    val discovered: String?,
    val status: String?,
    val zip: String?,
    val lat: Double,
    val lon: Double,
    val acres: Double?,
    val contained: String?,
    val windMph: Double?,
    val windDir: String?,
    val distance: Double,
) {
    /** Reported in the last 24 hours */
    val isNew: Boolean
        get() {
            val d = Dates.parse(discovered) ?: return false
            return System.currentTimeMillis() - d.time < 24L * 3600 * 1000
        }

    val acresText: String
        get() = acres?.let { if (it < 10) String.format(Locale.US, "%.1f", it) else String.format(Locale.US, "%,d", it.roundToInt()) } ?: "—"

    val containedText: String
        get() = contained?.takeIf { it.isNotBlank() }?.let { if (it.endsWith("%")) it else "$it%" } ?: "—"

    val windText: String
        get() {
            val dir = windDir.orEmpty()
            return windMph?.let { "${it.roundToInt()} mph $dir".trim() } ?: dir.ifBlank { "—" }
        }

    companion object {
        fun from(o: JSONObject) = Fire(
            id = o.str("id") ?: o.str("name") ?: "",
            name = o.str("name") ?: "Unnamed fire",
            discovered = o.str("discovered"),
            status = o.str("status"),
            zip = o.str("zip"),
            lat = o.optDouble("lat"),
            lon = o.optDouble("lon"),
            acres = o.dbl("acres"),
            contained = o.str("contained"),
            windMph = o.dbl("windMph"),
            windDir = o.str("windDir"),
            distance = o.optDouble("distance", 0.0),
        )
    }
}

data class AppUser(val id: Int, val name: String?, val email: String?, val needsName: Boolean) {
    companion object {
        fun from(o: JSONObject?) = o?.let {
            AppUser(it.optInt("id"), it.str("name"), it.str("email"), it.optBoolean("needsName"))
        }
    }
}

data class Subscription(
    val address: String?,
    val zip: String?,
    val lat: Double?,
    val lon: Double?,
    val emailAlerts: Boolean,
    /** Alert radius in miles: 5, 10, 25 or 50 */
    val radius: Int = 10,
    /** "zip" (ZIP centre), "gps" (current location) or "address" (older sign-ups with a street address) */
    val source: String = "address",
) {
    /** "ZIP 92887", "Current location (ZIP 92887)" or the street address */
    val placeText: String
        get() = when (source) {
            "zip" -> "ZIP ${zip ?: ""}".trim()
            "gps" -> "Current location" + (zip?.let { " (ZIP $it)" } ?: "")
            else -> address ?: zip?.let { "ZIP $it" } ?: "Your home"
        }

    companion object {
        fun from(o: JSONObject?) = o?.let {
            Subscription(
                it.str("address"), it.str("zip")?.let { z -> Regex("\\d{5}").find(z)?.value ?: z }, it.dbl("lat"), it.dbl("lon"),
                it.optBoolean("emailAlerts", true), it.optInt("radius", 10).takeIf { r -> r > 0 } ?: 10, it.str("source") ?: "address",
            )
        }
    }
}

data class Me(val user: AppUser?, val subscription: Subscription?, val unread: Int, val push: Boolean, val chatUnread: Int = 0)

data class AlertItem(
    val key: String,
    val fire: String,
    val distance: Double?,
    val acres: Double?,
    val contained: String?,
    val risk: String?,
    val direction: String?,
    val at: String?,
    val lat: Double?,
    val lon: Double?,
    val unread: Boolean,
    /** "alert" (a fire near home) or "message" (text sent by WildFireCheck from the admin panel) */
    val type: String = "alert",
    val body: String? = null,
) {
    val isMessage get() = type == "message"

    companion object {
        fun from(o: JSONObject) = AlertItem(
            type = o.str("type") ?: "alert",
            body = o.str("body"),
            key = o.str("key") ?: "",
            fire = o.str("fire") ?: "Wildfire",
            distance = o.dbl("distance"),
            acres = o.dbl("acres"),
            contained = o.str("contained"),
            risk = o.str("risk"),
            direction = o.str("direction"),
            at = o.str("at"),
            lat = o.dbl("lat"),
            lon = o.dbl("lon"),
            unread = o.optBoolean("unread"),
        )
    }
}

data class ChatGroup(
    val slug: String,
    val name: String,
    val description: String?,
    val place: String?,
    val distance: Double?,
    val inside: Boolean,
    val members: Int,
    val joined: Boolean,
    val lastMessageAt: String?,
    /** Unread messages for a member (0 otherwise) */
    val unread: Int = 0,
) {
    companion object {
        fun from(o: JSONObject) = ChatGroup(
            slug = o.optString("slug"),
            name = o.str("name") ?: "Group",
            description = o.str("description"),
            place = o.str("place"),
            distance = o.dbl("distance"),
            inside = o.optBoolean("inside"),
            members = o.optInt("members"),
            joined = o.optBoolean("joined"),
            lastMessageAt = o.str("lastMessageAt"),
            unread = o.optInt("unread"),
        )
    }
}

data class GroupInfo(
    val slug: String, val name: String, val description: String?, val joined: Boolean, val removed: Boolean, val isOwner: Boolean,
    /** Phone notifications for this group (members only; null if not a member) */
    val notify: Boolean? = null,
)

data class ChatMessage(
    val id: Long,
    val name: String,
    val body: String,
    val at: String?,
    val mine: Boolean,
    val canDelete: Boolean,
    val thumb: String?,
    val full: String?,
    val imageW: Int,
    val imageH: Int,
    /** "photo", "gif" (full = the animation) or "video" (full = the video, thumb = its preview picture) */
    val kind: String = "photo",
    /** Length of a voice message or video, in seconds (0 if unknown) */
    val seconds: Int = 0,
) {
    companion object {
        fun from(o: JSONObject): ChatMessage {
            val img = o.optJSONObject("image")
            return ChatMessage(
                id = o.optLong("id"),
                name = o.str("name") ?: "Neighbor",
                body = o.optString("body", ""),
                at = o.str("at"),
                mine = o.optBoolean("mine"),
                canDelete = o.optBoolean("canDelete"),
                thumb = img?.str("thumb"),
                full = img?.str("full"),
                imageW = img?.optInt("w") ?: 0,
                imageH = img?.optInt("h") ?: 0,
                kind = img?.str("kind") ?: "photo",
                seconds = img?.optInt("seconds") ?: 0,
            )
        }
    }
}

// ---------------------------------------------------------------- JSON helpers

/** String value, or null when missing/null/empty */
fun JSONObject.str(key: String): String? = if (isNull(key)) null else optString(key).takeIf { it.isNotEmpty() }

/** Number value, or null when missing/null */
fun JSONObject.dbl(key: String): Double? = if (isNull(key)) null else optDouble(key).takeIf { !it.isNaN() }

fun <T> JSONArray?.mapObjects(transform: (JSONObject) -> T): List<T> {
    if (this == null) return emptyList()
    return (0 until length()).mapNotNull { i -> optJSONObject(i)?.let(transform) }
}

// ---------------------------------------------------------------- formatting

object Dates {
    private fun fmt(pattern: String, zone: String) = SimpleDateFormat(pattern, Locale.US).apply { timeZone = TimeZone.getTimeZone(zone) }

    /** "2026-10-21T18:04:00Z" (UTC) or "2026-10-21T11:04:00" (Pacific time, as the fire data is stored) */
    fun parse(s: String?): Date? {
        if (s.isNullOrBlank()) return null
        return try {
            if (s.endsWith("Z")) fmt("yyyy-MM-dd'T'HH:mm:ss'Z'", "UTC").parse(s)
            else fmt("yyyy-MM-dd'T'HH:mm:ss", "America/Los_Angeles").parse(s.take(19))
        } catch (e: Exception) {
            null
        }
    }

    fun relative(s: String?): String {
        val d = parse(s) ?: return ""
        val sec = (System.currentTimeMillis() - d.time) / 1000
        return when {
            sec < 60 -> "just now"
            sec < 3600 -> "${sec / 60} min ago"
            sec < 86400 -> "${sec / 3600} h ago"
            else -> SimpleDateFormat("MMM d, h:mm a", Locale.US).format(d)
        }
    }

    fun short(s: String?): String = parse(s)?.let { SimpleDateFormat("MMM d, h:mm a", Locale.US).format(it) } ?: "—"
}

fun miles(d: Double?): String = when {
    d == null -> ""
    d < 10 -> String.format(Locale.US, "%.1f mi", d)
    else -> "${d.roundToInt()} mi"
}
