package com.wildfirecheck.app.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.LocalFireDepartment
import androidx.compose.material.icons.filled.MyLocation
import androidx.compose.material.icons.filled.Search
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.Tab
import com.wildfirecheck.app.data.Dates
import com.wildfirecheck.app.data.Fire
import com.wildfirecheck.app.data.miles
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Date

/** Where we're looking + radius + ZIP search (above the map and the list). */
@Composable
fun LocationBar(vm: AppViewModel, modifier: Modifier = Modifier) {
    var searching by remember { mutableStateOf(false) }
    var zip by remember { mutableStateOf("") }
    var radiusMenu by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    Surface(modifier = modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp), tonalElevation = 2.dp, shadowElevation = 4.dp) {
        Column(Modifier.padding(horizontal = 8.dp, vertical = 6.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = { vm.useMyLocation() }) {
                    Icon(Icons.Filled.MyLocation, contentDescription = "Use my location", tint = Brand.Ember)
                }
                Column(Modifier.weight(1f)) {
                    Text(vm.centerLabel, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    vm.lastUpdated?.let {
                        Text("Updated " + DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(it)),
                            style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
                Box {
                    TextButton(onClick = { radiusMenu = true }) {
                        Text("${vm.radius.toInt()} mi", fontWeight = FontWeight.SemiBold, color = Brand.EmberDark)
                    }
                    DropdownMenu(expanded = radiusMenu, onDismissRequest = { radiusMenu = false }) {
                        listOf(5.0, 10.0, 25.0, 50.0, 100.0).forEach { r ->
                            DropdownMenuItem(
                                text = { Text("${r.toInt()} miles", fontWeight = if (r == vm.radius) FontWeight.Bold else FontWeight.Normal) },
                                onClick = { radiusMenu = false; vm.changeRadius(r) },
                            )
                        }
                    }
                }
                IconButton(onClick = { searching = !searching }) {
                    Icon(if (searching) Icons.Filled.Close else Icons.Filled.Search,
                        contentDescription = if (searching) "Close search" else "Search by ZIP code")
                }
            }
            AnimatedVisibility(searching) {
                Row(Modifier.padding(start = 8.dp, end = 4.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = zip,
                        onValueChange = { v -> zip = v.filter { it.isDigit() }.take(5) },
                        label = { Text("ZIP code") },
                        singleLine = true,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Search),
                        keyboardActions = KeyboardActions(onSearch = { scope.launch { if (vm.useZip(zip)) searching = false } }),
                        modifier = Modifier.weight(1f),
                    )
                    Spacer(Modifier.width(8.dp))
                    Button(onClick = { scope.launch { if (vm.useZip(zip)) searching = false } }, enabled = zip.length == 5) {
                        Text("Check")
                    }
                }
            }
        }
    }
}

/** "3 fires within 25 mi" / "No fires within 25 mi" */
@Composable
fun SummaryCard(vm: AppViewModel, modifier: Modifier = Modifier) {
    val newCount = vm.fires.count { it.isNew }
    val color = when {
        vm.firesError != null && vm.fires.isEmpty() -> Brand.Warn
        newCount > 0 -> Brand.Danger
        vm.fires.isEmpty() -> Brand.Safe
        else -> Brand.Warn
    }
    val r = vm.radius.toInt()
    val title = when {
        vm.center == null -> "Where are you?"
        newCount > 0 -> "$newCount new fire${if (newCount == 1) "" else "s"} within $r mi"
        vm.fires.isEmpty() -> if (vm.firesError == null) "No fires within $r mi" else "Couldn't check fires"
        else -> "${vm.fires.size} fire${if (vm.fires.size == 1) "" else "s"} within $r mi"
    }
    val subtitle = vm.firesError ?: when {
        vm.center == null -> "Allow location or search a ZIP code."
        newCount > 0 -> "Reported in the last 24 hours. Check local emergency alerts."
        vm.fires.isEmpty() -> "Nothing reported near ${vm.centerLabel}."
        else -> "Tap a marker on the map for details."
    }

    Surface(modifier = modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp), tonalElevation = 2.dp, shadowElevation = 4.dp) {
        Row(Modifier.padding(12.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(Modifier.size(40.dp).clip(CircleShape).background(color.copy(alpha = 0.15f)), contentAlignment = Alignment.Center) {
                if (vm.firesLoading) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                else Icon(
                    when {
                        newCount > 0 -> Icons.Filled.LocalFireDepartment
                        vm.fires.isEmpty() -> Icons.Filled.CheckCircle
                        else -> Icons.Filled.Warning
                    }, contentDescription = null, tint = color,
                )
            }
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(title, color = color, fontWeight = FontWeight.Bold)
                Text(subtitle, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2)
            }
            if (vm.fires.isNotEmpty() && vm.tab == Tab.MAP) {
                TextButton(onClick = { vm.tab = Tab.LIST }) { Text("List") }
            }
        }
    }
}

