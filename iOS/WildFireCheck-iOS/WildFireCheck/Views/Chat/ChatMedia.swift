import SwiftUI
import PhotosUI
import AVKit
import ImageIO
import UniformTypeIdentifiers

/// A photo, GIF or video picked for the chat, ready to upload.
struct PreparedMedia {
    let kind: String          // "photo", "gif" or "video"
    let fileURL: URL          // what gets uploaded (a temporary file)
    let mime: String
    let fileName: String
    let poster: Data?         // video preview (JPEG)
    let preview: UIImage?     // shown in the message box before sending
    let label: String         // "Video · 12.4 MB · 0:32"
}

/// Gets a picked item ready for the chat.
///  • Photos are shrunk to 1600 px and saved as a new JPEG (smaller upload, and the photo's GPS location is gone).
///  • GIFs are sent as they are so they keep moving (up to 10 MB).
///  • Videos are converted to MP4 (H.264, 720p, plays on every phone and browser) with location and other
///    metadata removed, up to 3 minutes; the server checks again.
enum MediaPrep {
    static let maxVideoBytes = 50 * 1024 * 1024
    static let maxGifBytes = 10 * 1024 * 1024
    static let maxVideoSeconds = 180.0

    struct PrepError: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    static func prepare(_ item: PhotosPickerItem) async throws -> PreparedMedia {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("chat-upload", isDirectory: true)
        try? FileManager.default.removeItem(at: dir)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)

        if item.supportedContentTypes.contains(where: { $0.conforms(to: .movie) }) {
            guard let movie = try await item.loadTransferable(type: PickedMovie.self) else { throw PrepError(message: "That video couldn't be opened.") }
            return try await prepareVideo(movie.url, dir: dir)
        }

        guard let data = try await item.loadTransferable(type: Data.self) else { throw PrepError(message: "That photo couldn't be opened.") }
        if data.starts(with: [0x47, 0x49, 0x46, 0x38]) { // "GIF8"
            guard data.count <= maxGifBytes else { throw PrepError(message: "That GIF is too large. Please choose one under 10 MB.") }
            let url = dir.appendingPathComponent("animation.gif")
            try data.write(to: url)
            return PreparedMedia(kind: "gif", fileURL: url, mime: "image/gif", fileName: "animation.gif", poster: nil,
                                 preview: UIImage(data: data), label: "GIF · " + size(data.count))
        }
        guard let image = UIImage(data: data) else { throw PrepError(message: "That photo couldn't be opened. Try another one.") }
        let small = resized(image, max: 1600)
        guard let jpeg = small.jpegData(compressionQuality: 0.82) else { throw PrepError(message: "That photo couldn't be prepared.") }
        let url = dir.appendingPathComponent("photo.jpg")
        try jpeg.write(to: url)
        return PreparedMedia(kind: "photo", fileURL: url, mime: "image/jpeg", fileName: "photo.jpg", poster: nil,
                             preview: resized(small, max: 480), label: "Photo · " + size(jpeg.count))
    }

    private static func prepareVideo(_ source: URL, dir: URL) async throws -> PreparedMedia {
        let asset = AVURLAsset(url: source)
        let seconds = (try? await asset.load(.duration).seconds) ?? 0
        if seconds > maxVideoSeconds + 0.5 { throw PrepError(message: "Videos can be up to 3 minutes long.") }

        // Convert to MP4 / H.264 (iPhones record HEVC .mov, which many Android phones and browsers can't play)
        let out = dir.appendingPathComponent("video.mp4")
        guard let export = AVAssetExportSession(asset: asset, presetName: AVAssetExportPreset1280x720) else {
            throw PrepError(message: "That video couldn't be prepared.")
        }
        export.outputURL = out
        export.outputFileType = .mp4
        export.shouldOptimizeForNetworkUse = true
        export.metadata = []                          // no location, camera or date info
        export.metadataItemFilter = .forSharing()
        await withCheckedContinuation { (done: CheckedContinuation<Void, Never>) in
            export.exportAsynchronously { done.resume() }
        }
        guard export.status == .completed else { throw PrepError(message: "That video couldn't be prepared. Try a shorter one.") }

        let bytes = (try? FileManager.default.attributesOfItem(atPath: out.path)[.size] as? Int) ?? 0
        if bytes > maxVideoBytes { throw PrepError(message: "That video is too large. Please choose one under about 1 minute.") }

        // Preview picture
        var poster: Data?
        var preview: UIImage?
        let gen = AVAssetImageGenerator(asset: AVURLAsset(url: out))
        gen.appliesPreferredTrackTransform = true
        gen.maximumSize = CGSize(width: 960, height: 960)
        if let frame = try? await gen.image(at: CMTime(seconds: min(0.5, seconds / 2), preferredTimescale: 600)).image {
            let ui = UIImage(cgImage: frame)
            poster = ui.jpegData(compressionQuality: 0.8)
            preview = resized(ui, max: 480)
        }
        try? FileManager.default.removeItem(at: source)
        return PreparedMedia(kind: "video", fileURL: out, mime: "video/mp4", fileName: "video.mp4", poster: poster, preview: preview,
                             label: "Video · " + size(bytes) + (seconds > 0 ? " · " + duration(seconds) : ""))
    }

    static func resized(_ image: UIImage, max side: CGFloat) -> UIImage {
        let w = image.size.width, h = image.size.height
        let scale = min(1, side / max(w, h))
        let target = CGSize(width: (w * scale).rounded(), height: (h * scale).rounded())
        let format = UIGraphicsImageRendererFormat.default()
        format.scale = 1
        format.opaque = true
        return UIGraphicsImageRenderer(size: target, format: format).image { _ in
            UIColor.white.setFill()
            UIRectFill(CGRect(origin: .zero, size: target))
            image.draw(in: CGRect(origin: .zero, size: target)) // also turns the photo the right way up
        }
    }

    private static func size(_ bytes: Int) -> String {
        bytes >= 1_048_576 ? String(format: "%.1f MB", Double(bytes) / 1_048_576) : "\(bytes / 1024) KB"
    }

    private static func duration(_ s: Double) -> String {
        let t = Int(s.rounded())
        return String(format: "%d:%02d", t / 60, t % 60)
    }
}

