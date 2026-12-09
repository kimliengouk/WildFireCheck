# WildFireCheck mobile apps – setup guide

Two native apps (no website inside an app):

| | Folder | Built with | Needs |
|---|---|---|---|
| iPhone | `WildFireCheck-iOS.zip` | Swift + SwiftUI, iOS 17+ | A Mac with **Xcode 16 or newer** |
| Android | `WildFireCheck-Android.zip` | Kotlin + Jetpack Compose, Android 8+ | **Android Studio** (any recent version) on Windows or Mac |

Both apps have the same screens:
- **Map**: fires around your location or a ZIP code, the search radius and a card for the tapped fire.
- **Wildfires**: the closest fires, nearest first. Tap one to see it on the map.
- **Chat**: the neighborhood groups from wildfirecheck.com/community.
- **🔔 Bell** (top right): a red number shows unread alerts, and tapping it opens the alert list.
- **Account** (top left): sign in with an emailed 6-digit code (the same as the website chat), add your home address for alerts, and choose whether to also get alerts by email.

All data lives on your server. The apps only read it. When the server matches a fire to a home, it sends the alert email (as before) **and** a phone notification.

---

## Part 1 – Server (do this first)

1. **Publish the website** as usual. It includes the new `MobileApi.ashx`, `PushNotifier.cs` and the updated chat sign-in. The new tables (`app_devices`, `app_user_state`) are created automatically.
   The apps work right away (map, list, chat, bell). Only the pop-up notifications need steps 2–4.

2. **Create a Firebase project**. It's free and delivers notifications to both iPhone and Android.
   - Go to https://console.firebase.google.com → **Add project** → name it "WildFireCheck". Analytics isn't needed.

3. **Give the server permission to send notifications.**
   - Firebase → ⚙ **Project settings** → **Service accounts** → **Generate new private key**. A `.json` file downloads.
   - Rename it to `firebase-service-account.json` and upload it to the site's **`App_Data`** folder. App_Data is never visible on the web.
   - Treat this file like a password. Don't email it or put it anywhere public.

4. **Turn push on** in `Web.config`:
   ```xml
   <add key="Push:Enabled" value="true" />
   ```
   Upload Web.config.
   Admin → Overview now shows "Phone app notifications: Push is **on**".

**Test:** install an app (Part 2 or 3) and sign in. Then open Admin → Overview → **Send a message to the app**, enter the email you signed in with, a title and a message, and press **Send to app**.
- The message always appears in the app's bell list (the red number goes up within a minute, or right away when you reopen the app).
- With push set up, it also pops up as a notification. The result line under the button tells you whether a phone received it.
If no notification arrives, read `App_Data/push_log.txt`.

---

## Part 2 – iPhone app

1. Unzip `WildFireCheck-iOS.zip` on your Mac and double-click **`WildFireCheck.xcodeproj`**.
   On first open, Xcode downloads the Firebase package. Wait for it to finish (bottom-left progress).
2. Click the blue **WildFireCheck** project → target **WildFireCheck** → **Signing & Capabilities**:
   - **Team**: choose your Apple Developer team.
   - **Bundle Identifier**: `com.wildfirecheck.app`. If Apple says it's taken, change it, for example to `com.yourname.wildfirecheck`.
   - Check that **Push Notifications** and **Background Modes → Remote notifications** are listed. They're pre-set; click **+ Capability** if they're missing.
3. **Connect Firebase:**
   - Firebase → ⚙ Project settings → **Add app → iOS**, using the same bundle ID → download **`GoogleService-Info.plist`**.
   - Drag it into Xcode, into the yellow **WildFireCheck** folder (tick "Copy items if needed").
4. **Let Firebase talk to Apple:**
   - At https://developer.apple.com → Certificates, IDs & Profiles → **Keys** → **+** → tick **Apple Push Notifications service (APNs)** → download the `.p8` file. Note the **Key ID** and your **Team ID**.
   - Firebase → ⚙ Project settings → **Cloud Messaging** → Apple app configuration → **APNs Authentication Key → Upload** the .p8 with the Key ID and Team ID.
