package com.wildfirecheck.app.ui

import android.net.Uri
import android.widget.Toast
import android.widget.MediaController
import android.widget.VideoView
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material.icons.filled.AddPhotoAlternate
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.Pause
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Check
import androidx.compose.runtime.DisposableEffect
import com.wildfirecheck.app.data.VoiceRecorder
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.viewinterop.AndroidView
import com.wildfirecheck.app.data.MediaPrep
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.filled.NotificationsActive
import androidx.compose.material.icons.filled.NotificationsOff
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.MyLocation
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Slider
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import coil.compose.AsyncImage
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.data.Api
import com.wildfirecheck.app.data.ChatGroup
import com.wildfirecheck.app.data.ChatMessage
import com.wildfirecheck.app.data.Dates
import com.wildfirecheck.app.data.GroupInfo
import com.wildfirecheck.app.data.miles
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/**
 * Neighborhood chat groups (same groups as wildfirecheck.com/community).
 * Find groups by ZIP code or "Use my current location", open one to join, or start a new group for the area.
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ChatHomeScreen(vm: AppViewModel, onOpen: (ChatGroup) -> Unit) {
    var groups by remember { mutableStateOf<List<ChatGroup>>(emptyList()) }
    var loading by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var reload by remember { mutableStateOf(0) }
    var zip by remember { mutableStateOf("") }
    var locating by remember { mutableStateOf(false) }
    var creating by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val focus = LocalFocusManager.current

    LaunchedEffect(vm.chatPoint, reload, vm.isSignedIn) {
        val c = vm.chatPoint ?: return@LaunchedEffect
        loading = true
        try { groups = Api.groups(c.lat, c.lon); error = null } catch (e: Exception) { error = e.message } finally { loading = false }
    }

    fun findZip() {
        focus.clearFocus()
        scope.launch { error = vm.chatUseZip(zip) }
    }

    fun startGroup() {
        when {
            !vm.isSignedIn -> vm.showAccount = true // sign in first, then tap again
            vm.chatPoint == null -> error = "Enter your ZIP code or use your current location first."
            else -> creating = true
        }
    }

    PullToRefreshBox(isRefreshing = loading, onRefresh = { reload++ }, modifier = Modifier.fillMaxSize()) {
        LazyColumn(contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxSize()) {
            item {
                Column(Modifier.padding(4.dp)) {
                    Text("Neighborhood chat", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                    Text("Share fire updates, road closures and check on each other. Not for emergencies: call 911.",
                        style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            // Where to look: ZIP code or current location
            item {
                Surface(shape = RoundedCornerShape(16.dp), tonalElevation = 1.dp, modifier = Modifier.fillMaxWidth()) {
                    Column(Modifier.padding(12.dp)) {
                        Text("Groups near", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        Text(if (vm.chatPoint == null) "Choose your area" else vm.chatPlace,
                            fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Spacer(Modifier.height(8.dp))
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            OutlinedTextField(
                                value = zip,
                                onValueChange = { v -> zip = v.filter { it.isDigit() }.take(5) },
                                label = { Text("ZIP code") },
                                singleLine = true,
                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Search),
                                keyboardActions = KeyboardActions(onSearch = { if (zip.length == 5) findZip() }),
                                modifier = Modifier.weight(1f),
                            )
                            Spacer(Modifier.width(8.dp))
                            Button(onClick = { findZip() }, enabled = zip.length == 5) { Text("Find") }
                        }
                        TextButton(
                            enabled = !locating,
                            onClick = {
                                scope.launch {
                                    locating = true
                                    error = vm.chatUseMyLocation()
                                    if (error == null) zip = ""
                                    locating = false
                                }
                            },
                        ) {
                            if (locating) CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                            else Icon(Icons.Filled.MyLocation, contentDescription = null, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(if (locating) "Finding your location…" else "Use my current location")
                        }
                    }
                }
            }
            item {
                Button(onClick = { startGroup() }, modifier = Modifier.fillMaxWidth()) {
                    Icon(Icons.Filled.Add, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(if (vm.isSignedIn) "Start a group for this area" else "Sign in to start a group")
                }
            }
            error?.let { e -> item { Text(e, color = Brand.Danger) } }
            if (groups.isEmpty() && !loading) {
                item {
                    Surface(shape = RoundedCornerShape(16.dp), tonalElevation = 1.dp, modifier = Modifier.fillMaxWidth()) {
                        Text(
                            if (vm.chatPoint == null) "Enter your ZIP code or use your current location to find groups near you."
                            else "No neighborhood group near ${vm.chatPlace} yet. Start one and invite your neighbors.",
                            modifier = Modifier.padding(16.dp),
                        )
                    }
                }
            } else if (groups.isNotEmpty()) {
                item {
                    Text("Tap a group to read it and join.", style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(horizontal = 4.dp))
                }
            }
            items(groups, key = { it.slug }) { g -> GroupRow(g) { onOpen(g) } }
        }
    }

    if (creating) {
        val c = vm.chatPoint
        if (c != null) CreateGroupDialog(
            place = vm.chatPlace,
            onDismiss = { creating = false },
            onCreate = { name, desc, place, radius ->
                val slug = Api.createGroup(name, desc, place, c.lat, c.lon, radius)
                reload++
                onOpen(ChatGroup(slug = slug, name = name, description = desc.ifBlank { null }, place = place.ifBlank { null },
                    distance = 0.0, inside = true, members = 1, joined = true, lastMessageAt = null)) // open the new group
                creating = false
            },
        )
    }
}

/** Name, description, area label and size (0.5–10 miles around the chosen point) for a new group. */
@Composable
private fun CreateGroupDialog(place: String, onDismiss: () -> Unit, onCreate: suspend (String, String, String, Double) -> Unit) {
    var name by remember { mutableStateOf("") }
    var desc by remember { mutableStateOf("") }
    var area by remember { mutableStateOf(place.take(80)) }
    var radius by remember { mutableStateOf(2f) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    val scope = rememberCoroutineScope()

    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        title = { Text("Start a neighborhood group") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedTextField(value = name, onValueChange = { name = it.take(60) }, label = { Text("Group name") },
                    placeholder = { Text("e.g. Oak Street Neighbors") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(value = desc, onValueChange = { desc = it.take(300) }, label = { Text("Description (optional)") },
                    placeholder = { Text("Which streets or area it covers") }, maxLines = 3, modifier = Modifier.fillMaxWidth())
                OutlinedTextField(value = area, onValueChange = { area = it.take(80) }, label = { Text("Area name") },
                    singleLine = true, modifier = Modifier.fillMaxWidth())
                Text("Neighbors within ${formatMi(radius)} can join", style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.SemiBold)
                Slider(value = radius, onValueChange = { radius = (Math.round(it * 2) / 2f).coerceIn(0.5f, 10f) },
                    valueRange = 0.5f..10f, steps = 18)
                Text("Centered on the area you searched. Posts are visible to anyone viewing the group. Not for emergencies: call 911.",
                    style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                error?.let { Text(it, color = Brand.Danger, style = MaterialTheme.typography.bodySmall) }
            }
        },
        confirmButton = {
            Button(
                enabled = !busy && name.trim().length >= 3,
                onClick = {
                    scope.launch {
                        busy = true
                        try { onCreate(name.trim(), desc.trim(), area.trim(), radius.toDouble()) }
                        catch (e: Exception) { error = e.message ?: "Couldn't create the group." }
                        finally { busy = false }
                    }
                },
            ) {
                if (busy) CircularProgressIndicator(Modifier.size(18.dp), strokeWidth = 2.dp) else Text("Create group")
            }
        },
        dismissButton = { TextButton(enabled = !busy, onClick = onDismiss) { Text("Cancel") } },
    )
}

private fun formatMi(r: Float): String = if (r % 1f == 0f) "${r.toInt()} mi" else "$r mi"

@Composable
private fun GroupRow(g: ChatGroup, onClick: () -> Unit) {
    Surface(shape = RoundedCornerShape(16.dp), tonalElevation = 1.dp, modifier = Modifier.fillMaxWidth().clickable(onClick = onClick)) {
        Column(Modifier.padding(14.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(g.name, fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f), maxLines = 1)
                if (g.unread > 0) {
                    Pill(if (g.unread > 99) "99+ new" else "${g.unread} new", Brand.Danger)
                    Spacer(Modifier.width(6.dp))
                }
                when {
                    g.joined -> Pill("Joined", Brand.Ember)
                    g.inside -> Pill("Your area", Brand.Safe)
                    g.distance != null -> Pill(miles(g.distance) + " away", MaterialTheme.colorScheme.onSurfaceVariant)
                }
            }
            g.description?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2) }
            Text(
                listOfNotNull(g.place, "${g.members} member${if (g.members == 1) "" else "s"}", g.lastMessageAt?.let { "active " + Dates.relative(it) })
                    .joinToString(" · "),
                style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(top = 4.dp),
            )
        }
    }
}

