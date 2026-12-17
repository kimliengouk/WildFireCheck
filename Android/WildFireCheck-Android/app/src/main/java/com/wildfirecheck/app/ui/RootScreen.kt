package com.wildfirecheck.app.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.automirrored.filled.Chat
import androidx.compose.material.icons.filled.AccountCircle
import androidx.compose.material.icons.filled.LocalFireDepartment
import androidx.compose.material.icons.filled.Map
import androidx.compose.material.icons.filled.NotificationsActive
import androidx.compose.material.icons.filled.Power
import androidx.compose.material.icons.outlined.AccountCircle
import androidx.compose.material.icons.outlined.Notifications
import androidx.compose.material3.Badge
import androidx.compose.material3.BadgedBox
import androidx.compose.material3.CenterAlignedTopAppBar
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextOverflow
import com.wildfirecheck.app.push.PushEvents
import com.wildfirecheck.app.AppViewModel
import com.wildfirecheck.app.Tab

/** Four tabs (Map, Wildfires, Chat, Plug) with the account button and the alert bell on top. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RootScreen(vm: AppViewModel, onAskNotifications: () -> Unit) {
    // Chat: which group is open (null = list of groups)
    var openSlug by rememberSaveable { mutableStateOf<String?>(null) }
    var openName by rememberSaveable { mutableStateOf("") }
    val inRoom = vm.tab == Tab.CHAT && openSlug != null

    BackHandler(enabled = inRoom) { openSlug = null }

    // Tapped a chat notification → open that group
    LaunchedEffect(vm.pendingChat) {
        val p = vm.pendingChat ?: return@LaunchedEffect
        openSlug = p.first
        openName = p.second ?: "Chat"
        vm.pendingChat = null
    }
    // Which group is on screen (no notification for it) + refresh the Chat badge after reading
    LaunchedEffect(inRoom, openSlug) {
        PushEvents.openChat = if (inRoom) openSlug else null
        if (!inRoom) { vm.roomNotify = null; vm.refreshBadge() }
    }

    Scaffold(
        topBar = {
            CenterAlignedTopAppBar(
                title = {
                    Text(
                        when {
                            inRoom -> openName
                            vm.tab == Tab.MAP -> "Live map"
                            vm.tab == Tab.LIST -> "Wildfires"
                            vm.tab == Tab.PLUG -> "Smart plug"
                            else -> "Chat"
                        },
                        maxLines = 1, overflow = TextOverflow.Ellipsis,
                    )
                },
                navigationIcon = {
                    if (inRoom) {
                        IconButton(onClick = { openSlug = null }) { Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Back to groups") }
                    } else {
                        IconButton(onClick = { vm.showAccount = true }) {
                            Icon(
                                if (vm.isSignedIn) Icons.Filled.AccountCircle else Icons.Outlined.AccountCircle,
                                contentDescription = if (vm.isSignedIn) "Account and alerts" else "Sign in",
                            )
                        }
                    }
                },
                actions = { Bell(vm) },
            )
        },
        bottomBar = {
            NavigationBar {
                NavigationBarItem(
                    selected = vm.tab == Tab.MAP, onClick = { vm.tab = Tab.MAP },
                    icon = { Icon(Icons.Filled.Map, contentDescription = null) }, label = { Text("Map") },
                )
                NavigationBarItem(
                    selected = vm.tab == Tab.LIST, onClick = { vm.tab = Tab.LIST },
                    icon = {
                        val newCount = vm.fires.count { it.isNew }
                        BadgedBox(badge = { if (newCount > 0) Badge { Text("$newCount") } }) {
                            Icon(Icons.Filled.LocalFireDepartment, contentDescription = null)
                        }
                    },
                    label = { Text("Wildfires") },
                )
                NavigationBarItem(
                    selected = vm.tab == Tab.CHAT, onClick = { vm.tab = Tab.CHAT },
                    icon = {
                        BadgedBox(badge = { if (vm.chatUnread > 0) Badge { Text(if (vm.chatUnread > 99) "99+" else vm.chatUnread.toString()) } }) {
                            Icon(Icons.AutoMirrored.Filled.Chat, contentDescription = if (vm.chatUnread > 0) "${vm.chatUnread} unread" else null)
                        }
                    },
                    label = { Text("Chat") },
                )
                NavigationBarItem(
                    selected = vm.tab == Tab.PLUG, onClick = { vm.tab = Tab.PLUG },
                    icon = { Icon(Icons.Filled.Power, contentDescription = null) }, label = { Text("Plug") },
                )
            }
        },
    ) { padding ->
        Box(Modifier.fillMaxSize().padding(padding)) {
            when (vm.tab) {
                Tab.MAP -> MapScreen(vm)
                Tab.LIST -> ListScreen(vm)
                Tab.CHAT -> {
                    val slug = openSlug
                    if (slug == null) ChatHomeScreen(vm, onOpen = { g -> openName = g.name; openSlug = g.slug })
                    else ChatRoomScreen(vm, slug, onAskNotifications = onAskNotifications)
                }
                Tab.PLUG -> PlugScreen(onAskNotifications)
            }
        }
    }

    if (vm.showAlerts) AlertsSheet(vm)
    if (vm.showAccount) AccountSheet(vm, onAskNotifications)
}

/** The bell with the number of unread alerts */
@Composable
fun Bell(vm: AppViewModel) {
    IconButton(onClick = { vm.showAlerts = true }) {
        BadgedBox(badge = {
            if (vm.unread > 0) Badge { Text(if (vm.unread > 99) "99+" else vm.unread.toString()) }
        }) {
            Icon(
                if (vm.unread > 0) Icons.Filled.NotificationsActive else Icons.Outlined.Notifications,
                contentDescription = if (vm.unread > 0) "Alerts, ${vm.unread} unread" else "Alerts",
            )
        }
    }
}
