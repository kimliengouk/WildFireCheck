package com.wildfirecheck.app.ui

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.LocalFireDepartment
import androidx.compose.material.icons.filled.MyLocation
import androidx.compose.material.icons.filled.VerifiedUser
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.data.Api
import com.wildfirecheck.app.data.LatLon
import com.wildfirecheck.app.data.str
import kotlinx.coroutines.launch

/** Sign in (email code, same as the website chat), alert sign-up (ZIP code + radius, or current location), sign out. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AccountSheet(vm: AppViewModel, onAskNotifications: () -> Unit) {
    ModalBottomSheet(onDismissRequest = { vm.showAccount = false }, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(
            Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).navigationBarsPadding(),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            if (vm.isSignedIn) SignedIn(vm, onAskNotifications) else SignIn(vm)
            Spacer(Modifier.height(16.dp))
        }
    }
}

@Composable
private fun SignIn(vm: AppViewModel) {
    var step by remember { mutableIntStateOf(0) } // 0 email, 1 code, 2 display name
    var email by remember { mutableStateOf("") }
    var code by remember { mutableStateOf("") }
    var name by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var isError by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    Icon(Icons.Filled.LocalFireDepartment, contentDescription = null, tint = Brand.Ember, modifier = Modifier.size(40.dp))
    Text("Sign in to WildFireCheck", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
    Text("Get fire alerts for your home and chat with neighbors. No password: we email you a 6-digit code.",
        color = MaterialTheme.colorScheme.onSurfaceVariant)

    OutlinedTextField(
        value = email, onValueChange = { email = it.trim() }, label = { Text("Email address") }, singleLine = true, enabled = step == 0,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Email, capitalization = KeyboardCapitalization.None),
        modifier = Modifier.fillMaxWidth(),
    )
    if (step >= 1) {
        OutlinedTextField(
            value = code, onValueChange = { v -> code = v.filter { it.isDigit() }.take(6) }, label = { Text("6-digit code") }, singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.NumberPassword), modifier = Modifier.fillMaxWidth(),
        )
    }
    if (step == 2) {
        OutlinedTextField(value = name, onValueChange = { name = it.take(30) }, label = { Text("Display name (shown in chat)") }, singleLine = true,
            modifier = Modifier.fillMaxWidth())
    }
    message?.let { Text(it, color = if (isError) Brand.Danger else MaterialTheme.colorScheme.onSurfaceVariant) }

    val canContinue = when (step) {
        0 -> email.contains("@") && email.contains(".")
        1 -> code.length == 6
        else -> name.trim().length >= 2
    }
    Button(
        enabled = canContinue && !busy, modifier = Modifier.fillMaxWidth(),
        onClick = {
            scope.launch {
                busy = true
                try {
                    if (step == 0) {
                        message = Api.requestCode(email); isError = false; step = 1
                    } else {
                        val r = Api.verifyCode(email, code, if (step == 2) name else null)
                        val token = r.str("token")
                        when {
                            r.optBoolean("ok") && token != null -> { vm.signedIn(token); message = null }
                            r.optBoolean("needsName") -> { step = 2; isError = false; message = r.str("message") ?: "Choose a display name for the chat." }
                            else -> { isError = true; message = r.str("message") ?: "That code isn't right." }
                        }
                    }
                } catch (e: Exception) {
                    isError = true; message = e.message
                } finally {
                    busy = false
                }
            }
        },
    ) {
        if (busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp) else Text(if (step == 0) "Email me a code" else "Sign in")
    }
    if (step > 0) TextButton(onClick = { step = 0; code = ""; name = ""; message = null }) { Text("Use a different email") }
    Text("By signing in you agree to the community rules and privacy policy.", style = MaterialTheme.typography.bodySmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant)
    Links()
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun SignedIn(vm: AppViewModel, onAskNotifications: () -> Unit) {
    val sub = vm.subscription
    var editing by remember { mutableStateOf(false) }
    var zip by remember { mutableStateOf(sub?.zip.orEmpty()) }
    var radius by remember { mutableIntStateOf(sub?.radius ?: 5) }
    var gps by remember { mutableStateOf<LatLon?>(null) } // exact point from "Use my current location"
    var gpsZip by remember { mutableStateOf<String?>(null) }
    var emailToo by remember { mutableStateOf(sub?.emailAlerts ?: true) }
    var busy by remember { mutableStateOf(false) }
    var locating by remember { mutableStateOf(false) }
    var message by remember { mutableStateOf<String?>(null) }
    var isError by remember { mutableStateOf(false) }
    var confirmOff by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()

    fun run(block: suspend () -> String) = scope.launch {
        busy = true
        try {
            message = block()
            isError = false
            editing = false
            onAskNotifications()
        } catch (e: Exception) {
            isError = true; message = e.message
        } finally {
            busy = false
        }
    }

    Text("Account", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
    Text("${vm.user?.name ?: ""}  ·  ${vm.user?.email ?: ""}", color = MaterialTheme.colorScheme.onSurfaceVariant)
    HorizontalDivider()

    Text("Fire alerts", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
    if (sub != null && !editing) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Filled.VerifiedUser, contentDescription = null, tint = Brand.Safe)
            Text("  Alerts are on", color = Brand.Safe, fontWeight = FontWeight.Bold)
        }
        Text("Within ${sub.radius} miles of ${sub.placeText}")
        Text("We'll notify you when a new fire is detected in that area.", style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Also send alerts by email", modifier = Modifier.weight(1f))
            Switch(checked = sub.emailAlerts, enabled = !busy, onCheckedChange = { v -> run { vm.setEmailAlerts(v) } })
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = {
                zip = sub.zip.orEmpty(); radius = sub.radius; emailToo = sub.emailAlerts
                gps = null; gpsZip = null; message = null; editing = true
            }) { Text("Change") }
            TextButton(onClick = { confirmOff = true }) { Text("Turn off alerts", color = Brand.Danger) }
        }
    } else {
        OutlinedTextField(
            value = zip,
            onValueChange = { v ->
                zip = v.filter { it.isDigit() }.take(5)
                if (gpsZip != null && zip != gpsZip) { gps = null; gpsZip = null; message = null } // typed another ZIP: use its centre
            },
            label = { Text("ZIP code") }, singleLine = true, modifier = Modifier.fillMaxWidth(),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
        )
        TextButton(
            enabled = !locating,
            onClick = {
                scope.launch {
                    locating = true
                    val here = vm.currentPlaceForAlerts()
                    locating = false
                    when {
                        here == null -> { isError = true; message = "Couldn't get your location. Turn on Location for WildFireCheck, or type your ZIP code." }
                        here.second == null -> { isError = true; message = "We found your location but not its ZIP code. Please type your ZIP code." }
                        else -> {
                            gps = here.first; gpsZip = here.second; zip = here.second!!
                            isError = false; message = "Using your current location (ZIP ${here.second}). Alerts are measured from this spot."
                        }
                    }
                }
            },
        ) {
            Icon(Icons.Filled.MyLocation, contentDescription = null, modifier = Modifier.size(18.dp))
            Text(if (locating) "  Finding your location…" else "  Use my current location")
        }
        Text("Alert radius", style = MaterialTheme.typography.labelLarge)
        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            listOf(5, 10, 25, 50).forEach { r ->
                FilterChip(selected = radius == r, onClick = { radius = r }, label = { Text("$r mi") })
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("Also send alerts by email", modifier = Modifier.weight(1f))
            Switch(checked = emailToo, onCheckedChange = { emailToo = it })
        }
        Button(enabled = !busy && zip.length == 5, modifier = Modifier.fillMaxWidth(),
            onClick = { run { vm.saveAlerts(zip, radius, emailToo, gps) } }) {
            if (busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp)
            else Text(if (sub == null) "Turn on fire alerts" else "Save")
        }
        if (editing) TextButton(onClick = { editing = false; message = null }) { Text("Cancel") }
    }
    Text(message ?: "No street address needed. Your ZIP code or location is only used to measure the distance to fires, and it's never shown to anyone.",
        color = if (message != null && isError) Brand.Danger else MaterialTheme.colorScheme.onSurfaceVariant,
        style = MaterialTheme.typography.bodySmall)

    HorizontalDivider()
    Links()
    OutlinedButton(onClick = { vm.signOut() }, modifier = Modifier.fillMaxWidth()) { Text("Sign out", color = Brand.Danger) }

    if (confirmOff) {
        AlertDialog(
            onDismissRequest = { confirmOff = false },
            title = { Text("Turn off fire alerts?") },
            text = { Text("You'll stop getting notifications and emails about fires in your alert area.") },
            confirmButton = {
                TextButton(onClick = {
                    confirmOff = false
                    scope.launch {
                        try { message = Api.unsubscribe(); isError = false } catch (e: Exception) { message = e.message; isError = true }
                        vm.refreshMe()
                    }
                }) { Text("Turn off", color = Brand.Danger) }
            },
            dismissButton = { TextButton(onClick = { confirmOff = false }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun Links() {
    val context = LocalContext.current
    fun open(url: String) = context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
    Column {
        TextButton(onClick = { open("https://www.wildfirecheck.com") }) { Text("WildFireCheck website") }
        TextButton(onClick = { open("https://www.wildfirecheck.com/diy-wildfire-protection-system-complete-guide") }) { Text("DIY wildfire protection guide") }
        TextButton(onClick = { open("https://www.wildfirecheck.com/community-guidelines.html") }) { Text("Community rules") }
        TextButton(onClick = { open("https://www.wildfirecheck.com/privacy-policy.html") }) { Text("Privacy policy") }
    }
}