/** One group: messages (checked every 4 seconds while open) and the message box. */
@Composable
fun ChatRoomScreen(vm: AppViewModel, slug: String, onAskNotifications: () -> Unit = {}) {
    var info by remember { mutableStateOf<GroupInfo?>(null) }
    val messages = remember { mutableStateListOf<ChatMessage>() }
    var lastId by remember { mutableStateOf(0L) }
    var draft by remember { mutableStateOf("") }
    var sending by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }
    var fullImage by remember { mutableStateOf<String?>(null) }
    var playVideo by remember { mutableStateOf<String?>(null) }
    var typing by remember { mutableStateOf<List<String>>(emptyList()) } // other people typing right now
    var lastTypingSent by remember { mutableStateOf(0L) }
    val listState = rememberLazyListState()
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    var attachment by remember { mutableStateOf<MediaPrep.Prepared?>(null) }
    var preparing by remember { mutableStateOf(false) }
    // Voice messages: tap the microphone, talk, tap the check mark (or the bin to throw it away)
    val recorder = remember { VoiceRecorder(context) }
    var recording by remember { mutableStateOf(false) }
    var recordMs by remember { mutableStateOf(0L) }
    fun startRecording() {
        try { recorder.start(); recording = true; error = null } catch (e: Exception) { error = e.message }
    }
    fun stopRecording(keep: Boolean) {
        if (!keep) { recorder.cancel(); recording = false; return }
        val v = recorder.stop()
        recording = false
        if (v == null) error = "That was too short. Hold on a moment longer before stopping." else attachment = v
    }
    val askMic = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) startRecording() else error = "Allow the microphone for WildFireCheck in Settings → Apps → WildFireCheck → Permissions to send voice messages."
    }
    LaunchedEffect(recording) {
        while (recording) {
            recordMs = recorder.elapsedMs
            if (recordMs >= VoiceRecorder.MAX_MS) stopRecording(true) // 3 minutes: stop and keep it
            delay(200)
        }
    }
    DisposableEffect(Unit) { onDispose { recorder.cancel() } }
    // Photo, GIF or video from the phone's gallery (no storage permission needed)
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) scope.launch {
            preparing = true
            try { attachment = MediaPrep.prepare(context, uri); error = null }
            catch (e: MediaPrep.PrepError) { error = e.message }
            catch (e: Exception) { error = "That file couldn't be opened." }
            finally { preparing = false }
        }
    }

    suspend fun loadInfo() {
        try {
            val g = Api.group(slug)
            info = g
            error = null
            vm.roomNotify = if (g.joined) g.notify else null // shows the bell switch in the top bar
        } catch (e: Exception) { error = e.message }
    }

    suspend fun poll() {
        try {
            val (new, removed, who) = Api.messages(slug, lastId)
            typing = who
            if (removed.isNotEmpty()) messages.removeAll { it.id in removed }
            val fresh = new.filter { m -> messages.none { it.id == m.id } }
            if (fresh.isNotEmpty()) {
                messages.addAll(fresh)
                lastId = maxOf(lastId, fresh.maxOf { it.id })
                listState.animateScrollToItem(maxOf(0, listState.layoutInfo.totalItemsCount - 1))
            }
        } catch (_: Exception) { }
    }

    LaunchedEffect(slug, vm.isSignedIn) { loadInfo() }
    // Check for new messages every 4 seconds, only while the app is on screen
    // (loading messages marks them read, so a phone in a pocket must not "read" them)
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(slug) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (isActive) {
                poll()
                delay(if (typing.isNotEmpty()) 2_000 else 4_000) // faster while someone is typing
            }
        }
    }

    Column(Modifier.fillMaxSize().imePadding()) {
        // Members: notifications for this group on/off (each person, each group)
        val notifyOn = vm.roomNotify
        if (info?.joined == true && notifyOn != null) {
            NotifySwitchRow(notifyOn) { on ->
                scope.launch {
                    if (on) onAskNotifications() // Android 13+: make sure the app may show notifications
                    val msg = vm.setRoomNotify(slug, on)
                    Toast.makeText(context, msg, Toast.LENGTH_SHORT).show()
                }
            }
            HorizontalDivider()
        }
        LazyColumn(
            state = listState,
            modifier = Modifier.weight(1f).fillMaxWidth().background(MaterialTheme.colorScheme.surfaceVariant.copy(alpha = 0.35f)),
            contentPadding = PaddingValues(12.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            info?.description?.let { d -> item { Text(d, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant) } }
            if (messages.isEmpty()) {
                item {
                    Text(if (info == null) "Loading…" else "No messages yet. Say hello to your neighbors 👋",
                        color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.fillMaxWidth().padding(top = 40.dp))
                }
            }
            items(messages, key = { it.id }) { m ->
                Bubble(
                    m, signedIn = vm.isSignedIn,
                    onImage = { fullImage = it },
                    onVideo = { playVideo = it },
                    onDelete = { scope.launch { try { Api.deleteMessage(m.id); messages.remove(m) } catch (e: Exception) { error = e.message } } },
                    onReport = { scope.launch { error = try { Api.report(m.id) } catch (e: Exception) { e.message } } },
                )
            }
        }
        if (typing.isNotEmpty()) TypingRow(typing)
        HorizontalDivider()
        Column(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp)) {
            error?.let { Text(it, color = Brand.Danger, style = MaterialTheme.typography.bodySmall) }
            val g = info
            when {
                !vm.isSignedIn -> Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Sign in to join the conversation.", modifier = Modifier.weight(1f))
                    Button(onClick = { vm.showAccount = true }) { Text("Sign in") }
                }
                g?.removed == true -> Text("The organizer removed you from this group.", color = MaterialTheme.colorScheme.onSurfaceVariant)
                g?.joined != true -> Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("Join to post updates. Groups are for neighbors in the area.", modifier = Modifier.weight(1f))
                    Button(onClick = {
                        scope.launch {
                            val c = vm.chatPoint ?: vm.subscription?.let { s -> if (s.lat != null && s.lon != null) com.wildfirecheck.app.data.LatLon(s.lat, s.lon) else null }
                            if (c == null) { error = "Enter your ZIP code or use your current location on the Chat tab first."; return@launch }
                            try { Api.join(slug, c.lat, c.lon); loadInfo(); onAskNotifications() } catch (e: Exception) { error = e.message }
                        }
                    }) { Text("Join") }
                }
                else -> Column {
                    if (preparing || attachment != null) AttachmentChip(attachment, preparing) { attachment = null }
                    if (recording) RecordingRow(recordMs, onCancel = { stopRecording(false) }, onDone = { stopRecording(true) })
                    else Row(verticalAlignment = Alignment.Bottom) {
                        IconButton(
                            enabled = !sending && !preparing,
                            onClick = { picker.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo)) },
                        ) { Icon(Icons.Filled.AddPhotoAlternate, contentDescription = "Add a photo, GIF or video", tint = Brand.EmberDark) }
                        OutlinedTextField(
                            value = draft, onValueChange = {
                                draft = it.take(1000)
                                // Let the others see "… is typing" (at most every 3 seconds)
                                val now = System.currentTimeMillis()
                                if (draft.isNotBlank() && now - lastTypingSent > 3_000) {
                                    lastTypingSent = now
                                    scope.launch { Api.typing(slug) }
                                }
                            },
                            placeholder = { Text(if (attachment != null) "Add a caption (optional)…" else "Write an update…") },
                            modifier = Modifier.weight(1f), maxLines = 5, shape = RoundedCornerShape(20.dp),
                        )
                        Spacer(Modifier.width(6.dp))
                        if (draft.isBlank() && attachment == null && !sending) {
                            // Nothing to send yet: the microphone records a voice message
                            IconButton(enabled = !preparing, onClick = {
                                val has = androidx.core.content.ContextCompat.checkSelfPermission(context, android.Manifest.permission.RECORD_AUDIO) ==
                                    android.content.pm.PackageManager.PERMISSION_GRANTED
                                if (has) startRecording() else askMic.launch(android.Manifest.permission.RECORD_AUDIO)
                            }) { Icon(Icons.Filled.Mic, contentDescription = "Record a voice message", tint = Brand.Ember) }
                        } else
                        IconButton(
                            enabled = !sending && !preparing && (draft.isNotBlank() || attachment != null),
                            onClick = {
                                scope.launch {
                                    sending = true
                                    try {
                                        val media = attachment
                                        if (media != null) Api.postMedia(slug, draft.trim(), media) else Api.postMessage(slug, draft.trim())
                                        draft = ""; attachment = null; lastTypingSent = 0L; error = null; poll()
                                    }
                                    catch (e: Exception) { error = e.message }
                                    finally { sending = false }
                                }
                            },
                        ) {
                            if (sending) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
                            else Icon(Icons.AutoMirrored.Filled.Send, contentDescription = "Send", tint = Brand.Ember)
                        }
                    }
                    if (sending && attachment != null && attachment?.kind == "video") {
                        Text("Uploading video… keep the app open.", style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
        }
    }

    playVideo?.let { url ->
        Dialog(onDismissRequest = { playVideo = null }, properties = DialogProperties(usePlatformDefaultWidth = false)) {
            Box(Modifier.fillMaxSize().background(androidx.compose.ui.graphics.Color.Black), contentAlignment = Alignment.Center) {
                AndroidView(
                    factory = { ctx ->
                        VideoView(ctx).apply {
                            val controls = MediaController(ctx)
                            controls.setAnchorView(this)
                            setMediaController(controls)
                            setVideoURI(Uri.parse(Api.absolute(url)))
                            setOnPreparedListener { start() }
                        }
                    },
                    onRelease = { it.stopPlayback() },
                    modifier = Modifier.fillMaxWidth(),
                )
                IconButton(onClick = { playVideo = null }, modifier = Modifier.align(Alignment.TopEnd).padding(12.dp)) {
                    Icon(Icons.Filled.Close, contentDescription = "Close", tint = androidx.compose.ui.graphics.Color.White)
                }
            }
        }
    }

    fullImage?.let { url ->
        Dialog(onDismissRequest = { fullImage = null }, properties = DialogProperties(usePlatformDefaultWidth = false)) {
            Box(Modifier.fillMaxSize().background(androidx.compose.ui.graphics.Color.Black).clickable { fullImage = null }, contentAlignment = Alignment.Center) {
                AsyncImage(model = Api.absolute(url), contentDescription = "Photo", contentScale = ContentScale.Fit, modifier = Modifier.fillMaxWidth())
            }
        }
    }
}

