import SwiftUI
import UserNotifications
import FirebaseCore
import FirebaseMessaging

@main
struct WildFireCheckApp: App {
    @UIApplicationDelegateAdaptor(AppDelegate.self) private var delegate
    @State private var state = AppState()
    @Environment(\.scenePhase) private var scenePhase

    var body: some Scene {
        WindowGroup {
            RootView()
                .environment(state)
                .tint(Brand.ember)
                .task {
                    await delegate.attach(state)
                    await state.start()
                }
                .task {
                    // Keep the bell fresh while the app is open (the server also pushes when there's a new alert)
                    while !Task.isCancelled {
                        try? await Task.sleep(for: .seconds(60))
                        await state.refreshBadge()
                    }
                }
                .onChange(of: scenePhase) { _, phase in
                    state.appActive = phase == .active
                    guard phase == .active else { return }
                    Task {
                        await state.refreshBadge()
                        if let last = state.lastUpdated, Date().timeIntervalSince(last) > 300 { await state.refreshFires() }
                    }
                }
        }
    }
}

/// Push notifications: Firebase gives this phone a token, we send it to the server, and the server
/// notifies this phone when a fire is matched to the person's home (same moment the alert email goes out).
final class AppDelegate: NSObject, UIApplicationDelegate, UNUserNotificationCenterDelegate, MessagingDelegate {
    private weak var state: AppState?
    private var pendingToken: String?
    private var pendingOpenAlerts = false
    private var pendingChat: (slug: String, name: String?)?

    func application(_ application: UIApplication,
                     didFinishLaunchingWithOptions launchOptions: [UIApplication.LaunchOptionsKey: Any]? = nil) -> Bool {
        // GoogleService-Info.plist comes from your Firebase project (see Docs/MOBILE-SETUP.md).
        // Without it the app still works; only notifications are off.
        if Bundle.main.path(forResource: "GoogleService-Info", ofType: "plist") != nil {
            FirebaseApp.configure()
            Messaging.messaging().delegate = self
        }
        UNUserNotificationCenter.current().delegate = self
        PlugController.registerCategory() // "Keep on 2 more hours" / "Turn off now" buttons on the smart plug notification
        // Already allowed notifications earlier? Re-register so the token stays current.
        UNUserNotificationCenter.current().getNotificationSettings { settings in
            if settings.authorizationStatus == .authorized {
                DispatchQueue.main.async { application.registerForRemoteNotifications() }
            }
        }
        return true
    }

    @MainActor
    func attach(_ state: AppState) {
        self.state = state
        if let t = pendingToken {
            pendingToken = nil
            Task { await state.receivedPushToken(t) }
        }
        if pendingOpenAlerts {
            pendingOpenAlerts = false
            state.showAlerts = true
        }
        if let c = pendingChat {
            pendingChat = nil
            state.openChat(slug: c.slug, name: c.name)
        }
    }

    // MARK: Firebase token for this phone
    func messaging(_ messaging: Messaging, didReceiveRegistrationToken fcmToken: String?) {
        guard let token = fcmToken else { return }
        Task { @MainActor in
            if let state = self.state {
                await state.receivedPushToken(token)
            } else {
                self.pendingToken = token
            }
        }
    }

    // MARK: Notification arrives while the app is open → show it and update the bell
    func userNotificationCenter(_ center: UNUserNotificationCenter,
                                willPresent notification: UNNotification,
                                withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        let info = notification.request.content.userInfo
        let type = info["type"] as? String
        let group = info["group"] as? String
        if notification.request.content.categoryIdentifier == PlugIDs.category {
            completionHandler([.banner, .list, .sound]) // smart plug 2-hour check
            return
        }
        Task { @MainActor in
            await self.state?.refreshBadge()
            NotificationCenter.default.post(name: .wfcPushArrived, object: nil)
            // Already reading that chat on screen: the message shows up there, no banner needed
            if type == "chat", let group, self.state?.openChatSlug == group, self.state?.appActive == true {
                completionHandler([])
            } else {
                completionHandler([.banner, .list, .sound, .badge])
            }
        }
    }

    // MARK: Person tapped a notification → open the alerts list
    func userNotificationCenter(_ center: UNUserNotificationCenter,
                                didReceive response: UNNotificationResponse,
                                withCompletionHandler completionHandler: @escaping () -> Void) {
        let info = response.notification.request.content.userInfo
        let type = info["type"] as? String
        let group = info["group"] as? String
        let name = info["name"] as? String
        // Smart plug 2-hour check: "Keep on" / "Turn off now" (or a tap → open the Plug tab)
        if response.notification.request.content.categoryIdentifier == PlugIDs.category {
            let action = response.actionIdentifier
            Task { @MainActor in
                if action == PlugIDs.keepOn || action == PlugIDs.turnOff {
                    await PlugController.shared.handleAction(action)
                } else {
                    self.state?.tab = .plug
                }
                completionHandler()
            }
            return
        }
        Task { @MainActor in
            if type == "chat", let group {
                // Chat notification → open that group
                if let state = self.state { state.openChat(slug: group, name: name); await state.refreshBadge() }
                else { self.pendingChat = (group, name) }
            } else if let state = self.state {
                state.showAlerts = true
                await state.refreshBadge()
            } else {
                self.pendingOpenAlerts = true
            }
        }
        completionHandler()
    }
}
