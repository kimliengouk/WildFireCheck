package com.wildfirecheck.app.ui

import android.location.Location
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.google.android.gms.maps.CameraUpdateFactory
import com.google.android.gms.maps.model.BitmapDescriptorFactory
import com.google.android.gms.maps.model.CameraPosition
import com.google.android.gms.maps.model.LatLng
import com.google.maps.android.compose.Circle
import com.google.maps.android.compose.GoogleMap
import com.google.maps.android.compose.MapProperties
import com.google.maps.android.compose.MapUiSettings
import com.google.maps.android.compose.Marker
import com.google.maps.android.compose.rememberCameraPositionState
import com.google.maps.android.compose.rememberMarkerState
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.data.LatLon
import com.wildfirecheck.app.data.LocationHelper
import com.wildfirecheck.app.data.miles
import kotlin.math.ln
import kotlin.math.max

/** Live map: fires around the chosen area, the search radius, and a card for the tapped fire. */
@Composable
fun MapScreen(vm: AppViewModel) {
    val context = LocalContext.current
    val hasLocation = remember { LocationHelper(context).hasPermission() }
    val start = vm.center ?: LatLon(34.05, -118.25) // Los Angeles until we know where you are
    val camera = rememberCameraPositionState {
        position = CameraPosition.fromLatLngZoom(LatLng(start.lat, start.lon), zoomFor(vm.radius))
    }

    // Move the map when a new area is searched, an alert is opened or a list row is tapped
    LaunchedEffect(vm.mapFocusId) {
        val target = vm.mapFocus ?: return@LaunchedEffect
        val isArea = vm.center?.let { it.lat == target.lat && it.lon == target.lon } ?: false
        camera.animate(CameraUpdateFactory.newLatLngZoom(LatLng(target.lat, target.lon), if (isArea) zoomFor(vm.radius) else 11.5f), 700)
    }

    // The map was dragged well away from the searched area → offer "Search this area"
    val showSearchHere by remember {
        derivedStateOf {
            val c = vm.center ?: return@derivedStateOf false
            if (camera.isMoving) return@derivedStateOf false
            val t = camera.position.target
            val out = FloatArray(1)
            Location.distanceBetween(c.lat, c.lon, t.latitude, t.longitude, out)
            out[0] / 1609.34 > max(2.0, vm.radius * 0.4)
        }
    }

    Box(Modifier.fillMaxSize()) {
        GoogleMap(
            modifier = Modifier.fillMaxSize(),
            cameraPositionState = camera,
            properties = MapProperties(isMyLocationEnabled = hasLocation),
            uiSettings = MapUiSettings(zoomControlsEnabled = false, myLocationButtonEnabled = hasLocation, mapToolbarEnabled = false),
            contentPadding = PaddingValues(top = 120.dp, bottom = 150.dp),
            onMapClick = { vm.selectedFire = null },
        ) {
            vm.center?.let { c ->
                Circle(
                    center = LatLng(c.lat, c.lon),
                    radius = vm.radius * 1609.34,
                    strokeColor = Brand.Ember.copy(alpha = 0.6f),
                    strokeWidth = 4f,
                    fillColor = Brand.Ember.copy(alpha = 0.06f),
                )
            }
            vm.fires.forEach { fire ->
                key(fire.id) {
                    Marker(
                        state = rememberMarkerState(key = fire.id, position = LatLng(fire.lat, fire.lon)),
                        title = fire.name,
                        snippet = miles(fire.distance) + " away",
                        icon = BitmapDescriptorFactory.defaultMarker(if (fire.isNew) BitmapDescriptorFactory.HUE_RED else BitmapDescriptorFactory.HUE_ORANGE),
                        zIndex = if (vm.selectedFire?.id == fire.id) 2f else if (fire.isNew) 1f else 0f,
                        onClick = {
                            vm.selectedFire = fire
                            true // we show our own card instead of the default bubble
                        },
                    )
                }
            }
        }

        Column(Modifier.fillMaxWidth().padding(12.dp).align(Alignment.TopCenter), horizontalAlignment = Alignment.CenterHorizontally) {
            LocationBar(vm)
            AnimatedVisibility(showSearchHere) {
                Button(
                    onClick = { val t = camera.position.target; vm.searchHere(LatLon(t.latitude, t.longitude)) },
                    modifier = Modifier.padding(top = 8.dp),
                ) {
                    Icon(Icons.Filled.Refresh, contentDescription = null)
                    Text("  Search this area")
                }
            }
        }

        Box(Modifier.fillMaxWidth().padding(12.dp).align(Alignment.BottomCenter)) {
            val fire = vm.selectedFire
            if (fire != null) FireCard(fire, onClose = { vm.selectedFire = null })
            else SummaryCard(vm)
        }
    }
}

/** Zoom level that fits the search circle on a phone screen */
private fun zoomFor(radiusMiles: Double): Float {
    val z = 14.6 - ln(max(1.0, radiusMiles) * 1.6) / ln(2.0)
    return z.coerceIn(5.0, 14.0).toFloat()
}
