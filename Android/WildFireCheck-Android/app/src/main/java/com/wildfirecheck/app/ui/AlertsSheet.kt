package com.wildfirecheck.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Campaign
import androidx.compose.material.icons.filled.LocalFireDepartment
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.data.AlertItem
import com.wildfirecheck.app.data.Api
import com.wildfirecheck.app.data.Dates
import com.wildfirecheck.app.data.miles
import com.wildfirecheck.app.push.PushEvents
import kotlin.math.roundToInt

/** The bell: fires the server matched to this person's home, newest first. Opening it clears the count. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AlertsSheet(vm: AppViewModel) {
    var alerts by remember { mutableStateOf<List<AlertItem>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var error by remember { mutableStateOf<String?>(null) }

    suspend fun load() {
        try {
            alerts = Api.alerts()
            error = null
            vm.markAlertsRead() // seen: clear the bell (the dots stay until next time)
        } catch (e: Exception) {
            error = e.message
        } finally {
            loading = false
        }
    }

    LaunchedEffect(vm.isSignedIn) {
        if (!vm.isSignedIn) { loading = false; return@LaunchedEffect }
        load()
    }
    // A notification arrived while the list is open → show it right away
    LaunchedEffect(Unit) { PushEvents.alerts.collect { if (vm.isSignedIn) load() } }

    ModalBottomSheet(onDismissRequest = { vm.showAlerts = false }, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.fillMaxWidth().heightIn(min = 300.dp).padding(horizontal = 16.dp)) {
            Text("Alerts", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold, modifier = Modifier.padding(bottom = 8.dp))
            when {
                !vm.isSignedIn -> Empty(
                    "Get fire alerts",
                    "Sign in and add your ZIP code. We'll notify you when a new fire is detected nearby.",
                    "Sign in",
                ) { vm.showAlerts = false; vm.showAccount = true }
                loading -> Box(Modifier.fillMaxWidth().padding(40.dp), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                alerts.isEmpty() -> Empty(
                    "No alerts yet",
                    if (vm.subscription == null) "Add your ZIP code in your account to start receiving alerts."
                    else "We'll notify you here when a fire is detected within ${vm.subscription?.radius ?: 10} miles of ${vm.subscription?.placeText ?: "your area"}.",
                    if (vm.subscription == null) "Set up alerts" else null,
                ) { vm.showAlerts = false; vm.showAccount = true }
                else -> LazyColumn(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    error?.let { e -> item { Text(e, color = Brand.Danger) } }
                    items(alerts, key = { it.key }) { a ->
                        if (a.isMessage) MessageRow(a) else AlertRow(a) { vm.open(a) }
                        HorizontalDivider()
                    }
                    item {
                        Text(
                            "Alerts are informational and based on public fire data, which can be delayed. Always follow official evacuation orders.",
                            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                            modifier = Modifier.padding(vertical = 16.dp),
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun Empty(title: String, text: String, action: String?, onAction: () -> Unit) {
    Column(Modifier.fillMaxWidth().padding(vertical = 32.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
        Text(text, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(top = 6.dp, bottom = 16.dp))
        if (action != null) Button(onClick = onAction) { Text(action) }
    }
}

@Composable
private fun AlertRow(a: AlertItem, onClick: () -> Unit) {
    val riskColor = when ((a.risk ?: "").uppercase()) {
        "EXTREME", "HIGH" -> Brand.Danger
        "MEDIUM" -> Brand.Warn
        "" -> Brand.Ember
        else -> Brand.Safe
    }
    Row(Modifier.fillMaxWidth().clickable(onClickLabel = "Show on map", onClick = onClick).padding(vertical = 10.dp), verticalAlignment = Alignment.Top) {
        Box(Modifier.size(40.dp).clip(CircleShape).background(riskColor.copy(alpha = 0.15f)), contentAlignment = Alignment.Center) {
            Icon(Icons.Filled.LocalFireDepartment, contentDescription = null, tint = riskColor)
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(a.fire, fontWeight = if (a.unread) FontWeight.Bold else FontWeight.SemiBold, modifier = Modifier.weight(1f))
                if (a.unread) Box(Modifier.size(9.dp).clip(CircleShape).background(Color.Red))
            }
            Text(alertLine(a), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(top = 4.dp)) {
                a.risk?.takeIf { it.isNotBlank() }?.let { Pill(it.uppercase(), riskColor); Spacer(Modifier.width(6.dp)) }
                Text(Dates.relative(a.at), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }
    }
}

/** A message sent by WildFireCheck (Admin → Overview → "Send a message to the app") */
@Composable
private fun MessageRow(a: AlertItem) {
    Row(Modifier.fillMaxWidth().padding(vertical = 10.dp), verticalAlignment = Alignment.Top) {
        Box(Modifier.size(40.dp).clip(CircleShape).background(Brand.Ember.copy(alpha = 0.15f)), contentAlignment = Alignment.Center) {
            Icon(Icons.Filled.Campaign, contentDescription = null, tint = Brand.Ember)
        }
        Spacer(Modifier.width(12.dp))
        Column(Modifier.weight(1f)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(a.fire, fontWeight = if (a.unread) FontWeight.Bold else FontWeight.SemiBold, modifier = Modifier.weight(1f))
                if (a.unread) Box(Modifier.size(9.dp).clip(CircleShape).background(Color.Red))
            }
            a.body?.let { Text(it, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            Text(Dates.relative(a.at), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(top = 4.dp))
        }
    }
}

private fun alertLine(a: AlertItem): String = listOfNotNull(
    a.distance?.let { miles(it) + (a.direction?.let { d -> " " + d.lowercase() } ?: "") + " of your home" },
    a.acres?.let { "${it.roundToInt()} acres" },
    a.contained?.let { (if (it.endsWith("%")) it else "$it%") + " contained" },
).joinToString(" · ")
