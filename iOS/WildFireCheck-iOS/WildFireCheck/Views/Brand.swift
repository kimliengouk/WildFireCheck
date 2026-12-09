import SwiftUI

/// WildFireCheck colors (same as the website).
enum Brand {
    static let ember = Color(red: 0.933, green: 0.353, blue: 0.169)      // #EE5A2B
    static let emberDark = Color(red: 0.831, green: 0.275, blue: 0.102)  // #D4461A
    static let emberSoft = Color(red: 0.992, green: 0.941, blue: 0.918)  // #FDF0EA
    static let night = Color(red: 0.086, green: 0.094, blue: 0.106)      // #16181B
    static let safe = Color(red: 0.114, green: 0.478, blue: 0.298)       // #1D7A4C
    static let warn = Color(red: 0.706, green: 0.373, blue: 0.024)       // #B45F06
}

/// The bell in the top bar with the number of unread alerts.
struct BellButton: View {
    @Environment(AppState.self) private var app

    var body: some View {
        Button {
            app.showAlerts = true
        } label: {
            Image(systemName: app.unread > 0 ? "bell.badge.fill" : "bell")
                .symbolRenderingMode(.hierarchical)
                .font(.system(size: 18, weight: .semibold))
                .overlay(alignment: .topTrailing) {
                    if app.unread > 0 {
                        Text(app.unread > 99 ? "99+" : "\(app.unread)")
                            .font(.system(size: 11, weight: .bold))
                            .foregroundStyle(.white)
                            .padding(.horizontal, 5)
                            .frame(minWidth: 18, minHeight: 18)
                            .background(Capsule().fill(Color.red))
                            .offset(x: 10, y: -8)
                            .accessibilityHidden(true)
                    }
                }
        }
        .accessibilityLabel(app.unread > 0 ? "Alerts, \(app.unread) unread" : "Alerts")
    }
}

/// Account button (top left)
struct AccountButton: View {
    @Environment(AppState.self) private var app

    var body: some View {
        Button {
            app.showAccount = true
        } label: {
            Image(systemName: app.isSignedIn ? "person.crop.circle.fill" : "person.crop.circle")
                .font(.system(size: 19))
        }
        .accessibilityLabel(app.isSignedIn ? "Account and alerts" : "Sign in")
    }
}

/// Standard top bar used by all three tabs.
struct TopBar: ViewModifier {
    func body(content: Content) -> some View {
        content.toolbar {
            ToolbarItem(placement: .topBarLeading) { AccountButton() }
            ToolbarItem(placement: .topBarTrailing) { BellButton() }
        }
    }
}

extension View {
    func wfcTopBar() -> some View { modifier(TopBar()) }
}

/// Small rounded stat box (acres / contained / wind)
struct StatBox: View {
    let label: String
    let value: String

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(label.uppercased())
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(.secondary)
            Text(value)
                .font(.system(size: 14, weight: .semibold))
                .lineLimit(1)
                .minimumScaleFactor(0.8)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .background(RoundedRectangle(cornerRadius: 10).fill(Color(.secondarySystemBackground)))
    }
}

/// Marker shown on the map for each fire.
struct FireMarker: View {
    let isNew: Bool
    let selected: Bool

    var body: some View {
        ZStack {
            Circle()
                .fill(isNew ? Color.red : Brand.ember)
                .frame(width: selected ? 38 : 30, height: selected ? 38 : 30)
                .shadow(color: .black.opacity(0.3), radius: 3, y: 1)
            Image(systemName: "flame.fill")
                .font(.system(size: selected ? 18 : 14, weight: .bold))
                .foregroundStyle(.white)
        }
        .overlay(Circle().stroke(.white, lineWidth: 2).frame(width: selected ? 38 : 30, height: selected ? 38 : 30))
        .animation(.spring(duration: 0.25), value: selected)
    }
}
