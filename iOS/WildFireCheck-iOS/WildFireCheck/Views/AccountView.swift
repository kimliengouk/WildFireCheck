import SwiftUI
import CoreLocation

/// Sign in (email code, same as the website chat), alert sign-up (ZIP code + radius, or current location), notifications, sign out.
struct AccountView: View {
    @Environment(AppState.self) private var app
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL

    var body: some View {
        NavigationStack {
            Group {
                if app.isSignedIn {
                    SignedInForm()
                } else {
                    SignInForm()
                }
            }
            .navigationTitle(app.isSignedIn ? "Account" : "Sign in")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } }
            }
        }
    }
}

// MARK: - Sign in with an emailed code

struct SignInForm: View {
    @Environment(AppState.self) private var app
    @State private var step = 0          // 0 = email, 1 = code, 2 = display name
    @State private var email = ""
    @State private var code = ""
    @State private var name = ""
    @State private var busy = false
    @State private var message: String?
    @State private var isError = false

    var body: some View {
        Form {
            Section {
                VStack(alignment: .leading, spacing: 6) {
                    Image(systemName: "flame.fill").font(.largeTitle).foregroundStyle(Brand.ember)
                    Text("WildFireCheck").font(.title2.bold())
                    Text("Sign in to get fire alerts for your home and to chat with neighbors. No password: we email you a 6-digit code.")
                        .font(.subheadline).foregroundStyle(.secondary)
                }
                .padding(.vertical, 6)
            }

            Section {
                TextField("Email address", text: $email)
                    .keyboardType(.emailAddress)
                    .textContentType(.emailAddress)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .disabled(step > 0)
                if step >= 1 {
                    TextField("6-digit code", text: $code)
                        .keyboardType(.numberPad)
                        .textContentType(.oneTimeCode)
                        .font(.title3.monospacedDigit())
                }
                if step == 2 {
                    TextField("Display name (shown in chat)", text: $name)
                        .textContentType(.nickname)
                }
            } footer: {
                if let message {
                    Text(message).foregroundStyle(isError ? .red : .secondary)
                }
            }

            Section {
                Button {
                    Task { await next() }
                } label: {
                    HStack {
                        Spacer()
                        if busy { ProgressView() } else { Text(step == 0 ? "Email me a code" : "Sign in").bold() }
                        Spacer()
                    }
                }
                .disabled(busy || !canContinue)

                if step > 0 {
                    Button("Use a different email") {
                        step = 0; code = ""; name = ""; message = nil
                    }
                    .font(.footnote)
                }
            }

            Section {
                Link("Privacy policy", destination: URL(string: "https://www.wildfirecheck.com/privacy-policy.html")!)
                Link("Community rules", destination: URL(string: "https://www.wildfirecheck.com/community-guidelines.html")!)
            } footer: {
                Text("By signing in you agree to the community rules and privacy policy.")
            }
        }
    }

    private var canContinue: Bool {
        switch step {
        case 0: return email.contains("@") && email.contains(".")
        case 1: return code.filter(\.isNumber).count == 6
        default: return name.trimmingCharacters(in: .whitespaces).count >= 2
        }
    }

    private func next() async {
        busy = true
        defer { busy = false }
        do {
            if step == 0 {
                message = try await API.requestCode(email: email.trimmingCharacters(in: .whitespaces))
                isError = false
                step = 1
                return
            }
            let r = try await API.verifyCode(email: email.trimmingCharacters(in: .whitespaces),
                                              code: code.filter(\.isNumber),
                                              name: step == 2 ? name : nil)
            if r.ok, let token = r.token {
                await app.signedIn(token: token)
                message = nil
            } else if r.needsName == true {
                step = 2
                isError = false
                message = r.message ?? "Choose a display name for the chat."
            } else {
                isError = true
                message = r.message ?? "That code isn't right."
            }
        } catch {
            isError = true
            message = error.localizedDescription
        }
    }
}

// MARK: - Signed in: fire alerts for a ZIP code + radius (or the current location)

struct SignedInForm: View {
    @Environment(AppState.self) private var app
    @State private var zip = ""
    @State private var radius = 5
    @State private var gps: CLLocationCoordinate2D?   // exact point from "Use my current location"
    @State private var gpsZip: String?
    @State private var locating = false
    @State private var emailToo = true
    @State private var editing = false
    @State private var busy = false
    @State private var message: String?
    @State private var isError = false
    @State private var notificationsOn = true
    @State private var confirmOff = false

    private let radii = [5, 10, 25, 50]