/** While recording: red dot, time, bin (throw away) and check mark (keep) */
@Composable
private fun RecordingRow(ms: Long, onCancel: () -> Unit, onDone: () -> Unit) {
    val pulse = rememberInfiniteTransition(label = "rec")
    val alpha by pulse.animateFloat(0.3f, 1f, infiniteRepeatable(tween(700), RepeatMode.Reverse), label = "dot")
    val s = ms / 1000
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.fillMaxWidth().clip(RoundedCornerShape(24.dp)).background(MaterialTheme.colorScheme.surfaceVariant).padding(start = 14.dp),
    ) {
        Box(Modifier.size(10.dp).clip(androidx.compose.foundation.shape.CircleShape).background(Brand.Danger.copy(alpha = alpha)))
        Spacer(Modifier.width(10.dp))
        Text("Recording ${s / 60}:${(s % 60).toString().padStart(2, '0')}", fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
        if (s >= 170) Text("${180 - s}s left  ", style = MaterialTheme.typography.labelSmall, color = Brand.Danger)
        IconButton(onClick = onCancel) { Icon(Icons.Filled.Delete, contentDescription = "Throw away the recording") }
        IconButton(onClick = onDone) { Icon(Icons.Filled.Check, contentDescription = "Done recording", tint = Brand.Ember) }
    }
}