/// A video from the photo library, copied to a temporary file.
struct PickedMovie: Transferable {
    let url: URL

    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(contentType: .movie) { movie in
            SentTransferredFile(movie.url)
        } importing: { received in
            let copy = FileManager.default.temporaryDirectory.appendingPathComponent("picked-" + UUID().uuidString + "." + (received.file.pathExtension.isEmpty ? "mov" : received.file.pathExtension))
            try? FileManager.default.removeItem(at: copy)
            try FileManager.default.copyItem(at: received.file, to: copy)
            return PickedMovie(url: copy)
        }
    }
}

/// An animated GIF that plays (SwiftUI's AsyncImage only shows the first frame).
struct AnimatedGIFView: UIViewRepresentable {
    let url: URL

    func makeUIView(context: Context) -> UIImageView {
        let v = UIImageView()
        v.contentMode = .scaleAspectFill
        v.clipsToBounds = true
        v.setContentHuggingPriority(.defaultLow, for: .horizontal)
        v.setContentHuggingPriority(.defaultLow, for: .vertical)
        v.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        v.setContentCompressionResistancePriority(.defaultLow, for: .vertical)
        context.coordinator.load(url, into: v)
        return v
    }

    func updateUIView(_ uiView: UIImageView, context: Context) {
        if context.coordinator.loaded != url { context.coordinator.load(url, into: uiView) }
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    final class Coordinator {
        var loaded: URL?
        private static let cache = NSCache<NSURL, UIImage>()

        func load(_ url: URL, into view: UIImageView) {
            loaded = url
            if let hit = Self.cache.object(forKey: url as NSURL) { view.image = hit; return }
            Task {
                guard let (data, _) = try? await URLSession.shared.data(from: url), let image = Self.animated(data) else { return }
                Self.cache.setObject(image, forKey: url as NSURL)
                await MainActor.run { if self.loaded == url { view.image = image } }
            }
        }

        static func animated(_ data: Data) -> UIImage? {
            guard let src = CGImageSourceCreateWithData(data as CFData, nil) else { return nil }
            let count = CGImageSourceGetCount(src)
            if count <= 1 { return UIImage(data: data) }
            var frames: [UIImage] = []
            var total = 0.0
            for i in 0..<min(count, 300) {
                guard let cg = CGImageSourceCreateImageAtIndex(src, i, nil) else { continue }
                frames.append(UIImage(cgImage: cg))
                let props = CGImageSourceCopyPropertiesAtIndex(src, i, nil) as? [CFString: Any]
                let gif = props?[kCGImagePropertyGIFDictionary] as? [CFString: Any]
                let delay = (gif?[kCGImagePropertyGIFUnclampedDelayTime] as? Double) ?? (gif?[kCGImagePropertyGIFDelayTime] as? Double) ?? 0.1
                total += delay < 0.02 ? 0.1 : delay
            }
            return UIImage.animatedImage(with: frames, duration: total)
        }
    }
}

/// Full-screen video with the standard iOS controls.
struct VideoPlayerScreen: View {
    let url: URL
    @Environment(\.dismiss) private var dismiss
    @State private var player: AVPlayer?

