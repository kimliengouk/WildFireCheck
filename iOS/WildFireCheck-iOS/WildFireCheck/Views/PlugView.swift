import SwiftUI

/// Plug tab: switch a smart plug on for 15 or 30 minutes, or until you turn it off (2-hour safety check).
struct PlugView: View {
    @State private var plug = PlugController.shared
    @State private var showSetup = false

    var body: some View {
        ScrollView {
            VStack(spacing: 16) {
                if plug.isConfigured {
                    statusCard
                    buttons
                    if let m = plug.message { Text(m).font(.footnote).foregroundStyle(.secondary) }
                    if let e = plug.error {
                        Label(e, systemImage: "exclamationmark.triangle.fill")
                            .font(.footnote)
                            .foregroundStyle(Brand.warn)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                    if plug.config.kind == .alexa {
                        Text("Alexa doesn't tell other apps whether the plug is on, so this shows the last button you pressed.")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                } else {
                    setupPrompt
                }
            }
            .padding(16)
        }
        .navigationTitle(plug.config.name.isEmpty ? "Smart plug" : plug.config.name)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button { showSetup = true } label: { Image(systemName: "gearshape") }
                    .accessibilityLabel("Plug setup")
            }
        }
        .refreshable { await plug.refresh() }
        .task { await plug.refresh() }
        .sheet(isPresented: $showSetup) { PlugSetupView() }
    }

    // MARK: Status

    private var statusCard: some View {
        TimelineView(.periodic(from: .now, by: 1)) { ctx in
            let on = plug.isOn == true
            HStack(spacing: 14) {
                Image(systemName: "powerplug.fill")
                    .font(.system(size: 30))
                    .foregroundStyle(on ? .white : .secondary)
                    .frame(width: 60, height: 60)
                    .background(Circle().fill(on ? Brand.safe : Color(.secondarySystemBackground)))
                VStack(alignment: .leading, spacing: 3) {
                    Text(plug.isOn == nil ? "Checking…" : on ? "On" : "Off")
                        .font(.title2.weight(.bold))
                    Text(detail(now: ctx.date))
                        .font(.subheadline)
                        .foregroundStyle(.secondary)
                    if let via = plug.via {
                        Text("Connected via \(via)").font(.caption).foregroundStyle(.secondary)
                    }
                }
                Spacer()
                if plug.busy { ProgressView() }
            }
            .padding(16)
            .background(RoundedRectangle(cornerRadius: 18).fill(Color(.systemBackground)))
            .overlay(RoundedRectangle(cornerRadius: 18).stroke(Color(.separator), lineWidth: 0.5))
            .accessibilityElement(children: .combine)
        }
    }

    private func detail(now: Date) -> String {
        guard plug.isOn == true else { return plug.isOn == nil ? "Pull down to refresh" : "Choose how long to turn it on." }
        guard let end = plug.endsAt else { return "On until you turn it off." }
        let left = max(0, end.timeIntervalSince(now))
        let mins = Int(left) / 60, secs = Int(left) % 60
        let leftText = mins >= 60 ? "\(mins / 60) h \(mins % 60) min" : String(format: "%d:%02d", mins, secs)
        let at = end.formatted(date: .omitted, time: .shortened)
        if plug.mode == .hold {
            return plug.config.kind == .shelly
                ? "On until you turn it off · safety check by \(at)"
                : "On until you turn it off · Alexa turns it off at \(at)"
        }
        return "Turns off at \(at) · \(leftText) left"
    }

    // MARK: Buttons

    private var buttons: some View {
        VStack(spacing: 10) {
            HStack(spacing: 10) {
                bigButton("On 15 min", icon: "timer", tint: Brand.ember) { await plug.turnOn(minutes: 15) }
                bigButton("On 30 min", icon: "timer", tint: Brand.ember) { await plug.turnOn(minutes: 30) }
            }
            bigButton("On till I turn off", icon: "power", tint: Brand.emberDark,
                      note: "After 2 hours you'll be asked to keep it on; no answer turns it off.") { await plug.turnOnHold() }
            bigButton("Turn off", icon: "power.circle", tint: Brand.night) { await plug.turnOff() }
        }
        .disabled(plug.busy)
    }

    private func bigButton(_ title: String, icon: String, tint: Color, note: String? = nil, action: @escaping () async -> Void) -> some View {
        Button {
            Task { await action() }
        } label: {
            VStack(spacing: 4) {
                Label(title, systemImage: icon).font(.headline)
                if let note { Text(note).font(.caption).opacity(0.85).multilineTextAlignment(.center) }
            }
            .frame(maxWidth: .infinity, minHeight: note == nil ? 56 : 70)
            .padding(.horizontal, 8)
        }
        .buttonStyle(.borderedProminent)
        .tint(tint)
        .clipShape(RoundedRectangle(cornerRadius: 14))
    }

