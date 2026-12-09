import Foundation
import CoreLocation

/// Talks to the WildFireCheck server. All data lives on the server; the app only reads it and shows it.
enum API {
    /// Change this to test against your own computer, e.g. "https://localhost:44337" (with a trusted certificate).
    static let baseURL = URL(string: "https://www.wildfirecheck.com")!

    enum APIError: LocalizedError {
        case server(String)
        case network
        case signedOut

        var errorDescription: String? {
            switch self {
            case .server(let m): return m
            case .network: return "Can't reach WildFireCheck. Check your internet connection."
            case .signedOut: return "Please sign in again."
            }
        }
    }

    private static let session: URLSession = {
        let c = URLSessionConfiguration.default
        c.timeoutIntervalForRequest = 25
        c.httpCookieStorage = nil          // the app uses its own sign-in token, not website cookies
        c.httpShouldSetCookies = false
        c.requestCachePolicy = .reloadIgnoringLocalCacheData
        return URLSession(configuration: c)
    }()

    // MARK: Fires & alerts (MobileApi.ashx)

    static func fires(lat: Double, lon: Double, radius: Double) async throws -> [Fire] {
        let r: FiresResponse = try await get("MobileApi.ashx", ["action": "fires", "lat": num(lat), "lon": num(lon), "radius": num(radius)])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't load fires.") }
        return r.fires ?? []
    }

    static func me() async throws -> MeResponse {
        try await get("MobileApi.ashx", ["action": "me"])
    }

    static func alerts() async throws -> AlertsResponse {
        try await get("MobileApi.ashx", ["action": "alerts"])
    }

    /// Unread alerts (bell) and unread chat messages (Chat tab)
    static func badge() async throws -> (alerts: Int, chat: Int) {
        let r: BadgeResponse = try await get("MobileApi.ashx", ["action": "badge"])
        return (r.unread ?? 0, r.chatUnread ?? 0)
    }

    static func markAlertsRead() async throws {
        let _: BasicResponse = try await post("MobileApi.ashx", "markread", [:])
    }

    /// Alert sign-up: ZIP code + radius (5/10/25/50 mi). `gps` = exact point from "Use my current location"
    /// (otherwise the server uses the ZIP's centre). `address` + `addressPoint` keep an older street-address sign-up as it is.
    static func subscribe(zip: String?, radius: Int, emailAlerts: Bool, gps: CLLocationCoordinate2D? = nil,
                          address: String? = nil, addressPoint: CLLocationCoordinate2D? = nil) async throws -> String {
        var form = ["zip": zip ?? "", "radius": String(radius), "emailAlerts": emailAlerts ? "1" : "0"]
        if let address, let p = addressPoint {
            form["address"] = address; form["lat"] = num(p.latitude); form["lon"] = num(p.longitude)
        } else if let g = gps {
            form["source"] = "gps"; form["lat"] = num(g.latitude); form["lon"] = num(g.longitude)
        }
        let r: BasicResponse = try await post("MobileApi.ashx", "subscribe", form)
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't save your alert address.") }
        return r.message ?? "Saved."
    }

    static func unsubscribe() async throws -> String {
        let r: BasicResponse = try await post("MobileApi.ashx", "unsubscribe", [:])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't turn off alerts.") }
        return r.message ?? "Alerts are turned off."
    }

    static func registerDevice(token: String) async throws {
        let _: BasicResponse = try await post("MobileApi.ashx", "registerdevice", ["token": token, "platform": "ios"])
    }

    static func unregisterDevice(token: String) async throws {
        let _: BasicResponse = try await post("MobileApi.ashx", "unregisterdevice", ["token": token])
    }

    // MARK: Sign-in (same email code as Community Chat on the website)

    static func requestCode(email: String) async throws -> String {
        let r: BasicResponse = try await post("CommunityApi.ashx", "requestcode", ["email": email])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't send the code.") }
        return r.message ?? "We emailed you a 6-digit code."
    }

    static func verifyCode(email: String, code: String, name: String?) async throws -> VerifyResponse {
        try await post("CommunityApi.ashx", "verifycode", ["email": email, "code": code, "name": name ?? ""])
    }

    static func signOut() async {
        do { let _: BasicResponse = try await post("CommunityApi.ashx", "signout", [:]) } catch { }
    }

    // MARK: Community chat (CommunityApi.ashx)

    static func groups(lat: Double, lon: Double) async throws -> [ChatGroup] {
        let r: GroupsResponse = try await get("CommunityApi.ashx", ["action": "groups", "lat": num(lat), "lon": num(lon)])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't load groups.") }
        return r.groups ?? []
    }

