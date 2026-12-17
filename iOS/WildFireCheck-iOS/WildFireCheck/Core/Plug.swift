import Foundation
import Security
import UIKit
import UserNotifications

// MARK: - Smart plug (Plug tab)
//
// Two kinds of plug, chosen in the Plug tab's setup:
//
// • Shelly Plus Plug US (recommended). The app talks to the plug directly:
//     - at home, over Wi-Fi:  http://<plug IP>/rpc/Switch.Set?id=0&on=true&toggle_after=900
//     - away, through Shelly Cloud:  POST https://<server>/v2/devices/api/set/switch?auth_key=…
//   The off-timer runs ON THE PLUG ("toggle_after"), so it turns off on time even if the phone, the app
//   or the internet is gone.
//
// • Amazon Smart Plug (Alexa). Amazon doesn't let other apps switch its plug, so each button opens a
//   link from the free "URL Routine Trigger" Alexa skill (virtualsmarthome.xyz), which starts an Alexa
//   routine the person sets up once (e.g. Plug on → wait 15 minutes → plug off). Alexa runs the timer.
//   The app can't read the plug's state, so it shows the last command.
//
// "On till I turn off" has a 2-hour safety limit: after 2 hours a notification asks "Keep it on?".
//   Shelly: the plug is switched on with a 2 h 5 min off-timer, so with no answer it turns itself off.
//           "Keep on" restarts that timer for another 2 hours.
//   Alexa:  the routine is "Plug on → wait 2 hours → plug off"; the notification offers to switch it on again.

/// Notification ids (outside the main-actor class so the app delegate can use them from any thread).
enum PlugIDs {
    static let notification = "wfc.plug.hold"
    static let category = "WFC_PLUG_HOLD"
    static let keepOn = "WFC_PLUG_KEEP_ON"
    static let turnOff = "WFC_PLUG_TURN_OFF"
}

enum PlugKind: String, Codable, CaseIterable, Identifiable {
    case shelly, alexa
    var id: String { rawValue }
    var title: String { self == .shelly ? "Shelly Plus Plug US" : "Amazon Smart Plug (Alexa)" }
}

enum PlugConnection: String, Codable, CaseIterable, Identifiable {
    case auto, local, cloud
    var id: String { rawValue }
    var title: String {
        switch self {
        case .auto: return "Automatic (home Wi-Fi first)"
        case .local: return "Home Wi-Fi only"
        case .cloud: return "Shelly Cloud only"
        }
    }
}

struct PlugConfig: Codable, Equatable {
    var kind: PlugKind = .shelly
    var name = "Smart plug"
    // Shelly
    var shellyIP = ""        // e.g. 192.168.1.50
    var shellyDeviceId = ""  // Shelly app → plug → Settings → Device information → Device ID
    var shellyServer = ""    // Shelly app → User settings → Authorization cloud key → Server
    var connection: PlugConnection = .auto
    // Alexa: links from the URL Routine Trigger skill
    var alexa15 = ""         // link for timed routine 1
    var alexa30 = ""         // link for timed routine 2
    var alexaMinutes1: Int?  // minutes of timed routine 1 (default 15)
    var alexaMinutes2: Int?  // minutes of timed routine 2 (default 30)

    var alexaMin1: Int { alexaMinutes1 ?? 15 }
    var alexaMin2: Int { alexaMinutes2 ?? 30 }
    /// Durations the person set up as Alexa routines (Alexa can't take any number of minutes).
    var alexaDurations: [Int] {
        var d: [Int] = []
        if !alexa15.isEmpty { d.append(alexaMin1) }
        if !alexa30.isEmpty && !d.contains(alexaMin2) { d.append(alexaMin2) }
        return d.sorted()
    }
    var alexaOn = ""
    var alexaOff = ""
}

/// What the plug is doing, as far as the app knows.
enum PlugMode: String, Codable { case off, timed, hold }

struct PlugLast: Codable {
    var mode: PlugMode
    var endsAt: Date?
}

@MainActor
@Observable
final class PlugController {
    static let shared = PlugController()