    var body: some View {
        Form {
            Section("Signed in") {
                LabeledContent("Name", value: app.user?.name ?? "—")
                LabeledContent("Email", value: app.user?.email ?? "—")
            }

            Section {
                if let sub = app.subscription, !editing {
                    VStack(alignment: .leading, spacing: 4) {
                        Label("Alerts are on", systemImage: "checkmark.shield.fill")
                            .foregroundStyle(Brand.safe).font(.headline)
                        Text("Within \(sub.miles) miles of \(sub.placeText)").font(.subheadline)
                        Text("We'll notify you when a new fire is detected in that area.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                    Toggle("Also send alerts by email", isOn: Binding(
                        get: { sub.emailAlerts ?? true },
                        set: { v in Task { await setEmail(v, sub: sub) } }
                    ))
                    Button("Change ZIP code or radius") {
                        zip = sub.zip5 ?? ""
                        radius = sub.miles
                        emailToo = sub.emailAlerts ?? true
                        gps = nil; gpsZip = nil; message = nil
                        editing = true
                    }
                    Button("Turn off alerts", role: .destructive) { confirmOff = true }
                } else {
                    TextField("ZIP code", text: $zip)
                        .keyboardType(.numberPad)
                        .textContentType(.postalCode)
                        .onChange(of: zip) { _, v in
                            let digits = String(v.filter(\.isNumber).prefix(5))
                            if digits != v { zip = digits }
                            // Typed another ZIP: use that ZIP's centre instead of the current location
                            if let g = gpsZip, digits != g { gps = nil; gpsZip = nil; message = nil }
                        }
                    Button {
                        Task { await useCurrentLocation() }
                    } label: {
                        Label(locating ? "Finding your location…" : "Use my current location", systemImage: "location.fill")
                    }
                    .disabled(locating)
                    Picker("Alert radius", selection: $radius) {
                        ForEach(radii, id: \.self) { r in Text("\(r) mi").tag(r) }
                    }
                    .pickerStyle(.segmented)
                    Toggle("Also send alerts by email", isOn: $emailToo)
                    Button {
                        Task { await save() }
                    } label: {
                        HStack { Spacer(); if busy { ProgressView() } else { Text(app.subscription == nil ? "Turn on fire alerts" : "Save").bold() }; Spacer() }
                    }
                    .disabled(busy || zip.count != 5)
                    if editing {
                        Button("Cancel") { editing = false; message = nil }
                    }
                }
            } header: {
                Text("Fire alerts")
            } footer: {
                if let message { Text(message).foregroundStyle(isError ? .red : .secondary) }
                else { Text("No street address needed. Your ZIP code or location is only used to measure the distance to fires, and it's never shown to anyone.") }
            }

            if app.subscription != nil && !notificationsOn {
                Section {
                    Button("Turn on notifications") {
                        Task {
                            await app.enableNotifications()
                            notificationsOn = await app.notificationsAllowed()
                            if !notificationsOn, let url = URL(string: UIApplication.openSettingsURLString) { await UIApplication.shared.open(url) }
                        }
                    }
                } footer: {
                    Text("Notifications are off for WildFireCheck, so alerts can't pop up on this phone.")
                }
            }

            Section {
                Link("WildFireCheck website", destination: URL(string: "https://www.wildfirecheck.com")!)
                Link("DIY wildfire protection guide", destination: URL(string: "https://www.wildfirecheck.com/diy-wildfire-protection-system-complete-guide")!)
                Link("Privacy policy", destination: URL(string: "https://www.wildfirecheck.com/privacy-policy.html")!)
            }

            Section {
                Button("Sign out", role: .destructive) { Task { await app.signOut() } }
            }
        }
        .task { notificationsOn = await app.notificationsAllowed() }
        .confirmationDialog("Turn off fire alerts?", isPresented: $confirmOff, titleVisibility: .visible) {
            Button("Turn off alerts", role: .destructive) {
                Task {
                    do { message = try await API.unsubscribe(); isError = false } catch { message = error.localizedDescription; isError = true }
                    await app.refreshMe()
                }
            }
        } message: {
            Text("You'll stop getting notifications and emails about fires in your alert area.")
        }
    }

    private func useCurrentLocation() async {
        locating = true
        defer { locating = false }
        guard let c = await LocationService.shared.currentLocation() else {
            isError = true
            message = "Couldn't get your location. Allow location for WildFireCheck in Settings, or type your ZIP code."
            return
        }
        guard let z = await LocationService.shared.zip(at: c) else {
            isError = true
            message = "We found your location but not its ZIP code. Please type your ZIP code."
            return
        }
        gps = c
        gpsZip = z
        zip = z
        isError = false
        message = "Using your current location (ZIP \(z)). Alerts are measured from this spot."
    }

    private func save() async {
        busy = true
        defer { busy = false }
        do {
            message = try await API.subscribe(zip: zip, radius: radius, emailAlerts: emailToo, gps: gps)
            isError = false
            editing = false
            await finish()
        } catch {
            isError = true
            message = error.localizedDescription
        }
    }

    /// Only the "also by email" switch changed: keep the saved place exactly as it is.
    private func setEmail(_ on: Bool, sub: Subscription) async {
        busy = true
        defer { busy = false }
        let point: CLLocationCoordinate2D? = (sub.lat != nil && sub.lon != nil) ? CLLocationCoordinate2D(latitude: sub.lat!, longitude: sub.lon!) : nil
        do {
            if sub.source == nil || sub.source == "address", let a = sub.address, let p = point {
                message = try await API.subscribe(zip: sub.zip5, radius: sub.miles, emailAlerts: on, address: a, addressPoint: p)
            } else if sub.source == "gps", let p = point {
                message = try await API.subscribe(zip: sub.zip5, radius: sub.miles, emailAlerts: on, gps: p)
            } else {
                message = try await API.subscribe(zip: sub.zip5, radius: sub.miles, emailAlerts: on)
            }
            isError = false
            await finish()
        } catch {
            isError = true
            message = error.localizedDescription
        }
    }

    private func finish() async {
        await app.refreshMe()
        await app.enableNotifications()
        notificationsOn = await app.notificationsAllowed()
    }
}