    var body: some View {
        ZStack(alignment: .topTrailing) {
            Color.black.ignoresSafeArea()
            if let player {
                VideoPlayer(player: player).ignoresSafeArea()
            }
            Button { dismiss() } label: {
                Image(systemName: "xmark.circle.fill").font(.system(size: 30)).foregroundStyle(.white.opacity(0.9))
            }
            .padding()
            .accessibilityLabel("Close")
        }
        .onAppear {
            try? AVAudioSession.sharedInstance().setCategory(.playback) // sound even with the silent switch on
            let p = AVPlayer(url: url)
            player = p
            p.play()
        }
        .onDisappear { player?.pause() }
    }
}

// MARK: - Voice messages

/// Records a voice message: AAC sound in an .m4a file (about 0.5 MB a minute, plays everywhere). Up to 3 minutes.
@Observable
final class VoiceRecorder {
    static let maxSeconds: TimeInterval = 180
    private(set) var isRecording = false
    private var recorder: AVAudioRecorder?
    private var fileURL: URL?

    var elapsed: TimeInterval { recorder?.currentTime ?? 0 }

    struct MicError: LocalizedError {
        let message: String
        var errorDescription: String? { message }
    }

    @MainActor
    func start() async throws {
        cancel()
        let allowed = await AVAudioApplication.requestRecordPermission()
        guard allowed else {
            throw MicError(message: "Allow the microphone for WildFireCheck in Settings → Privacy & Security → Microphone to send voice messages.")
        }
        let session = AVAudioSession.sharedInstance()
        try session.setCategory(.playAndRecord, mode: .spokenAudio, options: [.defaultToSpeaker, .allowBluetooth])
        try session.setActive(true)

        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("chat-voice", isDirectory: true)
        try? FileManager.default.removeItem(at: dir)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let url = dir.appendingPathComponent("voice.m4a")
        let settings: [String: Any] = [
            AVFormatIDKey: Int(kAudioFormatMPEG4AAC),
            AVSampleRateKey: 44_100,
            AVNumberOfChannelsKey: 1,
            AVEncoderBitRateKey: 64_000,
            AVEncoderAudioQualityKey: AVAudioQuality.medium.rawValue,
        ]
        let r = try AVAudioRecorder(url: url, settings: settings)
        guard r.record(forDuration: Self.maxSeconds) else { throw MicError(message: "The microphone couldn't be started. Another app may be using it.") }
        recorder = r
        fileURL = url
        isRecording = true
    }

    /// Stops and returns the recording, or nil if it was too short.
    func stop() -> PreparedMedia? {
        guard let r = recorder, let url = fileURL else { return nil }
        let seconds = r.currentTime
        r.stop()
        recorder = nil
        isRecording = false
        try? AVAudioSession.sharedInstance().setCategory(.playback)
        // record(forDuration:) stops by itself at 3 minutes; currentTime is then 0, so read the file's length
        let length = seconds > 0 ? seconds : ((try? AVAudioPlayer(contentsOf: url))?.duration ?? 0)
        guard length >= 0.7 else { try? FileManager.default.removeItem(at: url); return nil }
        let t = Int(length.rounded())
        return PreparedMedia(kind: "voice", fileURL: url, mime: "audio/mp4", fileName: "voice.m4a", poster: nil, preview: nil,
                             label: String(format: "Voice message · %d:%02d", t / 60, t % 60))
    }

