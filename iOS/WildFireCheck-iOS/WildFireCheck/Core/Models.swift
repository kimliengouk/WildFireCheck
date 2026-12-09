import Foundation
import CoreLocation

// JSON shapes returned by https://www.wildfirecheck.com/MobileApi.ashx and /CommunityApi.ashx.
// Every field the server may leave out is optional, so a missing value never breaks decoding.

struct BasicResponse: Decodable {
    let ok: Bool
    let message: String?
}

struct CreateGroupResponse: Decodable {
    let ok: Bool
    let slug: String?
    let message: String?
}

// MARK: - Fires

struct Fire: Decodable, Identifiable, Hashable {
    let id: String
    let name: String
    let discovered: String?
    let status: String?
    let zip: String?
    let lat: Double
    let lon: Double
    let acres: Double?
    let contained: String?
    let windMph: Double?
    let windDir: String?
    let distance: Double

    var coordinate: CLLocationCoordinate2D { CLLocationCoordinate2D(latitude: lat, longitude: lon) }

    var discoveredDate: Date? { Dates.parse(discovered) }

    /// Reported in the last 24 hours
    var isNew: Bool {
        guard let d = discoveredDate else { return false }
        return Date().timeIntervalSince(d) < 24 * 3600
    }

    var acresText: String {
        guard let a = acres else { return "—" }
        return a < 10 ? String(format: "%.1f", a) : a.formatted(.number.precision(.fractionLength(0)))
    }

    var containedText: String {
        guard let c = contained, !c.isEmpty else { return "—" }
        return c.hasSuffix("%") ? c : c + "%"
    }

    var windText: String {
        let dir = windDir ?? ""
        if let w = windMph { return "\(Int(w.rounded())) mph \(dir)".trimmingCharacters(in: .whitespaces) }
        return dir.isEmpty ? "—" : dir
    }

    var distanceText: String { Format.miles(distance) }
}

struct FiresResponse: Decodable {
    let ok: Bool
    let fires: [Fire]?
    let message: String?
}

// MARK: - Account & alerts

struct AppUser: Decodable, Equatable {
    let id: Int
    let name: String?
    let email: String?
    let needsName: Bool?
    let banned: Bool?
}

struct Subscription: Decodable, Equatable {
    let address: String?
    let zip: String?
    let lat: Double?
    let lon: Double?
    let verified: Bool?
    let emailAlerts: Bool?
    /// Alert radius in miles: 5, 10, 25 or 50
    let radius: Int?
    /// "zip" (ZIP centre), "gps" (current location) or "address" (older sign-ups with a street address)
    let source: String?

