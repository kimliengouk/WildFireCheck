import Foundation
import CoreLocation
import SwiftUI
import UserNotifications
import UIKit

enum AppTab: Hashable { case map, list, chat, plug }

extension Notification.Name {
    /// A push notification arrived while the app is open (the bell list reloads)
    static let wfcPushArrived = Notification.Name("wfcPushArrived")
}

/// Everything the screens share: the signed-in person, nearby fires, the bell count and navigation.
@MainActor
@Observable
final class AppState {
    // Account
    var user: AppUser?
    var subscription: Subscription?
    var serverPushEnabled = false
    var isSignedIn: Bool { user != nil }

    // Bell (fire alerts + messages from WildFireCheck) and Chat tab (unread chat messages)
    var unread = 0
    var chatUnread = 0

    // Chat navigation, the group on screen (no notification for it) and whether the app is in front
    var chatPath: [ChatRoute] = []
    var openChatSlug: String?
    var appActive = true

    // Fires
    var fires: [Fire] = []
    var firesLoading = false
    var firesError: String?
    var lastUpdated: Date?
    var center: CLLocationCoordinate2D?
    var centerLabel = "Finding your location…"
    var radius: Double = UserDefaults.standard.object(forKey: "wfc.radius") as? Double ?? 5 {
        didSet { UserDefaults.standard.set(radius, forKey: "wfc.radius") }
    }

    // Navigation
    var tab: AppTab = .map
    var showAlerts = false
    var showAccount = false
    var selectedFire: Fire?
    /// Bumped whenever the map should move (new search, tapped alert or list row)
    var mapFocus: CLLocationCoordinate2D?
    var mapFocusID = 0

    // Push
    private var pushToken: String?
    private var started = false

    // MARK: - Start-up

    func start() async {
        guard !started else { return }
        started = true
        await refreshMe()
        let saved = Self.savedCenter()
        if let saved {
            center = saved.coordinate
            centerLabel = saved.label
            focusMap(on: saved.coordinate)
            await refreshFires()
        }
        // A ZIP or area the person picked stays put; the location button switches back to GPS.
        if saved == nil || !Self.centerManual { await useMyLocation(silentIfDenied: saved != nil) }
    }

    // MARK: - Fires

    func refreshFires() async {
        guard let c = center else { return }
        firesLoading = true
        defer { firesLoading = false }
        do {
            fires = try await API.fires(lat: c.latitude, lon: c.longitude, radius: radius)
            firesError = nil
            lastUpdated = Date()
            if let sel = selectedFire, !fires.contains(sel) { selectedFire = fires.first(where: { $0.id == sel.id }) }
        } catch {
            firesError = error.localizedDescription
        }
    }

    func useMyLocation(silentIfDenied: Bool = false) async {
        guard let c = await LocationService.shared.currentLocation() else {
            if center == nil { centerLabel = "Enter a ZIP code" }
            if !silentIfDenied { firesError = "Couldn't get your location. Allow location for WildFireCheck in Settings, or enter a ZIP code." }
            return
        }
        Self.centerManual = false
        await setCenter(c, label: nil)
    }

    func useZip(_ zip: String) async -> Bool {
        let z = zip.filter(\.isNumber)
        guard z.count == 5 else { firesError = "Enter a 5-digit ZIP code."; return false }
        guard let place = await LocationService.shared.lookupZip(z) else { firesError = "We couldn't find ZIP \(z)."; return false }
        Self.centerManual = true
        await setCenter(place.coordinate, label: "\(place.label) \(z)")
        return true
    }

    // MARK: Chat: where to look for groups

    /// The Chat tab's own search point (ZIP code or current location). Until set, the map's area is used.
    var chatCenter: CLLocationCoordinate2D?
    var chatLabel: String?
    var chatPoint: CLLocationCoordinate2D? { chatCenter ?? center }
    var chatPlace: String { chatLabel ?? centerLabel }

    /// Groups near a ZIP code. Returns an error message, or nil when it worked.
    func chatUseZip(_ zip: String) async -> String? {
        let z = zip.filter(\.isNumber)
        guard z.count == 5 else { return "Enter a 5-digit ZIP code." }
        guard let place = await LocationService.shared.lookupZip(z) else { return "We couldn't find ZIP \(z)." }
        chatCenter = place.coordinate
        chatLabel = "\(place.label) \(z)"
        return nil
    }

    /// Groups near this phone. Returns an error message, or nil when it worked.
    func chatUseMyLocation() async -> String? {
        guard let c = await LocationService.shared.currentLocation() else {
            return "Couldn't get your location. Allow location for WildFireCheck in Settings, or enter a ZIP code."
        }
        chatCenter = c
        chatLabel = "Current location"
        if let name = await LocationService.shared.placeName(c) { chatLabel = name }
        return nil
    }