/** Only one voice message plays at a time */
private object NowPlaying {
    var stop: (() -> Unit)? = null
}

/** A voice message: play / pause, progress and length */
@Composable
private fun VoiceBubble(id: Long, url: String, seconds: Int, mine: Boolean) {
    var player by remember(id) { mutableStateOf<android.media.MediaPlayer?>(null) }
    var playing by remember(id) { mutableStateOf(false) }
    var loading by remember(id) { mutableStateOf(false) }
    var posMs by remember(id) { mutableStateOf(0) }
    var durMs by remember(id) { mutableStateOf(seconds * 1000) }
    var failed by remember(id) { mutableStateOf(false) }

    fun pause() { try { player?.pause() } catch (_: Exception) { }; playing = false }
    DisposableEffect(id) { onDispose { try { player?.release() } catch (_: Exception) { }; player = null } }
    LaunchedEffect(playing) {
        while (playing) {
            try { player?.let { posMs = it.currentPosition } } catch (_: Exception) { }
            delay(200)
        }
    }

    fun toggle() {
        if (playing) { pause(); return }
        NowPlaying.stop?.invoke()
        NowPlaying.stop = { pause() }
        val p = player
        if (p != null) { p.start(); playing = true; return }
        loading = true; failed = false
        player = android.media.MediaPlayer().apply {
            setAudioAttributes(android.media.AudioAttributes.Builder().setContentType(android.media.AudioAttributes.CONTENT_TYPE_SPEECH)
                .setUsage(android.media.AudioAttributes.USAGE_MEDIA).build())
            setOnPreparedListener { mp -> loading = false; if (mp.duration > 0) durMs = mp.duration; mp.start(); playing = true }
            setOnCompletionListener { playing = false; posMs = 0 }
            setOnErrorListener { _, _, _ -> loading = false; playing = false; failed = true; true }
            try { setDataSource(url); prepareAsync() } catch (_: Exception) { loading = false; failed = true }
        }
    }

    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.padding(top = 3.dp).width(240.dp).clip(RoundedCornerShape(22.dp))
            .background(if (mine) Brand.EmberSoft else MaterialTheme.colorScheme.surface).padding(horizontal = 6.dp, vertical = 4.dp),
    ) {
        IconButton(onClick = { toggle() }) {
            if (loading) CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
            else Icon(if (playing) Icons.Filled.Pause else Icons.Filled.PlayArrow, contentDescription = if (playing) "Pause" else "Play voice message", tint = Brand.Ember)
        }
        Column(Modifier.weight(1f)) {
            androidx.compose.material3.LinearProgressIndicator(
                progress = { if (durMs > 0) (posMs.toFloat() / durMs).coerceIn(0f, 1f) else 0f },
                modifier = Modifier.fillMaxWidth(), color = Brand.Ember,
            )
            val shown = (if (playing || posMs > 0) posMs else durMs) / 1000
            Text(if (failed) "Couldn't play" else "🎤 ${shown / 60}:${(shown % 60).toString().padStart(2, '0')}",
                style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(top = 4.dp))
        }
        Spacer(Modifier.width(10.dp))
    }
}

