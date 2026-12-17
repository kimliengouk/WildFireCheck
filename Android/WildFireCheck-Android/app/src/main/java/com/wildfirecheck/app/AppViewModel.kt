package com.wildfirecheck.app

import android.app.Application
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.google.firebase.FirebaseApp
import com.google.firebase.messaging.FirebaseMessaging
import com.wildfirecheck.app.data.AlertItem
import com.wildfirecheck.app.data.Api
import com.wildfirecheck.app.data.AppUser
import com.wildfirecheck.app.data.Fire
import com.wildfirecheck.app.data.LatLon
import com.wildfirecheck.app.data.LocationHelper
import com.wildfirecheck.app.data.Prefs
import com.wildfirecheck.app.data.Subscription
import com.wildfirecheck.app.push.PushEvents
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.tasks.await

enum class Tab { MAP, LIST, CHAT, PLUG }

/** Everything the screens share: the signed-in person, nearby fires, the bell count and navigation. */
class AppViewModel(app: Application) : AndroidViewModel(app) {
    private val location = LocationHelper(app)
    private val prefs = Prefs(app)

    // Account
    var user by mutableStateOf<AppUser?>(null)
        private set
    var subscription by mutableStateOf<Subscription?>(null)
        private set
    val isSignedIn get() = user != null

    // Bell (fire alerts + messages from WildFireCheck) and Chat tab (unread chat messages)
    var unread by mutableIntStateOf(0)
        private set
    var chatUnread by mutableIntStateOf(0)
        private set

    // Chat: a group to open (from a tapped notification) and the open group's notification switch
    var pendingChat by mutableStateOf<Pair<String, String?>?>(null)
    var roomNotify by mutableStateOf<Boolean?>(null)

    // Fires
    var fires by mutableStateOf<List<Fire>>(emptyList())
        private set
    var firesLoading by mutableStateOf(false)
        private set
    var firesError by mutableStateOf<String?>(null)
        private set
    var lastUpdated by mutableStateOf<Long?>(null)
        private set
    var center by mutableStateOf<LatLon?>(null)
        private set
    var centerLabel by mutableStateOf("Finding your location…")
        private set
    var radius by mutableStateOf(prefs.radius)
        private set

    // Navigation
    var tab by mutableStateOf(Tab.MAP)
    var showAlerts by mutableStateOf(false)
    var showAccount by mutableStateOf(false)
    var selectedFire by mutableStateOf<Fire?>(null)
    /** Changes whenever the map should move (new search, tapped alert or list row) */
    var mapFocus by mutableStateOf<LatLon?>(null)
        private set
    var mapFocusId by mutableIntStateOf(0)
        private set

    private var started = false

    init {
        // Server pushed a new alert while the app is open → refresh the bell
        viewModelScope.launch { PushEvents.alerts.collect { refreshBadge() } }
        viewModelScope.launch {
            while (true) {
                delay(60_000)
                refreshBadge()
            }
        }
    }

    fun start(locationAllowed: Boolean) {
        if (started) return
        started = true
        viewModelScope.launch {
            refreshMe()
            val saved = prefs.center
            if (saved != null) {
                center = saved.first
                centerLabel = saved.second
                focusMap(saved.first)
                refreshFires()
            }
            // A ZIP or area the person picked stays put; the location button switches back to GPS.
            if (locationAllowed && (saved == null || !prefs.centerManual)) useMyLocation(userTapped = false)
            else if (saved == null) {
                centerLabel = "Enter a ZIP code"
                firesError = "Location is off. Enter a ZIP code to check for fires."
            }
        }
    }

    // ------------------------------------------------------------ fires

    fun refreshFires() = viewModelScope.launch { loadFires() }

    private suspend fun loadFires() {
        val c = center ?: return
        firesLoading = true
        try {
            fires = Api.fires(c.lat, c.lon, radius)
            firesError = null
            lastUpdated = System.currentTimeMillis()
            selectedFire = selectedFire?.let { s -> fires.firstOrNull { it.id == s.id } }
        } catch (e: Exception) {
            firesError = e.message
        } finally {
            firesLoading = false
        }
    }