    private var setupPrompt: some View {
        VStack(spacing: 14) {
            Image(systemName: "powerplug").font(.system(size: 44)).foregroundStyle(Brand.ember)
            Text("Control a smart plug").font(.title3.weight(.bold))
            Text("Turn on whatever is plugged in (for example your sprinkler pump) for 15 minutes, 30 minutes, or until you turn it off, from anywhere.")
                .multilineTextAlignment(.center)
                .foregroundStyle(.secondary)
            Button("Set up your plug") { showSetup = true }
                .buttonStyle(.borderedProminent)
        }
        .padding(.top, 40)
    }
}

/// Setup: choose Shelly or Amazon (Alexa) and enter the details.
struct PlugSetupView: View {
    @Environment(\.dismiss) private var dismiss
    @State private var plug = PlugController.shared
    @State private var cfg = PlugController.shared.config
    @State private var key = PlugController.shared.authKey
    @State private var testing = false
    @State private var testResult: String?

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Picker("Plug", selection: $cfg.kind) {
                        ForEach(PlugKind.allCases) { Text($0.title).tag($0) }
                    }
                    TextField("Name (e.g. Sprinkler pump)", text: $cfg.name)
                } footer: {
                    Text("Shelly is recommended: the app switches it directly and the plug runs the timer itself, so it turns off on time even without internet.")
                }

                if cfg.kind == .shelly { shellySections } else { alexaSections }

                if cfg.kind == .shelly {
                    Section {
                        Button {
                            Task { await test() }
                        } label: {
                            HStack { Text("Test connection"); Spacer(); if testing { ProgressView() } }
                        }
                        .disabled(testing)
                        if let r = testResult { Text(r).font(.footnote) }
                    }
                }
            }
            .navigationTitle("Plug setup")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save") { save(); dismiss(); Task { await plug.refresh() } }
                }
            }
        }
    }

    @ViewBuilder private var shellySections: some View {
        Section {
            TextField("IP address, e.g. 192.168.1.50", text: $cfg.shellyIP)
                .keyboardType(.numbersAndPunctuation)
                .textInputAutocapitalization(.never)
                .autocorrectionDisabled()
        } header: {
            Text("At home (Wi-Fi)")
        } footer: {
            Text("Shelly app → your plug → Settings → Device information → IP address. Tip: reserve this address for the plug in your router so it doesn't change.")
        }
        Section {
            TextField("Device ID", text: $cfg.shellyDeviceId)
                .textInputAutocapitalization(.never).autocorrectionDisabled()
            TextField("Server, e.g. shelly-123-us.shelly.cloud", text: $cfg.shellyServer)
                .keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
            SecureField("Authorization cloud key", text: $key)
                .textInputAutocapitalization(.never).autocorrectionDisabled()
            Picker("Connect", selection: $cfg.connection) {
                ForEach(PlugConnection.allCases) { Text($0.title).tag($0) }
            }
        } header: {
            Text("Away from home (Shelly Cloud)")
        } footer: {
            Text("Shelly app → User settings → Authorization cloud key: copy the key and the server. Device ID: your plug → Settings → Device information. The key is stored only on this phone, in the Keychain. Anyone with it can switch your Shelly devices, so don't share it.")
        }
    }

    @ViewBuilder private var alexaSections: some View {
        Section {
            VStack(alignment: .leading, spacing: 8) {
                Text("Amazon doesn't let other apps switch its plug directly, so the buttons start Alexa routines through the free **URL Routine Trigger** skill.")
                Text("1. Go to **virtualsmarthome.xyz/url_routine_trigger**, sign in with your Amazon account and create 4 triggers: *Plug 15 min*, *Plug 30 min*, *Plug on*, *Plug off*.")
                Text("2. In the Alexa app, enable the **URL Routine Trigger** skill. The triggers appear as doorbells.")
                Text("3. Make 4 routines, each started by one of those doorbells:")
                Text("• Plug 15 min → plug On → Wait 15 minutes → plug Off\n• Plug 30 min → plug On → Wait 30 minutes → plug Off\n• Plug on → plug On → Wait 2 hours → plug Off (safety limit)\n• Plug off → plug Off")
                    .font(.footnote)
                Text("4. Copy each trigger's link from the website into the fields below.")
            }
            .font(.footnote)
        } header: {
            Text("How it works")
        }
        Section {
            TextField("On 15 min link", text: $cfg.alexa15).keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
            TextField("On 30 min link", text: $cfg.alexa30).keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
            TextField("On till I turn off link", text: $cfg.alexaOn).keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
            TextField("Turn off link", text: $cfg.alexaOff).keyboardType(.URL).textInputAutocapitalization(.never).autocorrectionDisabled()
        } header: {
            Text("Routine links")
        } footer: {
            Text("Anyone with these links can start the routines, so keep them private. With Alexa the app can't see whether the plug is on. For that, and for the 'Keep on' button after 2 hours, use a Shelly plug.")
        }
    }

    private func save() {
        plug.authKey = key   // before update(), so the cloud settings count as complete
        plug.update(cfg)
    }

    private func test() async {
        testing = true; testResult = nil
        save()
        await plug.refresh()
        if let e = plug.error { testResult = "⚠️ " + e }
        else if let on = plug.isOn { testResult = "✅ Connected via \(plug.via ?? "?"). The plug is \(on ? "on" : "off")." }
        testing = false
    }
}
