import SwiftUI

/// The bell: fires the server matched to this person's home, newest first. Opening it clears the count.
struct AlertsView: View {
    @Environment(AppState.self) private var app
    @Environment(\.dismiss) private var dismiss
    @State private var alerts: [AlertItem] = []
    @State private var loading = true
    @State private var error: String?

    var body: some View {
        NavigationStack {
            Group {
                if !app.isSignedIn {
                    ContentUnavailableView {
                        Label("Get fire alerts", systemImage: "bell.badge")
                    } description: {
                        Text("Sign in and add your ZIP code. We'll notify you when a new fire is detected nearby.")
                    } actions: {
                        Button("Sign in") {
                            dismiss()
                            Task { @MainActor in try? await Task.sleep(for: .milliseconds(400)); app.showAccount = true }
                        }
                        .buttonStyle(.borderedProminent)
                    }
                } else if loading && alerts.isEmpty {
                    ProgressView("Loading alerts…")
                } else if alerts.isEmpty {
                    ContentUnavailableView {
                        Label("No alerts yet", systemImage: "checkmark.shield")
                    } description: {
                        Text(app.subscription == nil
                             ? "Add your ZIP code in your account to start receiving alerts."
                             : "We'll notify you here when a fire is detected within \(app.subscription?.miles ?? 10) miles of \(app.subscription?.placeText ?? "your area").")
                    } actions: {
                        if app.subscription == nil {
                            Button("Set up alerts") {
                                dismiss()
                                Task { @MainActor in try? await Task.sleep(for: .milliseconds(400)); app.showAccount = true }
                            }
                            .buttonStyle(.borderedProminent)
                        }
                    }
                } else {
                    List {
                        if let error {
                            Text(error).font(.footnote).foregroundStyle(.red)
                        }
                        ForEach(alerts) { alert in
                            if alert.isMessage {
                                MessageRow(alert: alert)
                            } else {
                                Button { app.open(alert) } label: { AlertRow(alert: alert) }
                                    .buttonStyle(.plain)
                            }
                        }
                        Text("Alerts are informational and based on public fire data, which can be delayed. Always follow official evacuation orders.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                    .listStyle(.plain)
                    .refreshable { await load() }
                }
            }
            .navigationTitle("Alerts")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
        }
        .task { await load() }
        // A notification arrived while the list is open → show it right away
        .onReceive(NotificationCenter.default.publisher(for: .wfcPushArrived)) { _ in
            Task { await load() }
        }
    }

    private func load() async {
        guard app.isSignedIn else { loading = false; return }
        loading = true
        defer { loading = false }
        do {
            let r = try await API.alerts()
            alerts = r.alerts ?? []
            error = r.ok ? nil : r.message
            // Seen them: clear the bell (unread dots stay visible until next time)
            await app.markAlertsRead()
        } catch {
            self.error = error.localizedDescription
        }
    }
}

/// A message sent by WildFireCheck (Admin → Overview → "Send a message to the app")
struct MessageRow: View {
    let alert: AlertItem

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            ZStack {
                Circle().fill(Brand.ember.opacity(0.15)).frame(width: 40, height: 40)
                Image(systemName: "megaphone.fill").foregroundStyle(Brand.ember)
            }
            VStack(alignment: .leading, spacing: 4) {
                HStack {
                    Text(alert.fire).font(.body.weight(alert.unread ? .bold : .semibold)).lineLimit(2)
                    Spacer()
                    if alert.unread {
                        Circle().fill(Color.red).frame(width: 9, height: 9).accessibilityLabel("New")
                    }
                }
                if let b = alert.body, !b.isEmpty {
                    Text(b).font(.subheadline).foregroundStyle(.secondary)
                }
                Text(Dates.relative(alert.at)).font(.caption).foregroundStyle(.secondary)
            }
        }
        .padding(.vertical, 6)
    }
}

struct AlertRow: View {
    let alert: AlertItem

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            ZStack {
                Circle().fill(riskColor.opacity(0.15)).frame(width: 40, height: 40)
                Image(systemName: "flame.fill").foregroundStyle(riskColor)
            }
            VStack(alignment: .leading, spacing: 4) {
                HStack {
                    Text(alert.fire).font(.body.weight(alert.unread ? .bold : .semibold)).lineLimit(2)
                    Spacer()
                    if alert.unread {
                        Circle().fill(Color.red).frame(width: 9, height: 9).accessibilityLabel("New")
                    }
                }
                Text(line).font(.subheadline).foregroundStyle(.secondary)
                HStack(spacing: 6) {
                    if let r = alert.risk, !r.isEmpty {
                        Text(r.uppercased())
                            .font(.system(size: 10, weight: .heavy))
                            .padding(.horizontal, 6).padding(.vertical, 2)
                            .background(Capsule().fill(riskColor.opacity(0.15)))
                            .foregroundStyle(riskColor)
                    }
                    Text(Dates.relative(alert.at)).font(.caption).foregroundStyle(.secondary)
                }
            }
        }
        .padding(.vertical, 6)
        .contentShape(Rectangle())
    }

    private var line: String {
        var parts: [String] = []
        if let d = alert.distance { parts.append("\(Format.miles(d))\(alert.direction.map { " \($0.lowercased())" } ?? "") of your home") }
        if let a = alert.acres { parts.append("\(Int(a.rounded())) acres") }
        if let c = alert.contained { parts.append("\(c.hasSuffix("%") ? c : c + "%") contained") }
        return parts.joined(separator: " · ")
    }

    private var riskColor: Color {
        switch (alert.risk ?? "").uppercased() {
        case "EXTREME", "HIGH": return .red
        case "MEDIUM": return Brand.warn
        case "": return Brand.ember
        default: return Brand.safe
        }
    }
}
