package com.wildfirecheck.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Power
import androidx.compose.material.icons.filled.Remove
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Timer
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.wildfirecheck.app.data.PlugConnection
import com.wildfirecheck.app.data.PlugController
import com.wildfirecheck.app.data.PlugKind
import com.wildfirecheck.app.data.PlugMode
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Date

/** Plug tab: switch a smart plug on for a number of minutes (default 15), or until you turn it off (2-hour safety check). */
@Composable
fun PlugScreen(onAskNotifications: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val plug = PlugController
    var showSetup by rememberSaveable { mutableStateOf(false) }

    LaunchedEffect(plug.config) { plug.refresh() }
    // Refresh now and then while the tab is open (the plug may have been switched elsewhere or the timer ran out)
    LaunchedEffect(Unit) { while (true) { delay(30_000); plug.refresh() } }

    Column(
        Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(plug.config.name.ifBlank { "Smart plug" }, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
            IconButton(onClick = { scope.launch { plug.refresh() } }) { Icon(Icons.Filled.Refresh, contentDescription = "Refresh") }
            IconButton(onClick = { showSetup = true }) { Icon(Icons.Filled.Settings, contentDescription = "Plug setup") }
        }

        if (!plug.config.isConfigured) {
            SetupPrompt { showSetup = true }
        } else {
            StatusCard()
            TimerCard { minutes -> scope.launch { plug.turnOn(context, minutes) } }
            PlugButton("On till I turn off", Icons.Filled.Power, Brand.EmberDark, Modifier.fillMaxWidth(),
                note = "After 2 hours you'll be asked to keep it on; no answer turns it off.") {
                onAskNotifications() // the 2-hour question is a notification (Android 13+ asks once)
                scope.launch { plug.turnOnHold(context) }
            }
            PlugButton("Turn off", Icons.Filled.PowerSettingsNew, Color(0xFF16181B), Modifier.fillMaxWidth()) { scope.launch { plug.turnOff(context) } }

            plug.message?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            plug.error?.let {
                Row(verticalAlignment = Alignment.Top) {
                    Icon(Icons.Filled.Warning, contentDescription = null, tint = Color(0xFFB45F06), modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(it, style = MaterialTheme.typography.bodySmall, color = Color(0xFFB45F06))
                }
            }
            if (plug.config.kind == PlugKind.ALEXA) {
                Text("Alexa doesn't tell other apps whether the plug is on, so this shows the last button you pressed.",
                    style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
        }

        val uri = LocalUriHandler.current
        TextButton(onClick = { uri.openUri("https://www.wildfirecheck.com/smart-plug-guide.html") }) {
            Text("How to use the Plug tab", color = Brand.Ember, fontWeight = FontWeight.SemiBold)
        }
    }

    if (showSetup) PlugSetupSheet(onDismiss = { showSetup = false })
}


/** "Turn on for [15] minutes" with − / + and the Turn on button. Alexa: pick one of the routines set up. */
@Composable
private fun TimerCard(onTurnOn: (Int) -> Unit) {
    val plug = PlugController
    val focus = LocalFocusManager.current
    var text by rememberSaveable { mutableStateOf(plug.lastMinutes.toString()) }
    val minutes = text.toIntOrNull()
    val valid = minutes != null && minutes in PlugController.MIN_MINUTES..PlugController.MAX_MINUTES
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("Turn on for", style = MaterialTheme.typography.labelLarge, color = MaterialTheme.colorScheme.onSurfaceVariant)
            if (plug.config.kind == PlugKind.SHELLY) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    FilledTonalIconButton(onClick = {
                        val m = minutes ?: 15
                        text = (if (m % 5 == 0) m - 5 else m - m % 5).coerceAtLeast(PlugController.MIN_MINUTES).toString()
                    }, modifier = Modifier.size(48.dp)) { Icon(Icons.Filled.Remove, contentDescription = "5 minutes less") }
                    OutlinedTextField(
                        value = text,
                        onValueChange = { v -> text = v.filter { it.isDigit() }.take(3) },
                        singleLine = true,
                        isError = !valid,
                        textStyle = MaterialTheme.typography.headlineSmall.copy(fontWeight = FontWeight.Bold, textAlign = TextAlign.Center),
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Done),
                        keyboardActions = KeyboardActions(onDone = { focus.clearFocus() }),
                        modifier = Modifier.width(96.dp),
                    )
                    FilledTonalIconButton(onClick = {
                        val m = minutes ?: 15
                        text = (m - m % 5 + 5).coerceAtMost(PlugController.MAX_MINUTES).toString()
                    }, modifier = Modifier.size(48.dp)) { Icon(Icons.Filled.Add, contentDescription = "5 minutes more") }
                    Text("minutes", style = MaterialTheme.typography.titleMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                Text(
                    if (valid) "1 to 120 minutes. The plug turns itself off when the time is up."
                    else "Enter between 1 and 120 minutes. For longer, use On till I turn off.",
                    style = MaterialTheme.typography.bodySmall,
                    color = if (valid) MaterialTheme.colorScheme.onSurfaceVariant else MaterialTheme.colorScheme.error,
                )
            } else {
                val choices = plug.config.alexaDurations
                if (choices.isEmpty()) {
                    Text("Add a timed Alexa routine in the plug setup.", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                } else {
                    LaunchedEffect(choices) { if ((minutes ?: -1) !in choices) text = choices.first().toString() }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        choices.forEach { m -> FilterChip(selected = minutes == m, onClick = { text = m.toString() }, label = { Text("$m min") }) }
                    }
                }
            }
            PlugButton(
                if (valid) "Turn on for $minutes min" else "Turn on", Icons.Filled.Timer, Brand.Ember, Modifier.fillMaxWidth(),
            ) {
                focus.clearFocus()
                if (valid) onTurnOn(minutes!!)
            }
        }
    }
}