    static let holdLimit: TimeInterval = 2 * 3600   // "On till I turn off": ask after 2 hours
    static let holdGrace: TimeInterval = 5 * 60     // …and turn off 5 minutes later if nobody answers (Shelly)
    static let minMinutes = 1
    static let maxMinutes = 120                     // longer runs use "On till I turn off" (asks every 2 hours)

    private(set) var config: PlugConfig
    var isOn: Bool?            // nil = not known yet
    var endsAt: Date?          // when the plug turns off by itself
    var mode: PlugMode = .off
    var busy = false
    var message: String?
    var error: String?
    var via: String?           // "home Wi-Fi", "Shelly Cloud", "Alexa"

    private let defaults = UserDefaults.standard
    private let configKey = "wfc.plug.config"
    private let lastKey = "wfc.plug.last"

    private init() {
        if let data = UserDefaults.standard.data(forKey: configKey),
           let c = try? JSONDecoder().decode(PlugConfig.self, from: data) {
            config = c
        } else {
            config = PlugConfig()
        }
        if let data = UserDefaults.standard.data(forKey: lastKey),
           let last = try? JSONDecoder().decode(PlugLast.self, from: data) {
            mode = last.mode
            endsAt = last.endsAt
            if let e = last.endsAt, e < Date() { mode = .off; endsAt = nil }
            isOn = config.kind == .alexa ? (mode != .off) : nil
        }
    }

    // MARK: Settings

    var authKey: String {
        get { Keychain.get("shellyAuthKey") ?? "" }
        set { Keychain.set("shellyAuthKey", newValue.trimmingCharacters(in: .whitespacesAndNewlines)) }
    }

    var hasLocal: Bool { !config.shellyIP.trimmingCharacters(in: .whitespaces).isEmpty }
    var hasCloud: Bool { !config.shellyDeviceId.isEmpty && !config.shellyServer.isEmpty && !authKey.isEmpty }

    var isConfigured: Bool {
        switch config.kind {
        case .shelly: return hasLocal || hasCloud
        case .alexa: return [config.alexa15, config.alexa30, config.alexaOn, config.alexaOff].contains { !$0.isEmpty }
        }
    }

    /// Setup → Save
    func update(_ c: PlugConfig) {
        config = c
        if let data = try? JSONEncoder().encode(c) { defaults.set(data, forKey: configKey) }
        isOn = c.kind == .alexa ? (mode != .off) : nil
        via = nil; error = nil; message = nil
    }

    private func saveLast() {
        if let data = try? JSONEncoder().encode(PlugLast(mode: mode, endsAt: endsAt)) { defaults.set(data, forKey: lastKey) }
    }

    // MARK: Buttons

    /// "Turn on" for the minutes in the box (Shelly: any 1–120; Alexa: one of the routines set up)
    func turnOn(minutes: Int) async {
        guard (Self.minMinutes...Self.maxMinutes).contains(minutes) else {
            error = "Enter between \(Self.minMinutes) and \(Self.maxMinutes) minutes. For longer, use On till I turn off."
            return
        }
        cancelHoldNotification()
        let seconds = minutes * 60
        await run(success: "On for \(minutes) minute\(minutes == 1 ? "" : "s").") {
            switch self.config.kind {
            case .shelly: try await self.shellySet(on: true, toggleAfter: seconds)
            case .alexa:
                let link = minutes == self.config.alexaMin1 && !self.config.alexa15.isEmpty ? self.config.alexa15
                         : minutes == self.config.alexaMin2 && !self.config.alexa30.isEmpty ? self.config.alexa30 : ""
                if link.isEmpty { throw PlugError("There's no Alexa routine for \(minutes) minutes. Add one in the plug setup (tap the gear).") }
                try await self.alexa(link, label: "On \(minutes) min")
            }
            self.setState(on: true, mode: .timed, endsAt: Date().addingTimeInterval(TimeInterval(seconds)))
        }
    }

    /// "On till I turn off" (2-hour safety limit)
    func turnOnHold() async {
        await run(success: "On. After 2 hours you'll be asked whether to keep it on.") {
            try await self.startHold()
        }
    }

    /// From the 2-hour notification: keep it on for another 2 hours.
    func keepOn() async {
        await run(success: "Kept on for another 2 hours.") {
            try await self.startHold()
        }
    }

