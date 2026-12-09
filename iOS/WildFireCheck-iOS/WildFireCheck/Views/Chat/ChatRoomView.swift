import SwiftUI
import CoreLocation
import PhotosUI

/// One neighborhood group: messages (checked every 4 seconds while open) and the message box.
struct ChatRoomView: View {
    @Environment(AppState.self) private var app
    let slug: String
    let title: String

    @State private var info: GroupResponse?
    @State private var messages: [ChatMessage] = []
    @State private var lastId: Int64 = 0
    @State private var draft = ""
    @State private var sending = false
    @State private var error: String?
    @State private var toast: String?
    @State private var fullImage: URL?
    @State private var playVideo: URL?
    @State private var pickedItem: PhotosPickerItem?
    @State private var attachment: PreparedMedia?
    @State private var preparing = false
    @State private var voice = VoiceRecorder()
    @State private var recordElapsed: TimeInterval = 0
    @State private var notify: Bool?
    @FocusState private var typing: Bool
    @State private var typingNames: [String] = []   // other people typing right now
    @State private var lastTypingSent = Date.distantPast

    var body: some View {
        VStack(spacing: 0) {
            if let on = notify { notifyRow(on); Divider() }
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(spacing: 10) {
                        if let d = info?.group?.description, !d.isEmpty {
                            Text(d).font(.footnote).foregroundStyle(.secondary)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.bottom, 4)
                        }
                        if messages.isEmpty {
                            Text(info == nil ? "Loading…" : "No messages yet. Say hello to your neighbors 👋")
                                .font(.subheadline).foregroundStyle(.secondary)
                                .padding(.top, 40)
                        }
                        ForEach(messages) { m in
                            MessageBubble(message: m, onImage: { fullImage = $0 }, onVideo: { playVideo = $0 })
                                .id(m.id)
                                .contextMenu { menu(for: m) }
                        }
                    }
                    .padding(12)
                }
                .scrollDismissesKeyboard(.interactively)
                .background(Color(.systemGroupedBackground))
                .onChange(of: messages.last?.id) { _, id in
                    if let id { withAnimation { proxy.scrollTo(id, anchor: .bottom) } }
                }
            }

            if !typingNames.isEmpty { TypingRow(names: typingNames) }
            Divider()
            composer
        }
        .navigationTitle(info?.group?.name ?? title)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                ShareLink(item: URL(string: "https://www.wildfirecheck.com/community/\(slug)")!) {
                    Image(systemName: "square.and.arrow.up")
                }
            }
        }
        .overlay(alignment: .top) {
            if let toast {
                Text(toast)
                    .font(.footnote.weight(.semibold))
                    .padding(.horizontal, 14).padding(.vertical, 8)
                    .background(Capsule().fill(Brand.night))
                    .foregroundStyle(.white)
                    .padding(.top, 8)
                    .transition(.move(edge: .top).combined(with: .opacity))
            }
        }
        .fullScreenCover(item: Binding(get: { playVideo.map(IdentifiedURL.init) }, set: { playVideo = $0?.url })) { item in
            VideoPlayerScreen(url: item.url)
        }
        .onChange(of: pickedItem) { _, item in
            guard let item else { return }
            Task {
                preparing = true
                defer { preparing = false; pickedItem = nil }
                do { attachment = try await MediaPrep.prepare(item); error = nil }
                catch { self.error = error.localizedDescription }
            }
        }
        .fullScreenCover(item: Binding(get: { fullImage.map(IdentifiedURL.init) }, set: { fullImage = $0?.url })) { item in
            PhotoViewer(url: item.url)
        }
        .task { await loadGroup() }
        .task {
            // Check for new messages every 4 seconds while this screen is open and the app is in front
            // (loading messages marks them read, so a phone in a pocket must not "read" them)
            while !Task.isCancelled {
                if app.appActive { await poll() }
                try? await Task.sleep(for: .seconds(typingNames.isEmpty ? 4 : 2)) // faster while someone is typing
            }
        }
        .onAppear { app.openChatSlug = slug }
        .onDisappear {
            voice.cancel()
            if app.openChatSlug == slug { app.openChatSlug = nil }
            Task { await app.refreshBadge() }
        }
    }

    // MARK: Notifications for this group (each person, each group)

    private func notifyRow(_ on: Bool) -> some View {
        HStack(spacing: 10) {
            Image(systemName: on ? "bell.fill" : "bell.slash.fill")
                .foregroundStyle(on ? Brand.ember : .secondary)
                .frame(width: 22)
            VStack(alignment: .leading, spacing: 1) {
                Text("Notifications").font(.subheadline.weight(.semibold))
                Text(on ? "On: we'll notify you about new messages" : "Off: no notifications from this group")
                    .font(.caption).foregroundStyle(.secondary)
            }
            Spacer()
            Toggle("Notifications for this group", isOn: Binding(get: { notify ?? true }, set: { v in Task { await setNotify(v) } }))
                .labelsHidden()
                .tint(Brand.ember)
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 6)
        .background(.bar)
    }

    private func setNotify(_ on: Bool) async {
        let old = notify
        notify = on
        do {
            show(try await API.setNotify(slug, on: on))
            if on { await app.enableNotifications() } // asks iPhone permission once, if needed
        } catch {
            notify = old
            self.error = error.localizedDescription
        }
    }

    // MARK: Message box / join / sign in

    @ViewBuilder
    private var composer: some View {
        VStack(spacing: 6) {
            if let error {
                Text(error).font(.caption).foregroundStyle(.red).frame(maxWidth: .infinity, alignment: .leading)
            }
            if !app.isSignedIn {
                HStack {
                    Text("Sign in to join the conversation.").font(.subheadline)
                    Spacer()
                    Button("Sign in") { app.showAccount = true }.buttonStyle(.borderedProminent)
                }
            } else if info?.me?.removed == true {
                Text("The organizer removed you from this group.").font(.subheadline).foregroundStyle(.secondary)
            } else if info?.me?.joined != true {
                HStack {
                    Text("Join to post updates. Groups are for neighbors in the area.").font(.subheadline)
                    Spacer()
                    Button("Join") { Task { await join() } }.buttonStyle(.borderedProminent)
                }
            } else {
                if preparing || attachment != nil { attachmentChip }
                if voice.isRecording {
                    RecordingRow(elapsed: recordElapsed, onCancel: { voice.cancel() }, onDone: { finishRecording() })
                        .task {
                            // Show the time; record(forDuration:) stops by itself at 3 minutes
                            while voice.isRecording {
                                recordElapsed = voice.elapsed
                                if voice.finishedByItself { finishRecording(); break }
                                try? await Task.sleep(for: .milliseconds(200))
                            }
                        }
                } else {
                HStack(alignment: .bottom, spacing: 8) {
                    PhotosPicker(selection: $pickedItem, matching: .any(of: [.images, .videos]), photoLibrary: .shared()) {
                        Image(systemName: "photo.badge.plus").font(.system(size: 22)).frame(width: 36, height: 36)
                    }
                    .disabled(sending || preparing)
                    .accessibilityLabel("Add a photo, GIF or video")
                    TextField(attachment == nil ? "Write an update…" : "Add a caption (optional)…", text: $draft, axis: .vertical)
                        .lineLimit(1...5)
                        .focused($typing)
                        .onChange(of: draft) { _, text in
                            // Let the others see "… is typing" (at most every 3 seconds)
                            guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
                                  Date().timeIntervalSince(lastTypingSent) > 3 else { return }
                            lastTypingSent = Date()
                            Task { await API.typing(slug) }
                        }
                        .padding(.horizontal, 12).padding(.vertical, 9)
                        .background(RoundedRectangle(cornerRadius: 18).fill(Color(.secondarySystemBackground)))
                    if draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && attachment == nil && !sending {
                        // Nothing to send yet: the microphone records a voice message
                        Button {
                            Task {
                                do { recordElapsed = 0; try await voice.start(); error = nil }
                                catch { self.error = error.localizedDescription }
                            }
                        } label: {
                            Image(systemName: "mic.circle.fill").font(.system(size: 34))
                        }
                        .disabled(preparing)
                        .accessibilityLabel("Record a voice message")
                    } else {
                    Button {
                        Task { await send() }
                    } label: {
                        if sending { ProgressView().frame(width: 36, height: 36) }
                        else {
                            Image(systemName: "arrow.up.circle.fill").font(.system(size: 34))
                        }
                    }
                    .disabled(sending || preparing || (draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && attachment == nil))
                    .accessibilityLabel("Send")
                    }
                }
                }
                if draft.count > 800 {
                    Text("\(1000 - draft.count) characters left").font(.caption2).foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .trailing)
                }
            }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 8)
        .background(.bar)
    }

    private func finishRecording() {
        if let v = voice.stop() { attachment = v; error = nil }
        else if !voice.isRecording { error = "That was too short. Hold on a moment longer before stopping." }
    }

    /// The picked photo / GIF / video above the message box
    private var attachmentChip: some View {
        HStack(spacing: 10) {
            if preparing || attachment == nil {
                ProgressView()
                Text("Preparing…").font(.footnote)
            } else if let a = attachment {
                ZStack {
                    RoundedRectangle(cornerRadius: 8).fill(Brand.night)
                    if let p = a.preview { Image(uiImage: p).resizable().scaledToFill() }
                    if a.kind == "video" { Image(systemName: "play.fill").foregroundStyle(.white) }
                    if a.kind == "voice" { Image(systemName: "mic.fill").foregroundStyle(.white) }
                }
                .frame(width: 48, height: 48)
                .clipShape(RoundedRectangle(cornerRadius: 8))
                Text(a.label + (sending && a.kind == "video" ? " · uploading…" : " · ready")).font(.footnote)
                Spacer(minLength: 0)
                Button { attachment = nil } label: { Image(systemName: "xmark.circle.fill").foregroundStyle(.secondary) }
                    .disabled(sending)
                    .accessibilityLabel("Remove")
            }
        }
        .padding(6)
        .background(RoundedRectangle(cornerRadius: 12).fill(Color(.secondarySystemBackground)))
        .padding(.bottom, 6)
    }

    @ViewBuilder
    private func menu(for m: ChatMessage) -> some View {
        Button {
            UIPasteboard.general.string = m.body
        } label: { Label("Copy", systemImage: "doc.on.doc") }
        if m.canDelete {
            Button(role: .destructive) {
                Task { await delete(m) }
            } label: { Label("Delete", systemImage: "trash") }
        }
        if !m.mine && app.isSignedIn {
            Button(role: .destructive) {
                Task { await report(m) }
            } label: { Label("Report", systemImage: "flag") }
        }
    }

    // MARK: Server calls

    private func loadGroup() async {
        do {
            let r = try await API.group(slug)
            if r.ok {
                info = r
                error = nil
                notify = r.me?.joined == true ? r.me?.notify : nil
            } else { error = r.message }
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func poll() async {
        guard let r = try? await API.messages(slug, after: lastId), r.ok else { return }
        typingNames = r.typing ?? []
        if let removed = r.removed, !removed.isEmpty {
            let gone = Set(removed)
            messages.removeAll { gone.contains($0.id) }
        }
        let new = (r.messages ?? []).filter { m in !messages.contains(where: { $0.id == m.id }) }
        if !new.isEmpty {
            messages.append(contentsOf: new)
            lastId = max(lastId, new.map(\.id).max() ?? 0)
        }
    }

    private func join() async {
        var c = app.chatPoint
        if c == nil, let s = app.subscription, let lat = s.lat, let lon = s.lon {
            c = CLLocationCoordinate2D(latitude: lat, longitude: lon)
        }
        guard let c else { error = "Enter your ZIP code or use your current location on the Chat tab first."; return }
        do {
            try await API.join(slug, lat: c.latitude, lon: c.longitude)
            error = nil
            await loadGroup()
            show("You joined the group.")
            await app.enableNotifications() // so new messages can notify this phone
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func send() async {
        let body = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !body.isEmpty || attachment != nil else { return }
        sending = true
        defer { sending = false }
        do {
            if let media = attachment { try await API.postMedia(slug, body: body, media: media) }
            else { try await API.postMessage(slug, body: body) }
            attachment = nil
            draft = ""
            lastTypingSent = .distantPast
            error = nil
            await poll()
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func delete(_ m: ChatMessage) async {
        do {
            try await API.deleteMessage(m.id)
            messages.removeAll { $0.id == m.id }
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func report(_ m: ChatMessage) async {
        do { show(try await API.report(m.id, reason: "Reported from the app")) } catch { self.error = error.localizedDescription }
    }

    private func show(_ text: String) {
        withAnimation { toast = text }
        Task {
            try? await Task.sleep(for: .seconds(2.5))
            withAnimation { toast = nil }
        }
    }
}

private struct IdentifiedURL: Identifiable {
    let url: URL
    var id: String { url.absoluteString }
}

struct MessageBubble: View {
    let message: ChatMessage
    var onImage: (URL) -> Void
    var onVideo: (URL) -> Void = { _ in }

    var body: some View {
        VStack(alignment: message.mine ? .trailing : .leading, spacing: 3) {
            HStack(spacing: 6) {
                Text(message.mine ? "You" : message.name).font(.caption.weight(.semibold))
                Text(Dates.relative(message.at)).font(.caption2).foregroundStyle(.secondary)
            }
            .padding(.horizontal, 4)

            if let img = message.image, img.isVoice, let full = API.absolute(img.full) {
                VoiceBubble(url: full, seconds: img.seconds ?? 0, mine: message.mine)
            } else if let img = message.image, let thumb = API.absolute(img.thumb) {
                Button {
                    guard let full = API.absolute(img.full) else { return }
                    if img.isVideo { onVideo(full) } else { onImage(full) }
                } label: {
                    ZStack {
                        if img.isGif, let full = API.absolute(img.full) {
                            AnimatedGIFView(url: full) // GIFs play right in the chat
                        } else {
                            AsyncImage(url: thumb) { phase in
                                switch phase {
                                case .success(let image): image.resizable().scaledToFill()
                                case .failure: Image(systemName: img.isVideo ? "video" : "photo").foregroundStyle(.secondary)
                                default: ProgressView()
                                }
                            }
                        }
                        if img.isVideo {
                            Circle().fill(Brand.ember.opacity(0.92)).frame(width: 52, height: 52)
                                .overlay(Image(systemName: "play.fill").font(.system(size: 22)).foregroundStyle(.white))
                        }
                        if img.isGif {
                            Text("GIF").font(.caption2.weight(.bold)).foregroundStyle(.white)
                                .padding(.horizontal, 6).padding(.vertical, 2)
                                .background(RoundedRectangle(cornerRadius: 6).fill(.black.opacity(0.55)))
                                .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomLeading)
                                .padding(8)
                        }
                    }
                    .frame(width: 220, height: imageHeight(img))
                    .clipShape(RoundedRectangle(cornerRadius: 14))
                }
                .accessibilityLabel((img.isVideo ? "Video" : img.isGif ? "GIF" : "Photo") + " from \(message.name)")
            }

            if !message.body.isEmpty {
                Text(message.body)
                    .font(isEmojiOnly ? .system(size: 40) : .body)
                    .textSelection(.enabled)
                    .padding(.horizontal, isEmojiOnly ? 2 : 12)
                    .padding(.vertical, isEmojiOnly ? 0 : 8)
                    .background(
                        Group {
                            if !isEmojiOnly {
                                RoundedRectangle(cornerRadius: 16)
                                    .fill(message.mine ? Brand.emberSoft : Color(.systemBackground))
                            }
                        }
                    )
            }
        }
        .frame(maxWidth: .infinity, alignment: message.mine ? .trailing : .leading)
        .padding(message.mine ? .leading : .trailing, 40)
    }

    private func imageHeight(_ img: ChatImage) -> CGFloat {
        guard let w = img.w, let h = img.h, w > 0, h > 0 else { return 165 }
        return min(300, max(120, 220 * CGFloat(h) / CGFloat(w)))
    }

    /// 1–3 emoji and nothing else → shown large, like in Messages
    private var isEmojiOnly: Bool {
        let t = message.body.trimmingCharacters(in: .whitespaces)
        guard !t.isEmpty, t.count <= 3 else { return false }
        return t.allSatisfy { ch in ch.unicodeScalars.contains { $0.properties.isEmojiPresentation } || (ch.unicodeScalars.first?.properties.isEmoji == true && ch.unicodeScalars.count > 1) }
    }
}

struct PhotoViewer: View {
    let url: URL
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        ZStack(alignment: .topTrailing) {
            Color.black.ignoresSafeArea()
            AsyncImage(url: url) { phase in
                switch phase {
                case .success(let image): image.resizable().scaledToFit()
                case .failure: Text("Couldn't load the photo.").foregroundStyle(.white)
                default: ProgressView().tint(.white)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            Button { dismiss() } label: {
                Image(systemName: "xmark.circle.fill").font(.system(size: 30)).foregroundStyle(.white.opacity(0.9))
            }
            .padding()
            .accessibilityLabel("Close")
        }
    }
}

/// "Ann is typing…", "Ann and Lee are typing…", "Ann and 3 others are typing…" above the message box
private struct TypingRow: View {
    let names: [String]
    @State private var pulse = false

    private var text: String {
        switch names.count {
        case 1: return "\(names[0]) is typing…"
        case 2: return "\(names[0]) and \(names[1]) are typing…"
        default: return "\(names[0]) and \(names.count - 1) others are typing…"
        }
    }

    var body: some View {
        HStack(spacing: 6) {
            Text("•••")
                .font(.caption.weight(.bold))
                .foregroundStyle(Brand.ember)
                .opacity(pulse ? 1 : 0.35)
                .animation(.easeInOut(duration: 0.6).repeatForever(autoreverses: true), value: pulse)
            Text(text).font(.caption).foregroundStyle(.secondary).lineLimit(1)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16).padding(.vertical, 4)
        .onAppear { pulse = true }
        .accessibilityElement(children: .combine)
        .accessibilityLabel(text)
    }
}
