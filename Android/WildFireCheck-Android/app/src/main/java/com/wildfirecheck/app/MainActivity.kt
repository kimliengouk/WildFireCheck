package com.wildfirecheck.app

import android.Manifest
import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Intent
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import coil.ImageLoader
import coil.ImageLoaderFactory
import coil.decode.GifDecoder
import coil.decode.ImageDecoderDecoder
import com.wildfirecheck.app.data.Api
import com.wildfirecheck.app.data.LocationHelper
import com.wildfirecheck.app.ui.RootScreen
import com.wildfirecheck.app.ui.WfcTheme

class WfcApplication : Application(), ImageLoaderFactory {
    /** Images everywhere in the app; animated GIFs in chat play (Android 9+ uses the faster system decoder). */
    override fun newImageLoader(): ImageLoader = ImageLoader.Builder(this)
        .components { if (Build.VERSION.SDK_INT >= 28) add(ImageDecoderDecoder.Factory()) else add(GifDecoder.Factory()) }
        .crossfade(true)
        .build()

    override fun onCreate() {
        super.onCreate()
        Api.init(this)
        com.wildfirecheck.app.data.PlugController.init(this) // Plug tab settings + last state
        // Android 8+: notifications need a channel (people can change its sound in system settings)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(CHANNEL_ALERTS, getString(R.string.channel_alerts), NotificationManager.IMPORTANCE_HIGH).apply {
                description = getString(R.string.channel_alerts_desc)
                enableVibration(true)
            }
            val chat = NotificationChannel(CHANNEL_CHAT, getString(R.string.channel_chat), NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = getString(R.string.channel_chat_desc)
            }
            // Plug tab: "still on after 2 hours, keep it on?"
            val plug = NotificationChannel(com.wildfirecheck.app.data.PlugController.CHANNEL, getString(R.string.channel_plug), NotificationManager.IMPORTANCE_HIGH).apply {
                description = getString(R.string.channel_plug_desc)
            }
            getSystemService(NotificationManager::class.java).createNotificationChannels(listOf(channel, chat, plug))
        }
    }

    companion object {
        const val CHANNEL_ALERTS = "fire_alerts" // same ids the server sends
        const val CHANNEL_CHAT = "chat"
    }
}

class MainActivity : ComponentActivity() {
    private val vm: AppViewModel by viewModels()

    private val askLocation = registerForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { result ->
        vm.start(locationAllowed = result.values.any { it })
    }

    /** Asked after the person turns on alerts (Android 13+) */
    val askNotifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            WfcTheme {
                RootScreen(vm, onAskNotifications = ::requestNotificationPermission)
            }
        }
        handle(intent)

        if (LocationHelper(this).hasPermission()) vm.start(locationAllowed = true)
        else askLocation.launch(arrayOf(Manifest.permission.ACCESS_COARSE_LOCATION, Manifest.permission.ACCESS_FINE_LOCATION))
    }

    override fun onStart() {
        super.onStart()
        com.wildfirecheck.app.push.PushEvents.appVisible = true
        vm.refreshBadgeNow() // bell + Chat numbers may have changed while the app was closed
    }

    override fun onStop() {
        com.wildfirecheck.app.push.PushEvents.appVisible = false
        super.onStop()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    /** Tapped a notification (fire alert or a message from WildFireCheck) → open the alerts list */
    private fun handle(intent: Intent?) {
        if (intent == null) return
        val type = intent.getStringExtra("type")
        if (type == "chat") {
            // Tapped a chat notification → open that group
            intent.getStringExtra("group")?.let { vm.openChat(it, intent.getStringExtra("name")) }
            intent.removeExtra("type")
        } else if (type == "plug") {
            // Smart plug 2-hour notification → open the Plug tab
            vm.tab = Tab.PLUG
            intent.removeExtra("type")
        } else if (type in setOf("alert", "message", "test")) {
            vm.showAlerts = true
            intent.removeExtra("type")
        }
    }

    private fun requestNotificationPermission() {
        if (Build.VERSION.SDK_INT >= 33) askNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
    }
}
