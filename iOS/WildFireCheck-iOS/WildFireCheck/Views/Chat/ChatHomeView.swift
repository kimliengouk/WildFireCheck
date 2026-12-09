import SwiftUI

/// Neighborhood chat groups (same groups as wildfirecheck.com/community).
/// Find groups by ZIP code or "Use my current location", open one to join, or start a new group for the area.
struct ChatHomeView: View {
    @Environment(AppState.self) private var app
    @State private var groups: [ChatGroup] = []
    @State private var loading = false
    @State private var error: String?
    @State private var loadedFor: String?
    @State private var zip = ""
    @State private var locating = false
    @State private var creating = false
    @FocusState private var zipFocused: Bool

    var body: some View {
        List {
            Section {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Neighborhood chat").font(.headline)
                    Text("Share fire updates, road closures and check on each other. Not for emergencies: call 911.")
                        .font(.footnote).foregroundStyle(.secondary)
                }
                .padding(.vertical, 4)
            }

            // Where to look: ZIP code or current location
            Section {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Groups near").font(.caption).foregroundStyle(.secondary)
                    Text(app.chatPoint == nil ? "Choose your area" : app.chatPlace).font(.body.weight(.semibold)).lineLimit(1)
                }
                HStack {
                    TextField("ZIP code", text: $zip)
                        .keyboardType(.numberPad)
                        .textContentType(.postalCode)
                        .focused($zipFocused)
                        .onChange(of: zip) { _, v in
                            let d = String(v.filter(\.isNumber).prefix(5))
                            if d != v { zip = d }
                        }
                    Button("Find") { Task { await findZip() } }
                        .buttonStyle(.borderedProminent)
                        .disabled(zip.count != 5)
                }
                Button {
                    Task {
                        locating = true
                        error = await app.chatUseMyLocation()
                        if error == nil { zip = "" }
                        locating = false
                    }
                } label: {
                    HStack {
                        if locating { ProgressView() } else { Image(systemName: "location.fill") }
                        Text(locating ? "Finding your location…" : "Use my current location")
                    }
                }
                .disabled(locating)
            }

            Section {
                Button {
                    startGroup()
                } label: {
                    Label(app.isSignedIn ? "Start a group for this area" : "Sign in to start a group", systemImage: "plus.bubble.fill")
                        .font(.body.weight(.semibold))
                }
            }

            if let error {
                Section { Text(error).foregroundStyle(.red).font(.footnote) }
            }

            if groups.isEmpty && !loading {
                Section {
                    Text(app.chatPoint == nil ? "Enter your ZIP code or use your current location to find groups near you."
                                              : "No neighborhood group near \(app.chatPlace) yet. Start one and invite your neighbors.")
                        .font(.subheadline)
                        .padding(.vertical, 4)
                }
            } else if !groups.isEmpty {
                Section {
                    ForEach(groups) { g in
                        NavigationLink(value: ChatRoute.group(slug: g.slug, name: g.name)) { GroupRow(group: g) }
                    }
                } header: {
                    Text("Groups near \(app.chatPlace)")
                } footer: {
                    Text("Tap a group to read it and join.")
                }
            }
        }
        .overlay { if loading && groups.isEmpty { ProgressView() } }
        .refreshable { await load(force: true) }
        .navigationDestination(for: ChatRoute.self) { route in
            switch route {
            case let .group(slug, name): ChatRoomView(slug: slug, title: name)
            }
        }
        .navigationTitle("Chat")
        .navigationBarTitleDisplayMode(.inline)
        .wfcTopBar()
        .toolbar {
            ToolbarItemGroup(placement: .keyboard) {
                Spacer()
                Button("Find") { Task { await findZip() } }.disabled(zip.count != 5)
            }
        }
        .task(id: centerKey) { await load(force: false) }
        .onChange(of: app.isSignedIn) { _, _ in Task { await load(force: true) } }
        // Back from a group: refresh the "new" counts
        .onAppear { if loadedFor != nil { Task { await load(force: true) } } }
        .sheet(isPresented: $creating) {
            if let c = app.chatPoint {
                CreateGroupSheet(place: app.chatPlace) { name, desc, place, radius in
                    let slug = try await API.createGroup(name: name, description: desc, place: place,
                                                         lat: c.latitude, lon: c.longitude, radius: radius)
                    creating = false
                    app.chatPath.append(.group(slug: slug, name: name)) // open the new group
                    await load(force: true)
                }
            }
        }
    }

    private var centerKey: String {
        guard let c = app.chatPoint else { return "none" }
        return String(format: "%.3f,%.3f", c.latitude, c.longitude)
    }

    private func findZip() async {
        zipFocused = false
        error = await app.chatUseZip(zip)
    }

    private func startGroup() {
        if !app.isSignedIn { app.showAccount = true; return } // sign in first, then tap again
        guard app.chatPoint != nil else { error = "Enter your ZIP code or use your current location first."; return }
        creating = true
    }

    private func load(force: Bool) async {
        guard let c = app.chatPoint else { return }
        if !force, loadedFor == centerKey { return }
        loading = true
        defer { loading = false }
        do {
            groups = try await API.groups(lat: c.latitude, lon: c.longitude)
            error = nil
            loadedFor = centerKey
        } catch {
            self.error = error.localizedDescription
        }
    }
}