@Composable
private fun StatusCard() {
    val plug = PlugController
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(Unit) { while (true) { delay(1000); now = System.currentTimeMillis() } }
    val on = plug.isOn == true
    Card(Modifier.fillMaxWidth()) {
        Row(Modifier.padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
            Box(
                Modifier.size(60.dp).background(if (on) Brand.Safe else MaterialTheme.colorScheme.surfaceVariant, CircleShape),
                contentAlignment = Alignment.Center,
            ) {
                Icon(Icons.Filled.Power, contentDescription = null, tint = if (on) Color.White else MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(30.dp))
            }
            Spacer(Modifier.width(14.dp))
            Column(Modifier.weight(1f)) {
                Text(when (plug.isOn) { null -> "Checking…"; true -> "On"; false -> "Off" }, style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)
                Text(detail(now), style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                plug.via?.let { Text("Connected via $it", style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            }
            if (plug.busy) CircularProgressIndicator(Modifier.size(24.dp), strokeWidth = 2.dp)
        }
    }
}

private fun detail(now: Long): String {
    val plug = PlugController
    if (plug.isOn != true) return if (plug.isOn == null) "Tap refresh to check" else "Choose how long to turn it on."
    val end = plug.endsAt ?: return "On until you turn it off."
    val at = DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(end))
    if (plug.mode == PlugMode.HOLD) {
        return if (plug.config.kind == PlugKind.SHELLY) "On until you turn it off · safety check by $at"
               else "On until you turn it off · Alexa turns it off at $at"
    }
    val left = ((end - now).coerceAtLeast(0) / 1000).toInt()
    val leftText = if (left >= 3600) "${left / 3600} h ${(left % 3600) / 60} min" else "%d:%02d".format(left / 60, left % 60)
    return "Turns off at $at · $leftText left"
}

@Composable
private fun PlugButton(title: String, icon: androidx.compose.ui.graphics.vector.ImageVector, color: Color, modifier: Modifier, note: String? = null, onClick: () -> Unit) {
    Button(
        onClick = onClick,
        enabled = !PlugController.busy,
        modifier = modifier.heightIn(min = if (note == null) 56.dp else 72.dp),
        shape = RoundedCornerShape(14.dp),
        colors = ButtonDefaults.buttonColors(containerColor = color, contentColor = Color.White),
    ) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Icon(icon, contentDescription = null, modifier = Modifier.size(20.dp))
                Spacer(Modifier.width(6.dp))
                Text(title, fontWeight = FontWeight.SemiBold)
            }
            note?.let { Text(it, style = MaterialTheme.typography.labelSmall, textAlign = TextAlign.Center) }
        }
    }
}