    func searchHere(_ c: CLLocationCoordinate2D) async {
        Self.centerManual = true
        await setCenter(c, label: nil, moveMap: false)
    }

    private func setCenter(_ c: CLLocationCoordinate2D, label: String?, moveMap: Bool = true) async {
        center = c
        centerLabel = label ?? "Your area"
        if moveMap { focusMap(on: c) }
        await refreshFires()
        if label == nil, let name = await LocationService.shared.placeName(c) { centerLabel = name }
        Self.saveCenter(c, label: centerLabel)
    }

    func focusMap(on c: CLLocationCoordinate2D) {
        mapFocus = c
        mapFocusID += 1
    }

    func show(_ fire: Fire) {
        selectedFire = fire
        tab = .map
        focusMap(on: fire.coordinate)
    }

    // MARK: - Account

    func refreshMe() async {
        guard Session.token != nil else { clearAccount(); return }
        do {
            let me = try await API.me()
            user = me.user
            subscription = me.subscription
            unread = me.unread ?? 0
            chatUnread = me.chatUnread ?? 0
            serverPushEnabled = me.push ?? false
            if user == nil { Session.clear() }
            await syncBadge()
            if user != nil { await registerPushIfReady() }
        } catch API.APIError.signedOut {
            clearAccount()
        } catch {
            // offline: keep what we have
        }
    }

    func signedIn(token: String) async {
        Session.save(token)
        await refreshMe()
    }

    func signOut() async {
        if let t = pushToken { try? await API.unregisterDevice(token: t) }
        await API.signOut()
        Session.clear()
        clearAccount()
    }

    private func clearAccount() {
        user = nil
        subscription = nil
        unread = 0
        chatUnread = 0
        Task { await syncBadge() }
    }

    // MARK: - Bell

    func refreshBadge() async {
        guard isSignedIn else { return }
        if let n = try? await API.badge() {
            unread = n.alerts
            chatUnread = n.chat
            await syncBadge()
        }
    }

    func markAlertsRead() async {
        guard isSignedIn, unread > 0 else { return }
        try? await API.markAlertsRead()
        unread = 0
        await syncBadge()
    }

    private func syncBadge() async {
        try? await UNUserNotificationCenter.current().setBadgeCount(unread + chatUnread)
    }

    /// Tapped a chat notification: switch to Chat and open that group
    func openChat(slug: String, name: String?) {
        tab = .chat
        chatPath = [.group(slug: slug, name: name ?? "Chat")]
    }

    func open(_ alert: AlertItem) {
        if alert.isMessage { return } // messages have nothing to show on the map
        showAlerts = false
        tab = .map
        if let c = alert.coordinate {
            focusMap(on: c)
            selectedFire = fires.first(where: { $0.name == alert.fire })
        }
    }

    // MARK: - Push notifications

    /// Called after alert sign-up: asks permission (once) and registers this phone with Apple/Firebase.
    func enableNotifications() async {
        let center = UNUserNotificationCenter.current()
        let granted = (try? await center.requestAuthorization(options: [.alert, .sound, .badge])) ?? false
        if granted { UIApplication.shared.registerForRemoteNotifications() }
    }

    func notificationsAllowed() async -> Bool {
        let s = await UNUserNotificationCenter.current().notificationSettings()
        return s.authorizationStatus == .authorized || s.authorizationStatus == .provisional
    }

    /// Firebase hands us a token for this phone; the server needs it to send alerts here.
    func receivedPushToken(_ token: String) async {
        pushToken = token
        await registerPushIfReady()
    }

    private func registerPushIfReady() async {
        guard let t = pushToken, isSignedIn else { return }
        try? await API.registerDevice(token: t)
    }

    // MARK: - Remember the last searched area

    private static func savedCenter() -> (coordinate: CLLocationCoordinate2D, label: String)? {
        let d = UserDefaults.standard
        guard d.object(forKey: "wfc.lat") != nil else { return nil }
        return (CLLocationCoordinate2D(latitude: d.double(forKey: "wfc.lat"), longitude: d.double(forKey: "wfc.lon")),
                d.string(forKey: "wfc.label") ?? "Your area")
    }

    /// True when the saved area was chosen by hand (ZIP or "Search this area"): keep it at launch instead of GPS.
    private static var centerManual: Bool {
        get { UserDefaults.standard.bool(forKey: "wfc.centerManual") }
        set { UserDefaults.standard.set(newValue, forKey: "wfc.centerManual") }
    }

    private static func saveCenter(_ c: CLLocationCoordinate2D, label: String) {
        let d = UserDefaults.standard
        d.set(c.latitude, forKey: "wfc.lat")
        d.set(c.longitude, forKey: "wfc.lon")
        d.set(label, forKey: "wfc.label")
    }
}