/** The picked photo / GIF / video above the message box, with a remove button */
@Composable
private fun AttachmentChip(media: MediaPrep.Prepared?, preparing: Boolean, onRemove: () -> Unit) {
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.padding(bottom = 6.dp).clip(RoundedCornerShape(12.dp)).background(MaterialTheme.colorScheme.surfaceVariant).padding(6.dp),
    ) {
        if (preparing || media == null) {
            CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
            Spacer(Modifier.width(10.dp))
            Text("Preparing…", style = MaterialTheme.typography.bodySmall)
            return@Row
        }
        Box(Modifier.size(48.dp).clip(RoundedCornerShape(8.dp)).background(Brand.Night), contentAlignment = Alignment.Center) {
            media.preview?.let { androidx.compose.foundation.Image(it.asImageBitmap(), contentDescription = null, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize()) }
            if (media.kind == "video") Icon(Icons.Filled.PlayArrow, contentDescription = null, tint = androidx.compose.ui.graphics.Color.White)
            if (media.kind == "voice") Icon(Icons.Filled.Mic, contentDescription = null, tint = androidx.compose.ui.graphics.Color.White)
        }
        Spacer(Modifier.width(10.dp))
        Text(media.label + " · ready", style = MaterialTheme.typography.bodySmall)
        IconButton(onClick = onRemove) { Icon(Icons.Filled.Close, contentDescription = "Remove") }
    }
}