    func turnOff() async {
        cancelHoldNotification()
        await run(success: "Off.") {
            switch self.config.kind {
            case .shelly: try await self.shellySet(on: false, toggleAfter: nil)
            case .alexa: try await self.alexa(self.config.alexaOff, label: "Off")
            }
            self.setState(on: false, mode: .off, endsAt: nil)
        }
    }

    private func startHold() async throws {
        switch config.kind {
        case .shelly:
            try await shellySet(on: true, toggleAfter: Int(Self.holdLimit + Self.holdGrace))
            setState(on: true, mode: .hold, endsAt: Date().addingTimeInterval(Self.holdLimit + Self.holdGrace))
        case .alexa:
            try await alexa(config.alexaOn, label: "On till I turn off")
            setState(on: true, mode: .hold, endsAt: Date().addingTimeInterval(Self.holdLimit))
        }
        await scheduleHoldNotification()
    }

    private func run(success: String, _ work: @escaping @MainActor () async throws -> Void) async {
        guard !busy else { return }
        busy = true; error = nil; message = nil
        defer { busy = false }
        do {
            try await work()
            message = success
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func setState(on: Bool, mode: PlugMode, endsAt: Date?) {
        isOn = on
        self.mode = mode
        self.endsAt = endsAt
        saveLast()
    }

    // MARK: Status

    func refresh() async {
        guard isConfigured else { return }
        if config.kind == .alexa {
            // Alexa can't be asked; show the last command until its timer has run out
            if let e = endsAt, e < Date() { setState(on: false, mode: .off, endsAt: nil) }
            isOn = mode != .off
            via = "Alexa"
            return
        }
        do {
            let s = try await shellyStatus()
            error = nil
            isOn = s.on
            if s.on, let started = s.timerStartedAt, let duration = s.timerDuration, duration > 0 {
                endsAt = started.addingTimeInterval(duration)
                // Our 2 h 5 min timer means "On till I turn off"
                mode = abs(duration - (Self.holdLimit + Self.holdGrace)) < 1 ? .hold : .timed
            } else if s.on {
                endsAt = nil
                mode = .hold // switched on without a timer (e.g. in the Shelly app or with the button on the plug)
            } else {
                endsAt = nil
                mode = .off
                cancelHoldNotification()
            }
            saveLast()
        } catch {
            self.error = error.localizedDescription
        }
    }

    // MARK: Shelly

    struct ShellyStatus { var on: Bool; var timerStartedAt: Date?; var timerDuration: TimeInterval? }

    private enum Route { case local, cloud }

    private func routes() -> [Route] {
        switch config.connection {
        case .local: return hasLocal ? [.local] : []
        case .cloud: return hasCloud ? [.cloud] : []
        case .auto: return (hasLocal ? [Route.local] : []) + (hasCloud ? [Route.cloud] : [])
        }
    }

    private func shellySet(on: Bool, toggleAfter: Int?) async throws {
        try await viaRoutes { route in
            switch route {
            case .local:
                var q = "id=0&on=\(on)"
                if let t = toggleAfter { q += "&toggle_after=\(t)" }
                _ = try await self.localGet("/rpc/Switch.Set?" + q)
            case .cloud:
                var body: [String: Any] = ["id": self.config.shellyDeviceId.trimmingCharacters(in: .whitespaces), "channel": 0, "on": on]
                if let t = toggleAfter { body["toggle_after"] = t }
                _ = try await self.cloudPost("/v2/devices/api/set/switch", body: body)
            }
        }
    }

    private func shellyStatus() async throws -> ShellyStatus {
        var result: ShellyStatus?
        try await viaRoutes { route in
            switch route {
            case .local:
                let json = try await self.localGet("/rpc/Switch.GetStatus?id=0")
                result = Self.parseSwitch(json)
            case .cloud:
                let json = try await self.cloudPost("/v2/devices/api/get", body: ["ids": [self.config.shellyDeviceId.trimmingCharacters(in: .whitespaces)], "select": ["status"]])
                guard let sw = Self.findSwitch(json) else { throw PlugError("Shelly Cloud didn't return the plug's status. Is it online in the Shelly app?") }
                result = Self.parseSwitch(sw)
            }
        }
        guard let r = result else { throw PlugError("Couldn't read the plug's status.") }
        return r
    }

    /// Tries home Wi-Fi first (short timeout), then Shelly Cloud. Remembers which one worked.
    private func viaRoutes(_ work: @MainActor (Route) async throws -> Void) async throws {
        let list = routes()
        guard !list.isEmpty else { throw PlugError("Finish setting up the plug (tap the gear).") }
        var lastError: Error?
        for r in list {
            do {
                try await work(r)
                via = r == .local ? "home Wi-Fi" : "Shelly Cloud"
                return
            } catch {
                lastError = error
            }
        }
        throw lastError ?? PlugError("Couldn't reach the plug.")
    }

    private func localGet(_ path: String) async throws -> [String: Any] {
        var host = config.shellyIP.trimmingCharacters(in: .whitespacesAndNewlines)
        host = host.replacingOccurrences(of: "http://", with: "").replacingOccurrences(of: "https://", with: "")
        while host.hasSuffix("/") { host.removeLast() }
        guard let url = URL(string: "http://\(host)\(path)") else { throw PlugError("Check the plug's IP address.") }
        var req = URLRequest(url: url, timeoutInterval: 3)
        req.httpMethod = "GET"
        let (data, resp) = try await sendRequest(req, place: "the plug on your Wi-Fi (\(host))")
        let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        if let code = (resp as? HTTPURLResponse)?.statusCode, code == 401 {
            throw PlugError("The plug has a password set. Turn off its password (Shelly app → plug → Settings → Authentication), or use Shelly Cloud only.")
        }
        if let err = json["message"] as? String, json["code"] != nil { throw PlugError("Plug said: \(err)") }
        return json
    }

    private func cloudPost(_ path: String, body: [String: Any]) async throws -> Any {
        var server = config.shellyServer.trimmingCharacters(in: .whitespacesAndNewlines)
        server = server.replacingOccurrences(of: "https://", with: "").replacingOccurrences(of: "http://", with: "")
        while server.hasSuffix("/") { server.removeLast() }
        var comps = URLComponents(string: "https://\(server)\(path)")
        comps?.queryItems = [URLQueryItem(name: "auth_key", value: authKey)]
        guard let url = comps?.url else { throw PlugError("Check the Shelly Cloud server address.") }
        var req = URLRequest(url: url, timeoutInterval: 15)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.httpBody = try JSONSerialization.data(withJSONObject: body)
        let (data, resp) = try await sendRequest(req, place: "Shelly Cloud")
        let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
        if code == 401 || code == 403 { throw PlugError("Shelly Cloud refused the key. Copy the Authorization cloud key again (it changes when you change your Shelly password).") }
        if code == 429 { throw PlugError("Shelly Cloud allows one command per second. Try again.") }
        if code >= 400 { throw PlugError("Shelly Cloud error \(code). Check the device ID and that the plug is online in the Shelly app.") }
        return (try? JSONSerialization.jsonObject(with: data)) ?? [:]
    }

    private func sendRequest(_ req: URLRequest, place: String) async throws -> (Data, URLResponse) {
        do {
            return try await URLSession.shared.data(for: req)
        } catch let e as URLError {
            switch e.code {
            case .timedOut, .cannotConnectToHost, .cannotFindHost, .networkConnectionLost:
                throw PlugError("Couldn't reach \(place).")
            case .notConnectedToInternet:
                throw PlugError("No internet connection.")
            default:
                throw PlugError("Couldn't reach \(place): \(e.localizedDescription)")
            }
        }
    }

    /// Finds the "switch:0" status object anywhere in a Shelly Cloud reply.
    private static func findSwitch(_ any: Any) -> [String: Any]? {
        if let d = any as? [String: Any] {
            if let sw = d["switch:0"] as? [String: Any] { return sw }
            for v in d.values { if let f = findSwitch(v) { return f } }
        } else if let a = any as? [Any] {
            for v in a { if let f = findSwitch(v) { return f } }
        }
        return nil
    }

    private static func parseSwitch(_ d: [String: Any]) -> ShellyStatus {
        let on = (d["output"] as? Bool) ?? false
        let started = (d["timer_started_at"] as? Double).map { Date(timeIntervalSince1970: $0) }
        let duration = d["timer_duration"] as? Double
        return ShellyStatus(on: on, timerStartedAt: started, timerDuration: duration)
    }

    // MARK: Alexa (URL Routine Trigger)

    private func alexa(_ link: String, label: String) async throws {
        let s = link.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty else { throw PlugError("Add the Alexa link for \"\(label)\" in the plug setup (tap the gear).") }
        guard let url = URL(string: s), url.scheme == "https" else { throw PlugError("The Alexa link for \"\(label)\" should start with https://") }
        let (_, resp) = try await sendRequest(URLRequest(url: url, timeoutInterval: 15), place: "the Alexa routine trigger")
        if let code = (resp as? HTTPURLResponse)?.statusCode, code >= 400 {
            throw PlugError("The Alexa link for \"\(label)\" didn't work (error \(code)). Copy it again from virtualsmarthome.xyz.")
        }
        via = "Alexa"
    }

    // MARK: 2-hour notification

    nonisolated static func registerCategory() {
        let keep = UNNotificationAction(identifier: PlugIDs.keepOn, title: "Keep on 2 more hours", options: [])
        let off = UNNotificationAction(identifier: PlugIDs.turnOff, title: "Turn off now", options: [.destructive])
        let cat = UNNotificationCategory(identifier: PlugIDs.category, actions: [keep, off], intentIdentifiers: [], options: [])
        let center = UNUserNotificationCenter.current()
        center.getNotificationCategories { existing in
            var all = existing.filter { $0.identifier != PlugIDs.category }
            all.insert(cat)
            center.setNotificationCategories(all)
        }
    }

    private func scheduleHoldNotification() async {
        let center = UNUserNotificationCenter.current()
        let settings = await center.notificationSettings()
        if settings.authorizationStatus == .notDetermined {
            _ = try? await center.requestAuthorization(options: [.alert, .sound, .badge])
        }
        center.removePendingNotificationRequests(withIdentifiers: [PlugIDs.notification])
        let content = UNMutableNotificationContent()
        content.title = "\(config.name) is still on"
        content.body = config.kind == .shelly
            ? "It's been on for 2 hours. It turns off by itself in 5 minutes unless you keep it on."
            : "It's been on for 2 hours, so your Alexa routine turns it off now. Keep it on for 2 more hours?"
        content.sound = .default
        content.categoryIdentifier = PlugIDs.category
        content.userInfo = ["type": "plug"]
        if #available(iOS 15.0, *) { content.interruptionLevel = .timeSensitive }
        let trigger = UNTimeIntervalNotificationTrigger(timeInterval: Self.holdLimit, repeats: false)
        try? await center.add(UNNotificationRequest(identifier: PlugIDs.notification, content: content, trigger: trigger))
    }

    func cancelHoldNotification() {
        UNUserNotificationCenter.current().removePendingNotificationRequests(withIdentifiers: [PlugIDs.notification])
        UNUserNotificationCenter.current().removeDeliveredNotifications(withIdentifiers: [PlugIDs.notification])
    }

    /// Notification button pressed (the app may be in the background: ask iOS for a little time to finish).
    func handleAction(_ id: String) async {
        let task = UIApplication.shared.beginBackgroundTask(withName: "plug")
        defer { UIApplication.shared.endBackgroundTask(task) }
        if id == PlugIDs.keepOn { await keepOn() }
        else if id == PlugIDs.turnOff { await turnOff() }
    }
}

struct PlugError: LocalizedError {
    let text: String
    init(_ text: String) { self.text = text }
    var errorDescription: String? { text }
}

/// Tiny Keychain wrapper for the Shelly Cloud key (kept out of UserDefaults and backups in plain text).
enum Keychain {
    private static let service = "com.wildfirecheck.plug"

    static func get(_ account: String) -> String? {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service,
                                kSecAttrAccount as String: account, kSecReturnData as String: true, kSecMatchLimit as String: kSecMatchLimitOne]
        var out: AnyObject?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    static func set(_ account: String, _ value: String) {
        let base: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: account]
        SecItemDelete(base as CFDictionary)
        guard !value.isEmpty else { return }
        var add = base
        add[kSecValueData as String] = Data(value.utf8)
        add[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        SecItemAdd(add as CFDictionary, nil)
    }
}