5. Plug in your iPhone, select it at the top of Xcode, and press **▶ Run**.
   - Allow location when asked.
   - Account → sign in → add your home address → **Allow** notifications.

**Publishing:** Product → **Archive** → Distribute App → App Store Connect.
In App Store Connect, fill in the description, screenshots, privacy policy URL (`https://www.wildfirecheck.com/privacy-policy.html`) and the privacy questions. The app collects email, location and chat messages for app functionality, and does no tracking.
The app already includes Apple's required privacy file (`PrivacyInfo.xcprivacy`).

---

## Part 3 – Android app

1. Open **Android Studio** → **Open** → choose the unzipped `WildFireCheck-Android` folder. Let Gradle sync; it downloads libraries the first time.
   If Android Studio offers to upgrade Gradle or plugins, it's safe to accept.
2. **Google Maps key.** The map needs this; without it the map area is blank.
   - Go to https://console.cloud.google.com, using the same Google account as Firebase. Pick the Firebase project.
   - Go to **APIs & Services → Library** → enable **Maps SDK for Android**.
   - Go to **APIs & Services → Credentials → Create credentials → API key**.
   - Restrict the key to Android apps, with package `com.wildfirecheck.app` and your SHA-1. Android Studio shows the SHA-1 under Gradle → signingReport.
   - Open `local.properties` (in the WildFireCheck-Android folder) (Android Studio creates it) and add:
     ```
     MAPS_API_KEY=AIza...your key...
     ```
   Map loads in the Android app are free. Google requires a billing account on the project, but there's no charge for this use.
3. **Connect Firebase:** Firebase → ⚙ Project settings → **Add app → Android**, package `com.wildfirecheck.app` → download **`google-services.json`** → put it in the **`app`** folder.
4. Connect your Android phone with USB debugging on, or use an emulator **with Google Play**. Press **▶ Run**.

**Publishing:**
- Build → **Generate Signed App Bundle** (.aab) → upload to https://play.google.com/console. There's a one-time $25 fee.
- Complete the **Data safety** form, with the same answers as Apple, and give the privacy policy URL.
- New personal developer accounts must run a closed test with at least 12 testers for 14 days before going public.

---

## How the pieces connect

```
Fire data (every 5 min) ─▶ server matches fires to subscriber homes
                                   │
                ┌──────────────────┴───────────────────┐
           alert email                         PushNotifier → Firebase
     (unless the person turned               → Apple (iPhone) / Google (Android)
      email off in the app)                  → "🔥 Canyon Fire – 3.2 mi away"
                                   │
          app opens → pulls alerts from MobileApi.ashx → bell number clears
```

- **Chat notifications:** when someone posts in a group, the other members get a phone notification ("Canyon Box Park Neighbor: 3 new messages · Ann: …").
  - Each person turns it on or off **per group** with the Notifications switch at the top of the group (app) or the 🔔 button (website). It's on when you join.
  - At most one notification per group every 15 minutes, unless the person opened the chat in between. Nothing is sent for messages they've already read, or for their own messages.
  - The **Chat** tab shows the number of unread messages, and each group shows "3 new".
  - On Android, chat uses its own notification category ("Neighborhood chat"), so people can silence chat in phone settings and still get fire alerts.
- **Signing in** in the app uses the same email code as the website chat, so one account covers chat and alerts.
- **Signing up for alerts** in the app is confirmed right away. The sign-in code already proved the email address.
- **Signing out** stops notifications to that phone. Phones that uninstall the app are removed automatically.
- **Testing on your PC (optional):** change `baseURL` in `WildFireCheck/Core/API.swift` (iOS) and `BASE_URL` in `app/build.gradle.kts` (Android).

## Files
- Server: `WildFireCheck/MobileApi.ashx(.cs)`, `WildFireCheck/PushNotifier.cs`, the chat sign-in (`CommunityApi.ashx.cs`) and the alert sender (`SendEmailAlert.cs`).
- Logs: `App_Data/push_log.txt` (each notification), `App_Data/admin_log.txt` (sign-ups).
- Database: `app_devices` (phones) and `app_user_state` (bell) tables, plus the `users_subscribe.email_alerts` column. The SQL is in `Docs/database-setup.sql`.
