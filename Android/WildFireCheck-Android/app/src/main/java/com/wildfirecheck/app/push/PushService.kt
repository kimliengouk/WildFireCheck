package com.wildfirecheck.app.push

import android.Manifest
import android.app.PendingIntent
import android.content.Intent
import android.content.pm.PackageManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.google.firebase.messaging.FirebaseMessagingService
import com.google.firebase.messaging.RemoteMessage
import com.wildfirecheck.app.MainActivity
import com.wildfirecheck.app.R
import com.wildfirecheck.app.WfcApplication
import com.wildfirecheck.app.data.Api
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.launch

/** Lets the open app know a notification arrived (so the bell / Chat badge update right away). */
object PushEvents {
    private val _alerts = MutableSharedFlow<Unit>(extraBufferCapacity = 4)
    val alerts: SharedFlow<Unit> = _alerts
    fun alertArrived() { _alerts.tryEmit(Unit) }

    /** The chat group open on screen right now (no notification for messages you're already looking at) */
    @Volatile var openChat: String? = null
    /** Set while the app is on screen */
    @Volatile var appVisible: Boolean = false
}

/**
 * Receives fire alerts sent by the WildFireCheck server through Firebase Cloud Messaging.
 * When the app is in the background Android shows the notification by itself;
 * when it's open, we show it here and update the bell.
 */
class PushService : FirebaseMessagingService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    override fun onNewToken(token: String) {
        getSharedPreferences("wfc", MODE_PRIVATE).edit().putString("pushToken", token).apply()
        scope.launch {
            if (Api.token != null) try { Api.registerDevice(token) } catch (_: Exception) { }
        }
    }

    override fun onMessageReceived(message: RemoteMessage) {
        PushEvents.alertArrived()
        val n = message.notification ?: return
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED &&
            android.os.Build.VERSION.SDK_INT >= 33) return

        val type = message.data["type"] ?: "alert"
        val group = message.data["group"]
        val isChat = type == "chat" && group != null
        // Already reading that chat on screen: the message shows up there, no notification needed
        if (isChat && PushEvents.appVisible && PushEvents.openChat == group) return

        val open = Intent(this, MainActivity::class.java).apply {
            addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
            putExtra("type", type)
            if (isChat) { putExtra("group", group); putExtra("name", message.data["name"]) }
        }
        val requestCode = if (isChat) group.hashCode() else 0
        val pi = PendingIntent.getActivity(this, requestCode, open, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        val notification = NotificationCompat.Builder(this, if (isChat) WfcApplication.CHANNEL_CHAT else WfcApplication.CHANNEL_ALERTS)
            .setSmallIcon(R.drawable.ic_stat_flame)
            .setColor(ContextCompat.getColor(this, R.color.ember))
            .setContentTitle(n.title)
            .setContentText(n.body)
            .setStyle(NotificationCompat.BigTextStyle().bigText(n.body))
            .setPriority(if (isChat) NotificationCompat.PRIORITY_DEFAULT else NotificationCompat.PRIORITY_HIGH)
            .setCategory(if (isChat) NotificationCompat.CATEGORY_MESSAGE else NotificationCompat.CATEGORY_ALARM)
            .setAutoCancel(true)
            .setContentIntent(pi)
            .build()
        // One notification per chat group (a newer one replaces the older); every fire alert stays separate
        if (isChat) NotificationManagerCompat.from(this).notify("chat-$group", 1, notification)
        else NotificationManagerCompat.from(this).notify((System.currentTimeMillis() % Int.MAX_VALUE).toInt(), notification)
    }
}