@Composable
private fun SetupPrompt(onSetup: () -> Unit) {
    Column(Modifier.fillMaxWidth().padding(top = 32.dp), horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Icon(Icons.Filled.Power, contentDescription = null, tint = Brand.Ember, modifier = Modifier.size(44.dp))
        Text("Control a smart plug", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
        Text("Turn on whatever is plugged in (for example your sprinkler pump) for as many minutes as you choose, or until you turn it off, from anywhere.",
            textAlign = TextAlign.Center, color = MaterialTheme.colorScheme.onSurfaceVariant)
        Button(onClick = onSetup) { Text("Set up your plug") }
    }
}

/** Setup: choose Shelly or Amazon (Alexa) and enter the details. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PlugSetupSheet(onDismiss: () -> Unit) {
    val scope = rememberCoroutineScope()
    var c by remember { mutableStateOf(PlugController.config) }
    var testResult by remember { mutableStateOf<String?>(null) }
    var testing by remember { mutableStateOf(false) }
    val sheet = rememberModalBottomSheetState(skipPartiallyExpanded = true)

    ModalBottomSheet(onDismissRequest = onDismiss, sheetState = sheet) {
        Column(
            Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp).imePadding(),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Text("Plug setup", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                PlugKind.entries.forEach { k ->
                    FilterChip(selected = c.kind == k, onClick = { c = c.copy(kind = k) }, label = { Text(if (k == PlugKind.SHELLY) "Shelly" else "Amazon (Alexa)") })
                }
            }
            Field("Name (e.g. Sprinkler pump)", c.name) { c = c.copy(name = it) }

            if (c.kind == PlugKind.SHELLY) {
                Hint("Shelly is recommended: the app switches it directly and the plug runs the timer itself, so it turns off on time even without internet.")
                Section("At home (Wi-Fi)")
                Field("IP address, e.g. 192.168.1.50", c.shellyIp, KeyboardType.Uri) { c = c.copy(shellyIp = it) }
                Hint("Shelly app → your plug → Settings → Device information → IP address. Tip: reserve this address for the plug in your router.")
                Section("Away from home (Shelly Cloud)")
                Field("Device ID", c.shellyDeviceId) { c = c.copy(shellyDeviceId = it) }
                Field("Server, e.g. shelly-123-us.shelly.cloud", c.shellyServer, KeyboardType.Uri) { c = c.copy(shellyServer = it) }
                Field("Authorization cloud key", c.authKey, secret = true) { c = c.copy(authKey = it) }
                Hint("Shelly app → User settings → Authorization cloud key: copy the key and the server. Device ID: your plug → Settings → Device information. The key stays on this phone. Anyone with it can switch your Shelly devices, so don't share it.")
                Text("Connect", style = MaterialTheme.typography.labelLarge)
                Column {
                    PlugConnection.entries.forEach { m ->
                        FilterChip(selected = c.connection == m, onClick = { c = c.copy(connection = m) }, label = { Text(m.title) })
                    }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TextButton(enabled = !testing, onClick = {
                        testing = true; testResult = null
                        PlugController.save(c)
                        scope.launch {
                            PlugController.refresh()
                            testResult = PlugController.error?.let { "⚠️ $it" }
                                ?: PlugController.isOn?.let { "✅ Connected via ${PlugController.via}. The plug is ${if (it) "on" else "off"}." }
                            testing = false
                        }
                    }) { Text("Test connection") }
                    if (testing) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
                }
                testResult?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
            } else {
                Section("How it works")
                Hint("Amazon doesn't let other apps switch its plug directly, so the buttons start Alexa routines through the free URL Routine Trigger skill.\n\n" +
                    "1. Go to virtualsmarthome.xyz/url_routine_trigger, sign in with your Amazon account and create 4 triggers: Plug 15 min, Plug 30 min, Plug on, Plug off.\n" +
                    "2. In the Alexa app, enable the URL Routine Trigger skill. The triggers appear as doorbells.\n" +
                    "3. Make 4 routines, each started by one of those doorbells:\n" +
                    "   • Plug 15 min → plug On → Wait 15 minutes → plug Off\n" +
                    "   • Plug 30 min → plug On → Wait 30 minutes → plug Off\n" +
                    "   • Plug on → plug On → Wait 2 hours → plug Off (safety limit)\n" +
                    "   • Plug off → plug Off\n" +
                    "   You can pick other times for the two timed routines; enter the same minutes below.\n" +
                    "4. Copy each trigger's link from the website into the fields below.")
                Section("Routine links")
                RoutineRow("Timed routine 1", c.alexaMin1, c.alexa15, { c = c.copy(alexaMin1 = it) }, { c = c.copy(alexa15 = it) })
                RoutineRow("Timed routine 2", c.alexaMin2, c.alexa30, { c = c.copy(alexaMin2 = it) }, { c = c.copy(alexa30 = it) })
                Field("On till I turn off link", c.alexaOn, KeyboardType.Uri) { c = c.copy(alexaOn = it) }
                Field("Turn off link", c.alexaOff, KeyboardType.Uri) { c = c.copy(alexaOff = it) }
                Hint("Anyone with these links can start the routines, so keep them private. With Alexa the app can't see whether the plug is on. For that, and for the 'Keep on' button after 2 hours, use a Shelly plug.")
            }

            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
                TextButton(onClick = onDismiss) { Text("Cancel") }
                Button(onClick = {
                    PlugController.save(c)
                    scope.launch { sheet.hide(); onDismiss(); PlugController.refresh() }
                }) { Text("Save") }
            }
        }
    }
}

@Composable
private fun Field(label: String, value: String, type: KeyboardType = KeyboardType.Text, secret: Boolean = false, onChange: (String) -> Unit) {
    OutlinedTextField(
        value = value, onValueChange = onChange, label = { Text(label) }, singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = if (secret) KeyboardType.Password else type, autoCorrectEnabled = false),
        visualTransformation = if (secret) PasswordVisualTransformation() else androidx.compose.ui.text.input.VisualTransformation.None,
        modifier = Modifier.fillMaxWidth(),
    )
}

@Composable
private fun RoutineRow(title: String, minutes: Int, link: String, onMinutes: (Int) -> Unit, onLink: (String) -> Unit) {
    var m by remember { mutableStateOf(minutes.toString()) }
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        Text(title, style = MaterialTheme.typography.labelLarge, modifier = Modifier.weight(1f))
        OutlinedTextField(
            value = m,
            onValueChange = { v -> m = v.filter { it.isDigit() }.take(3); m.toIntOrNull()?.let(onMinutes) },
            singleLine = true, modifier = Modifier.width(80.dp),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
            suffix = { Text("min") },
        )
    }
    Field("Link", link, KeyboardType.Uri, onChange = onLink)
}

@Composable
private fun Section(title: String) {
    Text(title, style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold, modifier = Modifier.padding(top = 8.dp))
}

@Composable
private fun Hint(text: String) {
    Text(text, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
}