/** Details of one fire (map card) */
@Composable
fun FireCard(fire: Fire, onClose: () -> Unit, modifier: Modifier = Modifier) {
    Surface(modifier = modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp), tonalElevation = 2.dp, shadowElevation = 6.dp) {
        Column(Modifier.padding(14.dp)) {
            Row(verticalAlignment = Alignment.Top) {
                Box(Modifier.padding(top = 6.dp).size(10.dp).clip(CircleShape).background(if (fire.isNew) Brand.Danger else Brand.Ember))
                Spacer(Modifier.width(8.dp))
                Column(Modifier.weight(1f)) {
                    Text(fire.name, fontWeight = FontWeight.Bold, style = MaterialTheme.typography.titleMedium)
                    Text(fireMeta(fire), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                DistancePill(fire.distance)
                IconButton(onClick = onClose) { Icon(Icons.Filled.Close, contentDescription = "Close") }
            }
            Spacer(Modifier.padding(top = 8.dp))
            StatsRow(fire)
            if (fire.isNew) {
                Text("New in the last 24 hours", color = Brand.Danger, fontWeight = FontWeight.SemiBold,
                    style = MaterialTheme.typography.labelMedium, modifier = Modifier.padding(top = 8.dp))
            }
        }
    }
}

@Composable
fun StatsRow(fire: Fire) {
    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        StatBox("Acres", fire.acresText, Modifier.weight(1f))
        StatBox("Contained", fire.containedText, Modifier.weight(1f))
        StatBox("Wind", fire.windText, Modifier.weight(1f))
    }
}

@Composable
fun StatBox(label: String, value: String, modifier: Modifier = Modifier) {
    Column(modifier.clip(RoundedCornerShape(10.dp)).background(MaterialTheme.colorScheme.surfaceVariant).padding(horizontal = 10.dp, vertical = 7.dp)) {
        Text(label.uppercase(), fontSize = 10.sp, fontWeight = FontWeight.SemiBold, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Text(value, fontSize = 14.sp, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

@Composable
fun DistancePill(distance: Double) {
    Text(
        miles(distance),
        fontSize = 12.sp, fontWeight = FontWeight.Bold,
        modifier = Modifier.clip(CircleShape).background(MaterialTheme.colorScheme.surfaceVariant).padding(horizontal = 8.dp, vertical = 4.dp),
    )
}

@Composable
fun Pill(text: String, color: Color) {
    Text(
        text, fontSize = 11.sp, fontWeight = FontWeight.Bold, color = color,
        modifier = Modifier.clip(CircleShape).background(color.copy(alpha = 0.14f)).padding(horizontal = 8.dp, vertical = 3.dp),
    )
}

fun fireMeta(fire: Fire): String = listOfNotNull(
    fire.discovered?.let { "Discovered " + Dates.short(it) },
    fire.zip?.let { "ZIP $it" },
    fire.status,
).joinToString(" · ")
