import SwiftUI

/// Plug tab: switch a smart plug on for a number of minutes (default 15), or until you turn it off (2-hour safety check).
struct PlugView: View {
    @State private var plug = PlugController.shared
    @State private var showSetup = false
    @AppStorage("wfc.plug.minutes") private var savedMinutes = 15   // remembers the last time used
    @State private var minutesText = ""                              // what's typed in the box (updates on every key)
    @FocusState private var minutesFocused: Bool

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
                } else {
                    setupPrompt
                }
                Link(destination: URL(string: "https://www.wildfirecheck.com/smart-plug-guide.html")!) {
                    Label("How to use the Plug tab", systemImage: "questionmark.circle")
                        .font(.footnote.weight(.semibold))
                }
                .tint(Brand.ember)
                .padding(.top, 4)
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
        .onAppear { if minutesText.isEmpty { minutesText = String(savedMinutes) } }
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
            return "On until you turn it off · safety check by \(at)"
        }
        return "Turns off at \(at) · \(leftText) left"
    }

    // MARK: Buttons

    private var buttons: some View {
        VStack(spacing: 10) {
            timerCard
            bigButton("On till I turn off", icon: "power", tint: Brand.emberDark,
                      note: "After 2 hours you'll be asked to keep it on; no answer turns it off.") { await plug.turnOnHold() }
            bigButton("Turn off", icon: "power.circle", tint: Brand.night) { await plug.turnOff() }
        }
        .disabled(plug.busy)
        .toolbar {
            ToolbarItemGroup(placement: .keyboard) {
                Spacer()
                Button("Done") { minutesFocused = false }
            }
        }
    }

    /// "Turn on for [15] minutes" with − / + and the Turn on button.
    private var timerCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Turn on for").font(.subheadline.weight(.semibold)).foregroundStyle(.secondary)
            HStack(spacing: 10) {
                stepButton("minus", label: "5 minutes less") {
                    let m = minutes ?? 15
                    minutesText = String(max(PlugController.minMinutes, m % 5 == 0 ? m - 5 : m - m % 5))
                }
                TextField("15", text: $minutesText)
                    .keyboardType(.numberPad)
                    .onChange(of: minutesText) { _, v in
                        let digits = String(v.filter { $0.isASCII && $0.isNumber }.prefix(3))
                        if digits != v { minutesText = digits }
                    }
                    .focused($minutesFocused)
                    .multilineTextAlignment(.center)
                    .font(.system(size: 30, weight: .bold, design: .rounded))
                    .frame(width: 90, height: 54)
                    .background(RoundedRectangle(cornerRadius: 12).fill(Color(.secondarySystemBackground)))
                    .accessibilityLabel("Minutes")
                stepButton("plus", label: "5 minutes more") {
                    let m = minutes ?? 15
                    minutesText = String(min(PlugController.maxMinutes, m - m % 5 + 5))
                }
                Text("minutes").font(.headline).foregroundStyle(.secondary)
                Spacer(minLength: 0)
            }
            Text(minutesValid ? "1 to 120 minutes. The plug turns itself off when the time is up."
                              : "Enter between 1 and 120 minutes. For longer, use On till I turn off.")
                .font(.caption).foregroundStyle(minutesValid ? Color.secondary : Color.red)
            bigButton(minutesValid ? "Turn on for \(minutes ?? 0) min" : "Turn on", icon: "timer", tint: Brand.ember) {
                minutesFocused = false
                guard let m = minutes, minutesValid else { return }
                savedMinutes = m
                await plug.turnOn(minutes: m)
            }
        }
        .padding(14)
        .background(RoundedRectangle(cornerRadius: 18).fill(Color(.systemBackground)))
        .overlay(RoundedRectangle(cornerRadius: 18).stroke(Color(.separator), lineWidth: 0.5))
    }

    /// The number in the box, read fresh on every keystroke (nil while the box is empty).
    private var minutes: Int? { Int(minutesText) }
    private var minutesValid: Bool { (minutes ?? 0) >= PlugController.minMinutes && (minutes ?? 0) <= PlugController.maxMinutes }

    private func stepButton(_ icon: String, label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: icon).font(.title3.weight(.bold)).frame(width: 44, height: 44)
        }
        .buttonStyle(.bordered)
        .clipShape(Circle())
        .accessibilityLabel(label)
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
            Text("Turn on whatever is plugged in (for example your sprinkler pump) for as many minutes as you choose, or until you turn it off, from anywhere.")
                .multilineTextAlignment(.center)
                .foregroundStyle(.secondary)
            Button("Set up your plug") { showSetup = true }
                .buttonStyle(.borderedProminent)
        }
        .padding(.top, 40)
    }
}

/// Setup: the Shelly plug's details (home Wi-Fi and Shelly Cloud).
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
                    TextField("Name (e.g. Sprinkler pump)", text: $cfg.name)
                } header: {
                    Text("Shelly Plus Plug US")
                } footer: {
                    Text("The plug runs the timer itself, so it turns off on time even without internet.")
                }

                shellySections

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