    var finishedByItself: Bool { recorder != nil && recorder?.isRecording == false }

    func cancel() {
        recorder?.stop()
        recorder?.deleteRecording()
        recorder = nil
        isRecording = false
        try? AVAudioSession.sharedInstance().setCategory(.playback)
    }
}

/// While recording: red dot, time, bin (throw away) and check mark (keep).
struct RecordingRow: View {
    let elapsed: TimeInterval
    var onCancel: () -> Void
    var onDone: () -> Void
    @State private var pulse = false

    var body: some View {
        let s = Int(elapsed)
        HStack(spacing: 10) {
            Circle().fill(.red).frame(width: 10, height: 10)
                .opacity(pulse ? 1 : 0.3)
                .animation(.easeInOut(duration: 0.7).repeatForever(autoreverses: true), value: pulse)
            Text(String(format: "Recording %d:%02d", s / 60, s % 60)).font(.body.weight(.semibold)).monospacedDigit()
            Spacer()
            if s >= 170 { Text("\(180 - s)s left").font(.caption).foregroundStyle(.red) }
            Button(action: onCancel) { Image(systemName: "trash").font(.system(size: 20)) }
                .accessibilityLabel("Throw away the recording")
            Button(action: onDone) { Image(systemName: "checkmark.circle.fill").font(.system(size: 30)) }
                .accessibilityLabel("Done recording")
        }
        .padding(.leading, 14).padding(.trailing, 6).padding(.vertical, 6)
        .background(Capsule().fill(Color(.secondarySystemBackground)))
        .onAppear { pulse = true }
    }
}

/// Only one voice message plays at a time.
@MainActor
enum NowPlaying {
    static var stop: (() -> Void)?
}

/// A voice message in the chat: play / pause, progress and length.
struct VoiceBubble: View {
    let url: URL
    let seconds: Int
    let mine: Bool
    @State private var player: AVPlayer?
    @State private var playing = false
    @State private var position: Double = 0
    @State private var length: Double = 0
    @State private var endObserver: NSObjectProtocol?
    private let tick = Timer.publish(every: 0.25, on: .main, in: .common).autoconnect()

    var body: some View {
        HStack(spacing: 10) {
            Button { toggle() } label: {
                Image(systemName: playing ? "pause.circle.fill" : "play.circle.fill").font(.system(size: 34)).foregroundStyle(Brand.ember)
            }
            .accessibilityLabel(playing ? "Pause" : "Play voice message")
            VStack(alignment: .leading, spacing: 4) {
                ProgressView(value: total > 0 ? min(position / total, 1) : 0).tint(Brand.ember)
                let shown = Int((playing || position > 0) ? position : total)
                Text(String(format: "🎤 %d:%02d", shown / 60, shown % 60)).font(.caption2).foregroundStyle(.secondary).monospacedDigit()
            }
        }
        .padding(.horizontal, 8).padding(.vertical, 6)
        .frame(width: 240)
        .background(RoundedRectangle(cornerRadius: 22).fill(mine ? Brand.emberSoft : Color(.systemBackground)))
        .onReceive(tick) { _ in
            guard playing, let p = player else { return }
            position = p.currentTime().seconds
            if let d = p.currentItem?.duration.seconds, d.isFinite, d > 0 { length = d }
        }
        .onDisappear {
            player?.pause()
            playing = false
            if let o = endObserver { NotificationCenter.default.removeObserver(o) }
        }
    }

    private var total: Double { length > 0 ? length : Double(seconds) }

    private func toggle() {
        if playing { player?.pause(); playing = false; return }
        NowPlaying.stop?()
        NowPlaying.stop = { player?.pause(); playing = false }
        try? AVAudioSession.sharedInstance().setCategory(.playback, mode: .spokenAudio)
        try? AVAudioSession.sharedInstance().setActive(true)
        if player == nil {
            let p = AVPlayer(url: url)
            endObserver = NotificationCenter.default.addObserver(forName: .AVPlayerItemDidPlayToEndTime, object: p.currentItem, queue: .main) { _ in
                playing = false
                position = 0
                p.seek(to: .zero)
            }
            player = p
        }
        player?.play()
        playing = true
    }
}
