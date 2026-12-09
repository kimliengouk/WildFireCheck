import SwiftUI
import MapKit

/// Live map: fires around the chosen area, the search radius, and a card for the tapped fire.
struct FireMapView: View {
    @Environment(AppState.self) private var app
    @State private var position: MapCameraPosition = .automatic
    @State private var visibleCenter: CLLocationCoordinate2D?

    var body: some View {
        Map(position: $position) {
            if let c = app.center {
                MapCircle(center: c, radius: app.radius * 1609.34)
                    .foregroundStyle(Brand.ember.opacity(0.06))
                    .stroke(Brand.ember.opacity(0.55), lineWidth: 1.5)
            }
            UserAnnotation()
            ForEach(app.fires) { fire in
                Annotation(fire.name, coordinate: fire.coordinate, anchor: .center) {
                    FireMarker(isNew: fire.isNew, selected: app.selectedFire?.id == fire.id)
                        .onTapGesture {
                            withAnimation { app.selectedFire = fire }
                        }
                        .accessibilityLabel("\(fire.name), \(fire.distanceText) away")
                        .accessibilityAddTraits(.isButton)
                }
                .annotationTitles(.hidden)
            }
        }
        .mapStyle(.standard(pointsOfInterest: .excludingAll))
        .mapControls {
            MapUserLocationButton()
            MapCompass()
            MapScaleView()
        }
        .onMapCameraChange(frequency: .onEnd) { context in
            visibleCenter = context.region.center
        }
        .safeAreaInset(edge: .top) {
            VStack(spacing: 8) {
                LocationBar()
                if showSearchHere, let v = visibleCenter {
                    Button {
                        Task { await app.searchHere(v) }
                    } label: {
                        Label("Search this area", systemImage: "arrow.clockwise")
                            .font(.subheadline.weight(.semibold))
                    }
                    .buttonStyle(.borderedProminent)
                    .clipShape(Capsule())
                }
            }
            .padding(.horizontal, 12)
            .padding(.top, 4)
        }
        .safeAreaInset(edge: .bottom) {
            bottomCard
                .padding(.horizontal, 12)
                .padding(.bottom, 8)
        }
        .navigationTitle("Live map")
        .navigationBarTitleDisplayMode(.inline)
        .wfcTopBar()
        .onChange(of: app.mapFocusID) { _, _ in moveCamera() }
        .onAppear { moveCamera() }
    }

    /// The map was dragged well away from the searched area
    private var showSearchHere: Bool {
        guard let v = visibleCenter, let c = app.center else { return false }
        let moved = CLLocation(latitude: v.latitude, longitude: v.longitude)
            .distance(from: CLLocation(latitude: c.latitude, longitude: c.longitude)) / 1609.34
        return moved > max(2, app.radius * 0.4)
    }

    private func moveCamera() {
        guard let target = app.mapFocus ?? app.center else { return }
        let isArea = app.center.map { $0.latitude == target.latitude && $0.longitude == target.longitude } ?? false
        let meters = isArea ? max(8_000, app.radius * 1609.34 * 2.3) : 12_000
        withAnimation(.easeInOut(duration: 0.6)) {
            position = .region(MKCoordinateRegion(center: target, latitudinalMeters: meters, longitudinalMeters: meters))
        }
    }

    @ViewBuilder
    private var bottomCard: some View {
        if let fire = app.selectedFire {
            FireCard(fire: fire, onClose: { withAnimation { app.selectedFire = nil } })
                .transition(.move(edge: .bottom).combined(with: .opacity))
        } else {
            SummaryCard()
        }
    }
}

/// "3 fires within 25 mi" / "No fires within 25 mi"
struct SummaryCard: View {
    @Environment(AppState.self) private var app

    var body: some View {
        HStack(spacing: 12) {
            ZStack {
                Circle().fill(color.opacity(0.15)).frame(width: 40, height: 40)
                if app.firesLoading {
                    ProgressView()
                } else {
                    Image(systemName: icon).foregroundStyle(color).font(.system(size: 18, weight: .bold))
                }
            }
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(.headline).foregroundStyle(color)
                Text(subtitle).font(.footnote).foregroundStyle(.secondary).lineLimit(2)
            }
            Spacer(minLength: 0)
            if !app.fires.isEmpty {
                Button("List") { app.tab = .list }
                    .font(.subheadline.weight(.semibold))
            }
        }
        .padding(12)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16))
    }

    private var newCount: Int { app.fires.filter(\.isNew).count }

    private var color: Color {
        if app.firesError != nil && app.fires.isEmpty { return Brand.warn }
        if newCount > 0 { return .red }
        return app.fires.isEmpty ? Brand.safe : Brand.warn
    }

    private var icon: String {
        if newCount > 0 { return "flame.fill" }
        return app.fires.isEmpty ? "checkmark.shield.fill" : "exclamationmark.triangle.fill"
    }

    private var title: String {
        if app.center == nil { return "Where are you?" }
        if newCount > 0 { return "\(newCount) new fire\(newCount == 1 ? "" : "s") within \(Int(app.radius)) mi" }
        if app.fires.isEmpty { return app.firesError == nil ? "No fires within \(Int(app.radius)) mi" : "Couldn't check fires" }
        return "\(app.fires.count) fire\(app.fires.count == 1 ? "" : "s") within \(Int(app.radius)) mi"
    }

    private var subtitle: String {
        if let e = app.firesError { return e }
        if app.center == nil { return "Allow location or search a ZIP code." }
        if newCount > 0 { return "Reported in the last 24 hours. Check local emergency alerts." }
        return app.fires.isEmpty ? "Nothing reported near \(app.centerLabel)." : "Tap a flame on the map for details."
    }
}

/// Details for one fire (map card and list row)
struct FireCard: View {
    let fire: Fire
    var onClose: (() -> Void)?

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(alignment: .top) {
                Circle().fill(fire.isNew ? Color.red : Brand.ember).frame(width: 10, height: 10).padding(.top, 6)
                VStack(alignment: .leading, spacing: 2) {
                    Text(fire.name).font(.headline).lineLimit(2)
                    Text(meta).font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Text(fire.distanceText)
                    .font(.caption.weight(.bold))
                    .padding(.horizontal, 8).padding(.vertical, 4)
                    .background(Capsule().fill(Color(.secondarySystemBackground)))
                if let onClose {
                    Button(action: onClose) {
                        Image(systemName: "xmark.circle.fill").font(.title3).foregroundStyle(.secondary)
                    }
                    .accessibilityLabel("Close")
                }
            }
            HStack(spacing: 6) {
                StatBox(label: "Acres", value: fire.acresText)
                StatBox(label: "Contained", value: fire.containedText)
                StatBox(label: "Wind", value: fire.windText)
            }
            if fire.isNew {
                Label("New in the last 24 hours", systemImage: "exclamationmark.triangle.fill")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.red)
            }
        }
        .padding(14)
        .background(.regularMaterial, in: RoundedRectangle(cornerRadius: 16))
    }

    private var meta: String {
        var parts: [String] = []
        if let d = fire.discovered { parts.append("Discovered \(Dates.short(d))") }
        if let z = fire.zip { parts.append("ZIP \(z)") }
        if let s = fire.status { parts.append(s) }
        return parts.joined(separator: " · ")
    }
}