    fun changeRadius(r: Double) {
        radius = r
        prefs.radius = r
        refreshFires()
    }

    fun useMyLocation(userTapped: Boolean = true) = viewModelScope.launch {
        if (!location.hasPermission()) {
            if (userTapped || center == null) firesError = "Location permission is off. Allow it in Settings → Apps → WildFireCheck → Permissions, or enter a ZIP code."
            if (center == null) centerLabel = "Enter a ZIP code"
            return@launch
        }
        if (userTapped) centerLabel = "Finding your location…"
        val here = location.current()
        if (here == null) {
            if (userTapped || center == null) firesError = "Couldn't get your location. Turn on Location on your phone, or enter a ZIP code."
            if (center == null) centerLabel = "Enter a ZIP code" else prefs.center?.let { centerLabel = it.second }
            return@launch
        }
        prefs.centerManual = false
        moveCenter(here, null, moveMap = true)
    }

    /** Returns false (and sets an error) if the ZIP can't be found */
    suspend fun useZip(zip: String): Boolean {
        val z = zip.filter { it.isDigit() }
        if (z.length != 5) { firesError = "Enter a 5-digit ZIP code."; return false }
        val place = location.lookupZip(z) ?: run { firesError = "We couldn't find ZIP $z."; return false }
        prefs.centerManual = true
        moveCenter(place.point, "${place.label} $z", moveMap = true)
        return true
    }

    fun searchHere(p: LatLon) = viewModelScope.launch {
        prefs.centerManual = true
        moveCenter(p, null, moveMap = false)
    }

    private suspend fun moveCenter(p: LatLon, label: String?, moveMap: Boolean) {
        center = p
        centerLabel = label ?: "Your area"
        if (moveMap) focusMap(p)
        loadFires()
        if (label == null) location.placeName(p)?.let { centerLabel = it }
        prefs.center = p to centerLabel
    }

    fun focusMap(p: LatLon) {
        mapFocus = p
        mapFocusId++
    }

    fun show(fire: Fire) {
        selectedFire = fire
        tab = Tab.MAP
        focusMap(LatLon(fire.lat, fire.lon))
    }

    fun open(alert: AlertItem) {
        if (alert.isMessage) return // messages have nothing to show on the map
        showAlerts = false
        tab = Tab.MAP
        if (alert.lat != null && alert.lon != null) {
            focusMap(LatLon(alert.lat, alert.lon))
            selectedFire = fires.firstOrNull { it.name == alert.fire }
        }
    }

    // ------------------------------------------------------------ account

    suspend fun refreshMe() {
        if (Api.token == null) { clearAccount(); return }
        try {
            val me = Api.me()
            user = me.user
            subscription = me.subscription
            unread = me.unread
            chatUnread = me.chatUnread
            if (user == null) Api.clearToken() else registerPush()
        } catch (e: Exception) {
            if (Api.token == null) clearAccount() // signed out by the server; otherwise offline: keep what we have
        }
    }

    suspend fun signedIn(token: String) {
        Api.saveToken(token)
        refreshMe()
    }

    fun signOut() = viewModelScope.launch {
        prefs.pushToken?.let { try { Api.unregisterDevice(it) } catch (_: Exception) { } }
        Api.signOut()
        Api.clearToken()
        clearAccount()
    }

    private fun clearAccount() {
        user = null
        subscription = null
        unread = 0
        chatUnread = 0
    }

    /** Turns on alerts for a ZIP code + radius (or updates them). [gps] = exact point from "Use my current location". */
    suspend fun saveAlerts(zip: String, radius: Int, emailAlerts: Boolean, gps: LatLon?): String {
        val msg = Api.subscribe(zip, radius, emailAlerts, gps = gps)
        refreshMe()
        registerPush()
        return msg
    }

