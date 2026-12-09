package com.wildfirecheck.app.data

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.pm.PackageManager
import android.location.Geocoder
import androidx.core.content.ContextCompat
import com.google.android.gms.location.LocationServices
import com.google.android.gms.location.Priority
import com.google.android.gms.tasks.CancellationTokenSource
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.tasks.await
import kotlinx.coroutines.withContext
import java.util.Locale

data class LatLon(val lat: Double, val lon: Double)

data class Place(val point: LatLon, val label: String, val zip: String?)

/** Current position (one-shot) and address / ZIP lookups. */
class LocationHelper(private val context: Context) {

    fun hasPermission(): Boolean =
        ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.ACCESS_FINE_LOCATION) == PackageManager.PERMISSION_GRANTED

    @SuppressLint("MissingPermission")
    suspend fun current(): LatLon? {
        if (!hasPermission()) return null
        return try {
            val client = LocationServices.getFusedLocationProviderClient(context)
            val loc = client.getCurrentLocation(Priority.PRIORITY_BALANCED_POWER_ACCURACY, CancellationTokenSource().token).await()
                ?: client.lastLocation.await()
            loc?.let { LatLon(it.latitude, it.longitude) }
        } catch (e: Exception) {
            null
        }
    }

    /** "92887" → Yorba Linda, CA */
    suspend fun lookupZip(zip: String): Place? = geocode("$zip, USA")

    /** Home address for alert sign-up */
    @Suppress("DEPRECATION")
    suspend fun geocode(text: String): Place? = withContext(Dispatchers.IO) {
        try {
            if (!Geocoder.isPresent()) return@withContext null
            val a = Geocoder(context, Locale.US).getFromLocationName(text, 1)?.firstOrNull() ?: return@withContext null
            val city = listOfNotNull(a.locality, a.adminArea?.let { stateCode(it) }).joinToString(", ")
            Place(LatLon(a.latitude, a.longitude), city.ifBlank { text }, a.postalCode)
        } catch (e: Exception) {
            null
        }
    }

    /** Coordinates → 5-digit ZIP code (for "Use my current location") */
    @Suppress("DEPRECATION")
    suspend fun zipAt(p: LatLon): String? = withContext(Dispatchers.IO) {
        try {
            if (!Geocoder.isPresent()) return@withContext null
            val a = Geocoder(context, Locale.US).getFromLocation(p.lat, p.lon, 1)?.firstOrNull() ?: return@withContext null
            a.postalCode?.let { Regex("\\d{5}").find(it)?.value }
        } catch (e: Exception) {
            null
        }
    }

    /** Coordinates → "Yorba Linda, CA" */
    @Suppress("DEPRECATION")
    suspend fun placeName(p: LatLon): String? = withContext(Dispatchers.IO) {
        try {
            if (!Geocoder.isPresent()) return@withContext null
            val a = Geocoder(context, Locale.US).getFromLocation(p.lat, p.lon, 1)?.firstOrNull() ?: return@withContext null
            listOfNotNull(a.locality, a.adminArea?.let { stateCode(it) }).joinToString(", ").ifBlank { null }
        } catch (e: Exception) {
            null
        }
    }

    private fun stateCode(name: String): String = STATES[name] ?: name

    private companion object {
        val STATES = mapOf(
            "California" to "CA", "Oregon" to "OR", "Washington" to "WA", "Nevada" to "NV", "Arizona" to "AZ",
            "Idaho" to "ID", "Utah" to "UT", "Colorado" to "CO", "New Mexico" to "NM", "Texas" to "TX", "Montana" to "MT",
        )
    }
}

/** Remembers the last searched area and radius between launches. */
class Prefs(context: Context) {
    private val p = context.getSharedPreferences("wfc", Context.MODE_PRIVATE)

    var radius: Double
        get() = p.getFloat("radius", 5f).toDouble()
        set(v) { p.edit().putFloat("radius", v.toFloat()).apply() }

    var center: Pair<LatLon, String>?
        get() {
            if (!p.contains("lat")) return null
            return LatLon(p.getFloat("lat", 0f).toDouble(), p.getFloat("lon", 0f).toDouble()) to (p.getString("label", null) ?: "Your area")
        }
        set(v) {
            p.edit().apply {
                if (v == null) { remove("lat"); remove("lon"); remove("label") }
                else { putFloat("lat", v.first.lat.toFloat()); putFloat("lon", v.first.lon.toFloat()); putString("label", v.second) }
            }.apply()
        }

    /** True when the saved area was chosen by hand (ZIP or "Search this area"): keep it at launch instead of GPS. */
    var centerManual: Boolean
        get() = p.getBoolean("centerManual", false)
        set(v) { p.edit().putBoolean("centerManual", v).apply() }

    var pushToken: String?
        get() = p.getString("pushToken", null)
        set(v) { p.edit().putString("pushToken", v).apply() }
}