    var miles: Int { radius ?? 10 }
    var zip5: String? { zip.flatMap { z in z.range(of: #"\d{5}"#, options: .regularExpression).map { String(z[$0]) } } }

    /// "ZIP 92887", "Current location (ZIP 92887)" or the street address
    var placeText: String {
        switch source {
        case "zip": return "ZIP \(zip5 ?? "")"
        case "gps": return "Current location" + (zip5.map { " (ZIP \($0))" } ?? "")
        default: return address ?? zip5.map { "ZIP \($0)" } ?? "Your home"
        }
    }
}

struct MeResponse: Decodable {
    let ok: Bool
    let user: AppUser?
    let subscription: Subscription?
    let unread: Int?
    let push: Bool?
    let chatUnread: Int?
}

struct AlertItem: Decodable, Identifiable, Hashable {
    let key: String
    let fire: String
    let discovered: String?
    let distance: Double?
    let acres: Double?
    let contained: String?
    let windMph: Double?
    let windDir: String?
    let exposure: String?
    let risk: String?
    let direction: String?
    let at: String?
    let lat: Double?
    let lon: Double?
    let unread: Bool
    /// "alert" (a fire near home) or "message" (text sent by WildFireCheck from the admin panel)
    let type: String?
    let body: String?

    var id: String { key }
    var isMessage: Bool { type == "message" }

    var coordinate: CLLocationCoordinate2D? {
        guard let lat, let lon else { return nil }
        return CLLocationCoordinate2D(latitude: lat, longitude: lon)
    }
}

struct AlertsResponse: Decodable {
    let ok: Bool
    let unread: Int?
    let alerts: [AlertItem]?
    let message: String?
}

struct BadgeResponse: Decodable {
    let ok: Bool
    let unread: Int?
    let chatUnread: Int?
}

struct VerifyResponse: Decodable {
    let ok: Bool
    let token: String?
    let needsName: Bool?
    let message: String?
    let user: AppUser?
}

// MARK: - Community chat

struct ChatGroup: Decodable, Identifiable, Hashable {
    let slug: String
    let name: String
    let description: String?
    let place: String?
    let lat: Double
    let lon: Double
    let radius: Double
    let distance: Double?
    let inside: Bool?
    let members: Int?
    let messages: Int?
    let joined: Bool?
    let lastMessageAt: String?
    /// Unread messages (members only)
    let unread: Int?

    var id: String { slug }
}

/// Chat tab navigation: a group to open (from the list or a tapped notification)
enum ChatRoute: Hashable {
    case group(slug: String, name: String)
}

struct GroupsResponse: Decodable {
    let ok: Bool
    let groups: [ChatGroup]?
    let message: String?
}

struct GroupInfo: Decodable {
    let slug: String
    let name: String
    let description: String?
    let place: String?
    let lat: Double
    let lon: Double
    let radius: Double
    let members: Int?
}

struct Membership: Decodable {
    let joined: Bool
    let removed: Bool
    let isOwner: Bool
    /// Phone notifications for this group (members only)
    let notify: Bool?
}

struct GroupResponse: Decodable {
    let ok: Bool
    let group: GroupInfo?
    let me: Membership?
    let message: String?
}

struct ChatImage: Decodable, Hashable {
    /// "photo", "gif" (full = the animation) or "video" (full = the video, thumb = its preview picture); nil from older servers = photo
    let kind: String?
    let thumb: String
    let full: String
    let w: Int?
    let h: Int?
    /// Length of a voice message or video (seconds)
    let seconds: Int?

    var isVideo: Bool { kind == "video" }
    var isVoice: Bool { kind == "voice" }
    var isGif: Bool { kind == "gif" }
}

struct ChatMessage: Decodable, Identifiable, Hashable {
    let id: Int64
    let name: String
    let body: String
    let at: String?
    let mine: Bool
    let canDelete: Bool
    let image: ChatImage?
}

struct MessagesResponse: Decodable {
    let ok: Bool
    let messages: [ChatMessage]?
    let removed: [Int64]?
    /// Names of the other people typing in this group right now
    let typing: [String]?
    let message: String?
}

// MARK: - Formatting helpers

enum Dates {
    private static let iso = ISO8601DateFormatter()
    private static let pacific: DateFormatter = {
        let f = DateFormatter()
        f.locale = Locale(identifier: "en_US_POSIX")
        f.timeZone = TimeZone(identifier: "America/Los_Angeles")
        f.dateFormat = "yyyy-MM-dd'T'HH:mm:ss"
        return f
    }()

    /// Accepts "2026-10-21T18:04:00Z" (UTC) or "2026-10-21T11:04:00" (Pacific time, as the fire data is stored).
    static func parse(_ s: String?) -> Date? {
        guard let s, !s.isEmpty else { return nil }
        if s.hasSuffix("Z"), let d = iso.date(from: s) { return d }
        return pacific.date(from: String(s.prefix(19)))
    }

    static func relative(_ s: String?) -> String {
        guard let d = parse(s) else { return "" }
        let seconds = Date().timeIntervalSince(d)
        if seconds < 60 { return "just now" }
        if seconds < 3600 { return "\(Int(seconds / 60)) min ago" }
        if seconds < 86400 { return "\(Int(seconds / 3600)) h ago" }
        return d.formatted(.dateTime.month(.abbreviated).day().hour().minute())
    }

    static func short(_ s: String?) -> String {
        guard let d = parse(s) else { return "—" }
        return d.formatted(.dateTime.month(.abbreviated).day().hour().minute())
    }
}

enum Format {
    static func miles(_ d: Double?) -> String {
        guard let d else { return "" }
        return d < 10 ? String(format: "%.1f mi", d) : "\(Int(d.rounded())) mi"
    }
}