/** "Ann is typing…", "Ann and Lee are typing…", "Ann and 3 others are typing…" above the message box */
@Composable
private fun TypingRow(names: List<String>) {
    val text = when (names.size) {
        1 -> "${names[0]} is typing…"
        2 -> "${names[0]} and ${names[1]} are typing…"
        else -> "${names[0]} and ${names.size - 1} others are typing…"
    }
    val pulse = rememberInfiniteTransition(label = "typing")
    val alpha by pulse.animateFloat(
        initialValue = 0.35f, targetValue = 1f, label = "dots",
        animationSpec = infiniteRepeatable(
            tween(600), RepeatMode.Reverse,
        ),
    )
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp),
    ) {
        Text("•••", color = Brand.Ember.copy(alpha = alpha), style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.Bold)
        Spacer(Modifier.width(6.dp))
        Text(text, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
    }
}

/** "Notify me about new messages" with a switch, under the group's title */
@Composable
private fun NotifySwitchRow(on: Boolean, onChange: (Boolean) -> Unit) {
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.fillMaxWidth().clickable { onChange(!on) }.padding(start = 16.dp, end = 12.dp, top = 4.dp, bottom = 4.dp),
    ) {
        Icon(
            if (on) Icons.Filled.NotificationsActive else Icons.Filled.NotificationsOff, contentDescription = null,
            tint = if (on) Brand.Ember else MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(20.dp),
        )
        Spacer(Modifier.width(10.dp))
        Column(Modifier.weight(1f)) {
            Text("Notifications", style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.SemiBold)
            Text(if (on) "On: we'll notify you about new messages" else "Off: no notifications from this group",
                style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Switch(checked = on, onCheckedChange = onChange)
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Bubble(m: ChatMessage, signedIn: Boolean, onImage: (String) -> Unit, onVideo: (String) -> Unit, onDelete: () -> Unit, onReport: () -> Unit) {
    var menu by remember { mutableStateOf(false) }
    val clipboard = LocalClipboardManager.current
    val emojiOnly = remember(m.body) { isEmojiOnly(m.body) }

    Column(Modifier.fillMaxWidth(), horizontalAlignment = if (m.mine) Alignment.End else Alignment.Start) {
        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(horizontal = 4.dp)) {
            Text(if (m.mine) "You" else m.name, style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.SemiBold)
            Text("  " + Dates.relative(m.at), style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Box {
            Column(
                horizontalAlignment = if (m.mine) Alignment.End else Alignment.Start,
                modifier = Modifier.widthIn(max = 300.dp).combinedClickable(onClick = {}, onLongClick = { menu = true }),
            ) {
                if (m.kind == "voice" && m.full != null) {
                    VoiceBubble(m.id, Api.absolute(m.full), m.seconds, m.mine)
                } else if (m.thumb != null) {
                    val h = if (m.imageW > 0 && m.imageH > 0) (220f * m.imageH / m.imageW).coerceIn(120f, 300f) else 165f
                    val isVideo = m.kind == "video"
                    val label = when (m.kind) { "video" -> "Video"; "gif" -> "GIF"; else -> "Photo" }
                    Box(
                        Modifier.padding(top = 3.dp).width(220.dp).height(h.dp).clip(RoundedCornerShape(14.dp))
                            .clickable { if (isVideo && m.full != null) onVideo(m.full) else onImage(m.full ?: m.thumb) },
                        contentAlignment = Alignment.Center,
                    ) {
                        AsyncImage(
                            // GIFs play right in the chat; videos show their preview picture
                            model = Api.absolute(if (m.kind == "gif" && m.full != null) m.full else m.thumb),
                            contentDescription = "$label from ${m.name}", contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize(),
                        )
                        if (isVideo) {
                            Box(Modifier.size(52.dp).clip(androidx.compose.foundation.shape.CircleShape).background(Brand.Ember.copy(alpha = 0.92f)), contentAlignment = Alignment.Center) {
                                Icon(Icons.Filled.PlayArrow, contentDescription = "Play video", tint = androidx.compose.ui.graphics.Color.White, modifier = Modifier.size(32.dp))
                            }
                        }
                        if (m.kind == "gif") {
                            Text("GIF", color = androidx.compose.ui.graphics.Color.White, style = MaterialTheme.typography.labelSmall, fontWeight = FontWeight.Bold,
                                modifier = Modifier.align(Alignment.BottomStart).padding(8.dp).clip(RoundedCornerShape(6.dp))
                                    .background(androidx.compose.ui.graphics.Color.Black.copy(alpha = 0.55f)).padding(horizontal = 6.dp, vertical = 2.dp))
                        }
                    }
                }
                if (m.body.isNotEmpty()) {
                    if (emojiOnly) Text(m.body, fontSize = 40.sp)
                    else Text(
                        m.body,
                        modifier = Modifier.padding(top = 3.dp).clip(RoundedCornerShape(16.dp))
                            .background(if (m.mine) Brand.EmberSoft else MaterialTheme.colorScheme.surface)
                            .padding(horizontal = 12.dp, vertical = 8.dp),
                        color = if (m.mine) Brand.Night else MaterialTheme.colorScheme.onSurface,
                    )
                }
            }
            DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                DropdownMenuItem(text = { Text("Copy") }, onClick = { clipboard.setText(AnnotatedString(m.body)); menu = false })
                if (m.canDelete) DropdownMenuItem(text = { Text("Delete") }, onClick = { menu = false; onDelete() })
                if (!m.mine && signedIn) DropdownMenuItem(text = { Text("Report") }, onClick = { menu = false; onReport() })
            }
        }
    }
}

/** 1–3 emoji and nothing else → shown large */
private fun isEmojiOnly(s: String): Boolean {
    val t = s.trim()
    if (t.isEmpty() || t.length > 16) return false
    var count = 0
    var i = 0
    while (i < t.length) {
        val cp = t.codePointAt(i)
        val type = Character.getType(cp)
        val isEmoji = type == Character.OTHER_SYMBOL.toInt() || cp == 0x200D || cp == 0xFE0F || cp in 0x1F3FB..0x1F3FF
        if (!isEmoji && !Character.isWhitespace(cp)) return false
        if (type == Character.OTHER_SYMBOL.toInt()) count++
        i += Character.charCount(cp)
    }
    return count in 1..3
}