/// Name, description, area label and size (0.5–10 miles around the chosen point) for a new group.
private struct CreateGroupSheet: View {
    let place: String
    let onCreate: @MainActor (String, String, String, Double) async throws -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var desc = ""
    @State private var area = ""
    @State private var radius = 2.0
    @State private var busy = false
    @State private var error: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    TextField("Group name (e.g. Oak Street Neighbors)", text: $name)
                        .onChange(of: name) { _, v in if v.count > 60 { name = String(v.prefix(60)) } }
                    TextField("Description (optional)", text: $desc, axis: .vertical)
                        .lineLimit(2...4)
                        .onChange(of: desc) { _, v in if v.count > 300 { desc = String(v.prefix(300)) } }
                    TextField("Area name", text: $area)
                        .onChange(of: area) { _, v in if v.count > 80 { area = String(v.prefix(80)) } }
                }
                Section {
                    VStack(alignment: .leading) {
                        Text("Neighbors within \(Self.mi(radius)) can join").font(.subheadline.weight(.semibold))
                        Slider(value: $radius, in: 0.5...10, step: 0.5)
                    }
                } footer: {
                    Text("Centered on the area you searched. Posts are visible to anyone viewing the group. Not for emergencies: call 911.")
                }
                if let error {
                    Section { Text(error).foregroundStyle(.red).font(.footnote) }
                }
            }
            .navigationTitle("Start a group")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() }.disabled(busy) }
                ToolbarItem(placement: .confirmationAction) {
                    if busy { ProgressView() }
                    else {
                        Button("Create") { Task { await create() } }
                            .disabled(name.trimmingCharacters(in: .whitespaces).count < 3)
                    }
                }
            }
            .onAppear { if area.isEmpty { area = String(place.prefix(80)) } }
            .interactiveDismissDisabled(busy)
        }
        .presentationDetents([.medium, .large])
    }

    private func create() async {
        busy = true
        defer { busy = false }
        do {
            try await onCreate(name.trimmingCharacters(in: .whitespaces), desc.trimmingCharacters(in: .whitespacesAndNewlines),
                               area.trimmingCharacters(in: .whitespaces), radius)
        } catch {
            self.error = error.localizedDescription
        }
    }

    private static func mi(_ r: Double) -> String {
        r.truncatingRemainder(dividingBy: 1) == 0 ? "\(Int(r)) mi" : String(format: "%.1f mi", r)
    }
}

struct GroupRow: View {
    let group: ChatGroup

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text(group.name).font(.body.weight(.semibold)).lineLimit(1)
                Spacer()
                if let n = group.unread, n > 0 {
                    PillTag(text: n > 99 ? "99+ new" : "\(n) new", color: .red)
                }
                if group.joined == true {
                    PillTag(text: "Joined", color: Brand.ember)
                } else if group.inside == true {
                    PillTag(text: "Your area", color: Brand.safe)
                } else if let d = group.distance {
                    PillTag(text: Format.miles(d) + " away", color: .secondary)
                }
            }
            if let desc = group.description, !desc.isEmpty {
                Text(desc).font(.footnote).foregroundStyle(.secondary).lineLimit(2)
            }
            HStack(spacing: 10) {
                if let p = group.place, !p.isEmpty { Label(p, systemImage: "mappin").lineLimit(1) }
                Label("\(group.members ?? 0)", systemImage: "person.2")
                if let last = group.lastMessageAt { Label(Dates.relative(last), systemImage: "clock") }
            }
            .font(.caption)
            .foregroundStyle(.secondary)
        }
        .padding(.vertical, 4)
    }
}

struct PillTag: View {
    let text: String
    let color: Color

    var body: some View {
        Text(text)
            .font(.system(size: 11, weight: .bold))
            .padding(.horizontal, 8).padding(.vertical, 3)
            .background(Capsule().fill(color.opacity(0.14)))
            .foregroundStyle(color)
    }
}