    static func group(_ slug: String) async throws -> GroupResponse {
        try await get("CommunityApi.ashx", ["action": "group", "g": slug])
    }

    static func messages(_ slug: String, after: Int64) async throws -> MessagesResponse {
        try await get("CommunityApi.ashx", ["action": "messages", "g": slug, "after": String(after)])
    }

    /// Starts a new neighborhood group (the creator becomes its organizer). Returns the new group's slug.
    static func createGroup(name: String, description: String, place: String, lat: Double, lon: Double, radius: Double) async throws -> String {
        let r: CreateGroupResponse = try await post("CommunityApi.ashx", "creategroup", [
            "name": name, "description": description, "place": place,
            "lat": num(lat), "lon": num(lon), "radius": num(radius),
        ])
        guard r.ok, let slug = r.slug else { throw APIError.server(r.message ?? "Couldn't create the group.") }
        return slug
    }

    static func join(_ slug: String, lat: Double, lon: Double) async throws {
        let r: BasicResponse = try await post("CommunityApi.ashx", "join", ["g": slug, "lat": num(lat), "lon": num(lon)])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't join the group.") }
    }

    static func leave(_ slug: String) async throws {
        let r: BasicResponse = try await post("CommunityApi.ashx", "leave", ["g": slug])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't leave the group.") }
    }

    /// "I'm typing" — the others in the group see it for a few seconds. Errors are ignored.
    static func typing(_ slug: String) async {
        let _: BasicResponse? = try? await post("CommunityApi.ashx", "typing", ["g": slug])
    }

    /// Message with a photo, GIF or video (see MediaPrep). Long timeout: a video can take minutes on mobile data.
    static func postMedia(_ slug: String, body: String, media: PreparedMedia) async throws {
        let boundary = "wfc-" + UUID().uuidString
        var data = Data()
        func field(_ name: String, _ value: String) {
            data.append("--\(boundary)\r\nContent-Disposition: form-data; name=\"\(name)\"\r\n\r\n\(value)\r\n".data(using: .utf8)!)
        }
        func file(_ name: String, _ filename: String, _ mime: String, _ bytes: Data) {
            data.append("--\(boundary)\r\nContent-Disposition: form-data; name=\"\(name)\"; filename=\"\(filename)\"\r\nContent-Type: \(mime)\r\n\r\n".data(using: .utf8)!)
            data.append(bytes)
            data.append("\r\n".data(using: .utf8)!)
        }
        field("g", slug)
        field("body", body)
        field("kind", media.kind)
        file("image", media.fileName, media.mime, try Data(contentsOf: media.fileURL, options: .mappedIfSafe))
        if let poster = media.poster { file("poster", "poster.jpg", "image/jpeg", poster) }
        data.append("--\(boundary)--\r\n".data(using: .utf8)!)

        var req = request("CommunityApi.ashx", query: ["action": "post"])
        req.httpMethod = "POST"
        req.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
        req.timeoutInterval = 300
        let result: (Data, URLResponse)
        do { result = try await uploadSession.upload(for: req, from: data) }
        catch { throw APIError.server("The upload stopped. Check your internet connection and try again.") }
        let status = (result.1 as? HTTPURLResponse)?.statusCode ?? 0
        if status == 413 || status == 404 { throw APIError.server("That \(media.kind) is too large to upload.") }
        if status == 401 { Session.clear(); throw APIError.signedOut }
        guard let r = try? JSONDecoder().decode(BasicResponse.self, from: result.0) else {
            throw APIError.server("The upload didn't finish (HTTP \(status)). Please try again.")
        }
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't send your \(media.kind).") }
    }

    private static let uploadSession: URLSession = {
        let c = URLSessionConfiguration.default
        c.timeoutIntervalForRequest = 120
        c.timeoutIntervalForResource = 600
        return URLSession(configuration: c)
    }()

    static func postMessage(_ slug: String, body: String) async throws {
        let r: BasicResponse = try await post("CommunityApi.ashx", "post", ["g": slug, "body": body])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't send your message.") }
    }

    /// The notification switch in a chat group. Returns the server's message.
    static func setNotify(_ slug: String, on: Bool) async throws -> String {
        let r: BasicResponse = try await post("CommunityApi.ashx", "setnotify", ["g": slug, "on": on ? "1" : "0"])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't change notifications.") }
        return r.message ?? (on ? "Notifications on." : "Notifications off.")
    }

