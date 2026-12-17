import SwiftUI

/// Four tabs (Map, Wildfires, Chat, Plug) with the account button and the alert bell on top of each.
struct RootView: View {
    @Environment(AppState.self) private var app

    var body: some View {
        @Bindable var app = app
        TabView(selection: $app.tab) {
            NavigationStack { FireMapView() }
                .tabItem { Label("Map", systemImage: "map.fill") }
                .tag(AppTab.map)

            NavigationStack { FireListView() }
                .tabItem { Label("Wildfires", systemImage: "flame.fill") }
                .badge(app.fires.filter(\.isNew).count)
                .tag(AppTab.list)

            NavigationStack(path: $app.chatPath) { ChatHomeView() }
                .tabItem { Label("Chat", systemImage: "bubble.left.and.bubble.right.fill") }
                .badge(app.chatUnread)
                .tag(AppTab.chat)

            NavigationStack { PlugView() }
                .tabItem { Label("Plug", systemImage: "powerplug.fill") }
                .tag(AppTab.plug)
        }
        .sheet(isPresented: $app.showAlerts) {
            AlertsView().environment(app)
        }
        .sheet(isPresented: $app.showAccount) {
            AccountView().environment(app)
        }
    }
}

/// Where we're looking + radius + ZIP search (shown above the map and the list).
struct LocationBar: View {
    @Environment(AppState.self) private var app
    @State private var searching = false
    @State private var zip = ""
    @FocusState private var zipFocused: Bool

    private let radii: [Double] = [5, 10, 25, 50, 100]

    var body: some View {
        VStack(spacing: 8) {
            HStack(spacing: 10) {
                Button {
                    Task { await app.useMyLocation() }
                } label: {
                    Image(systemName: "location.fill")
                        .foregroundStyle(Brand.ember)
                }
                .accessibilityLabel("Use my location")

                VStack(alignment: .leading, spacing: 0) {
                    Text(app.centerLabel)
                        .font(.subheadline.weight(.semibold))
                        .lineLimit(1)
                    if let updated = app.lastUpdated {
                        Text("Updated \(updated.formatted(date: .omitted, time: .shortened))")
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                    }
                }
                Spacer(minLength: 4)

                Menu {
                    ForEach(radii, id: \.self) { r in
                        Button {
                            app.radius = r
                            Task { await app.refreshFires() }
                        } label: {
                            if app.radius == r { Label("\(Int(r)) miles", systemImage: "checkmark") } else { Text("\(Int(r)) miles") }
                        }
                    }
                } label: {
                    Text("\(Int(app.radius)) mi")
                        .font(.subheadline.weight(.semibold))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 5)
                        .background(Capsule().fill(Brand.emberSoft))
                        .foregroundStyle(Brand.emberDark)
                }
                .accessibilityLabel("Search radius \(Int(app.radius)) miles")

                Button {
                    withAnimation { searching.toggle() }
                    zipFocused = searching
                } label: {
                    Image(systemName: searching ? "xmark" : "magnifyingglass")
                }
                .accessibilityLabel(searching ? "Close search" : "Search by ZIP code")
            }

            if searching {
                HStack {
                    TextField("ZIP code", text: $zip)
                        .keyboardType(.numberPad)
                        .textContentType(.postalCode)
                        .focused($zipFocused)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 9)
                        .background(RoundedRectangle(cornerRadius: 10).fill(Color(.secondarySystemBackground)))
                    Button("Check") {
                        Task {
                            if await app.useZip(zip) {
                                withAnimation { searching = false }
                                zipFocused = false
                            }
                        }
                    }
                    .buttonStyle(.borderedProminent)
                    .disabled(zip.filter(\.isNumber).count != 5)
                }
                .transition(.move(edge: .top).combined(with: .opacity))
            }
        }
        .padding(12)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16))
    }
}