    /** Only the "also by email" switch changed: keep the saved place exactly as it is. */
    suspend fun setEmailAlerts(on: Boolean): String {
        val sub = subscription ?: throw com.wildfirecheck.app.data.ApiException("Turn on alerts first.")
        val point = if (sub.lat != null && sub.lon != null) LatLon(sub.lat, sub.lon) else null
        val msg = when {
            sub.source == "address" && sub.address != null && point != null -> Api.subscribe(sub.zip, sub.radius, on, address = sub.address, addressPoint = point)
            sub.source == "gps" && point != null -> Api.subscribe(sub.zip, sub.radius, on, gps = point)
            else -> Api.subscribe(sub.zip, sub.radius, on)
        }
        refreshMe()
        return msg
    }

    // ------------------------------------------------------------ chat: where to look for groups

    /** The Chat tab's own search point (ZIP code or current location). Until set, the map's area is used. */
    var chatCenter by mutableStateOf<LatLon?>(null)
    var chatLabel by mutableStateOf<String?>(null)
    val chatPoint: LatLon? get() = chatCenter ?: center
    val chatPlace: String get() = chatLabel ?: centerLabel

    /** Groups near a ZIP code. Returns an error message, or null when it worked. */
    suspend fun chatUseZip(zip: String): String? {
        val z = zip.filter { it.isDigit() }
        if (z.length != 5) return "Enter a 5-digit ZIP code."
        val place = location.lookupZip(z) ?: return "We couldn't find ZIP $z."
        chatCenter = place.point
        chatLabel = "${place.label} $z".trim()
        return null
    }

    /** Groups near this phone. Returns an error message, or null when it worked. */
    suspend fun chatUseMyLocation(): String? {
        if (!location.hasPermission()) return "Location permission is off. Allow it in Settings → Apps → WildFireCheck → Permissions, or enter a ZIP code."
        val p = location.current() ?: return "Couldn't get your location. Turn on Location on your phone, or enter a ZIP code."
        chatCenter = p
        chatLabel = "Current location"
        location.placeName(p)?.let { chatLabel = it }
        return null
    }

    /** "Use my current location" for alerts: this phone's position and its ZIP code (null if location is off/unknown). */
    suspend fun currentPlaceForAlerts(): Pair<LatLon, String?>? {
        if (!location.hasPermission()) return null
        val p = location.current() ?: return null
        return p to location.zipAt(p)
    }

    // ------------------------------------------------------------ bell

    suspend fun refreshBadge() {
        if (!isSignedIn) return
        try {
            val (alerts, chat) = Api.badge()
            unread = alerts
            chatUnread = chat
        } catch (_: Exception) { }
    }

    fun refreshBadgeNow() = viewModelScope.launch { refreshBadge() }

    // ------------------------------------------------------------ chat

    /** Tapped a chat notification: switch to Chat and open that group */
    fun openChat(slug: String, name: String?) {
        tab = Tab.CHAT
        pendingChat = slug to name
    }

    /** The bell switch in an open group. Returns the message to show. */
    suspend fun setRoomNotify(slug: String, on: Boolean): String {
        val old = roomNotify
        roomNotify = on
        return try {
            Api.setNotify(slug, on)
        } catch (e: Exception) {
            roomNotify = old
            e.message ?: "Couldn't change notifications."
        }
    }

    suspend fun markAlertsRead() {
        if (!isSignedIn || unread == 0) return
        try { Api.markAlertsRead(); unread = 0 } catch (_: Exception) { }
    }

    // ------------------------------------------------------------ push

    /** Gets this phone's Firebase token and gives it to the server (only works with google-services.json). */
    suspend fun registerPush() {
        if (!isSignedIn) return
        if (FirebaseApp.getApps(getApplication<Application>()).isEmpty()) return
        try {
            val t = FirebaseMessaging.getInstance().token.await()
            prefs.pushToken = t
            Api.registerDevice(t)
        } catch (_: Exception) { }
    }

    /** Called by the push service when Firebase rotates the token. */
    fun onNewPushToken(token: String) = viewModelScope.launch {
        prefs.pushToken = token
        if (isSignedIn) try { Api.registerDevice(token) } catch (_: Exception) { }
    }
}