    static func deleteMessage(_ id: Int64) async throws {
        let r: BasicResponse = try await post("CommunityApi.ashx", "deletemessage", ["id": String(id)])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't delete the message.") }
    }

    static func report(_ id: Int64, reason: String) async throws -> String {
        let r: BasicResponse = try await post("CommunityApi.ashx", "report", ["id": String(id), "reason": reason])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't send the report.") }
        return r.message ?? "Thanks. Our moderators will take a look."
    }

    static func setName(_ name: String) async throws {
        let r: BasicResponse = try await post("CommunityApi.ashx", "setname", ["name": name])
        guard r.ok else { throw APIError.server(r.message ?? "Couldn't save your name.") }
    }

    /// Full URL for server paths such as "/CommunityImage.ashx?s=t&id=…"
    static func absolute(_ path: String) -> URL? {
        URL(string: path, relativeTo: baseURL)?.absoluteURL
    }

    // MARK: - Plumbing

    private static func num(_ d: Double) -> String { String(format: "%.6f", d) }

    private static func request(_ path: String, query: [String: String]) -> URLRequest {
        var comps = URLComponents(url: baseURL.appendingPathComponent(path), resolvingAgainstBaseURL: false)!
        comps.queryItems = query.map { URLQueryItem(name: $0.key, value: $0.value) }
        var req = URLRequest(url: comps.url!)
        req.setValue("application/json", forHTTPHeaderField: "Accept")
        req.setValue("ios", forHTTPHeaderField: "X-WFC-App")
        if let token = Session.token { req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
        return req
    }

    private static func get<T: Decodable>(_ path: String, _ query: [String: String]) async throws -> T {
        try await send(request(path, query: query))
    }

    private static func post<T: Decodable>(_ path: String, _ action: String, _ form: [String: String]) async throws -> T {
        var req = request(path, query: ["action": action])
        req.httpMethod = "POST"
        req.setValue("application/x-www-form-urlencoded; charset=utf-8", forHTTPHeaderField: "Content-Type")
        req.httpBody = formEncode(form).data(using: .utf8)
        return try await send(req)
    }

    private static func send<T: Decodable>(_ req: URLRequest) async throws -> T {
        let result: (Data, URLResponse)
        do {
            result = try await session.data(for: req)
        } catch {
            throw APIError.network
        }
        let (data, response) = result
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if status == 401 {
            Session.clear()
            throw APIError.signedOut
        }
        do {
            return try JSONDecoder().decode(T.self, from: data)
        } catch {
            if let basic = try? JSONDecoder().decode(BasicResponse.self, from: data), let m = basic.message { throw APIError.server(m) }
            throw APIError.server(status >= 500 ? "The server had a problem (HTTP \(status)). Please try again in a minute." : "Unexpected reply from the server (HTTP \(status)).")
        }
    }

    private static func formEncode(_ form: [String: String]) -> String {
        var allowed = CharacterSet.alphanumerics
        allowed.insert(charactersIn: "-._~")
        return form.map { key, value in
            let k = key.addingPercentEncoding(withAllowedCharacters: allowed) ?? key
            let v = value.addingPercentEncoding(withAllowedCharacters: allowed) ?? ""
            return "\(k)=\(v)"
        }.joined(separator: "&")
    }
}

/// The sign-in token, kept in the iOS Keychain (encrypted, survives app updates).
enum Session {
    private static let account = "wfc.session"
    private static var cached: String?
    private static var loaded = false

    static var token: String? {
        if !loaded { cached = Keychain.read(account); loaded = true }
        return cached
    }

    static func save(_ token: String) {
        Keychain.write(account, token)
        cached = token
        loaded = true
    }

    static func clear() {
        Keychain.delete(account)
        cached = nil
        loaded = true
    }
}

enum Keychain {
    private static let service = "com.wildfirecheck.app"

    static func read(_ account: String) -> String? {
        let q: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecReturnData as String: true,
            kSecMatchLimit as String: kSecMatchLimitOne
        ]
        var item: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &item) == errSecSuccess, let data = item as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }

    static func write(_ account: String, _ value: String) {
        delete(account)
        let q: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account,
            kSecValueData as String: Data(value.utf8),
            kSecAttrAccessible as String: kSecAttrAccessibleAfterFirstUnlock
        ]
        SecItemAdd(q as CFDictionary, nil)
    }

    static func delete(_ account: String) {
        let q: [String: Any] = [
            kSecClass as String: kSecClassGenericPassword,
            kSecAttrService as String: service,
            kSecAttrAccount as String: account
        ]
        SecItemDelete(q as CFDictionary)
    }
}
