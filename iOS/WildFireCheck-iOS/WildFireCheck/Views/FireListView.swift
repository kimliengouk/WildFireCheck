import SwiftUI

/// Closest reported fires, nearest first. Tap one to see it on the map.
struct FireListView: View {
    @Environment(AppState.self) private var app

    var body: some View {
        List {
            Section {
                LocationBar()
                    .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))
                    .listRowBackground(Color.clear)
                SummaryCard()
                    .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))
                    .listRowBackground(Color.clear)
            }

            if !app.fires.isEmpty {
                Section("Closest reported fires") {
                    ForEach(app.fires) { fire in
                        Button {
                            app.show(fire)
                        } label: {
                            FireRow(fire: fire)
                        }
                        .buttonStyle(.plain)
                    }
                }
            }

            Section {
                Text("Informational only. Always follow official evacuation orders, and call 911 in an emergency.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
        .listStyle(.insetGrouped)
        .refreshable { await app.refreshFires() }
        .overlay {
            if app.fires.isEmpty && !app.firesLoading && app.center != nil && app.firesError == nil {
                ContentUnavailableView("No fires nearby",
                                       systemImage: "checkmark.shield",
                                       description: Text("Nothing reported within \(Int(app.radius)) miles. Pull down to check again."))
                    .padding(.top, 220)
                    .allowsHitTesting(false)
            }
        }
        .navigationTitle("Wildfires")
        .navigationBarTitleDisplayMode(.inline)
        .wfcTopBar()
    }
}

struct FireRow: View {
    let fire: Fire

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .firstTextBaseline) {
                Image(systemName: "flame.fill")
                    .foregroundStyle(fire.isNew ? Color.red : Brand.ember)
                Text(fire.name)
                    .font(.body.weight(.semibold))
                    .lineLimit(2)
                if fire.isNew {
                    Text("NEW")
                        .font(.system(size: 10, weight: .heavy))
                        .foregroundStyle(.white)
                        .padding(.horizontal, 6).padding(.vertical, 2)
                        .background(Capsule().fill(Color.red))
                }
                Spacer()
                Text(fire.distanceText)
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.secondary)
            }
            if let d = fire.discovered {
                Text("Discovered \(Dates.short(d))\(fire.zip.map { " · ZIP \($0)" } ?? "")")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            HStack(spacing: 6) {
                StatBox(label: "Acres", value: fire.acresText)
                StatBox(label: "Contained", value: fire.containedText)
                StatBox(label: "Wind", value: fire.windText)
            }
        }
        .padding(.vertical, 4)
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
        .accessibilityHint("Shows this fire on the map")
    }
}
