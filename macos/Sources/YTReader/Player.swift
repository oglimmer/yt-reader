import AVKit
import SwiftUI

/// Plays a video file of the user above the report. Uses the video types that macOS itself can play.
@MainActor
final class Player: ObservableObject {
    enum Kind { case video, soundOnly, failed }

    let videoId: String
    let file: String
    let av: AVPlayer
    @Published private(set) var kind: Kind
    private var status: NSKeyValueObservation?

    init(videoId: String, file: String) {
        (self.videoId, self.file) = (videoId, file)
        kind = LocalVideo.isSound(file) ? .soundOnly : .video
        let item = AVPlayerItem(url: URL(fileURLWithPath: file))
        av = AVPlayer(playerItem: item)
        status = item.observe(\.status) { [weak self] item, _ in
            guard item.status == .failed else { return }
            Task { @MainActor in self?.kind = .failed }
        }
        Task { [weak self] in
            guard let tracks = try? await item.asset.loadTracks(withMediaType: .video) else { return }
            if tracks.isEmpty, self?.kind == .video { self?.kind = .soundOnly }
        }
    }

    var notice: String? {
        switch kind {
        case .video: return nil
        case .soundOnly:
            return LocalVideo.isSound(file) ? nil : "macOS can only play the sound of this video here."
        case .failed: return "macOS cannot play this type of video here."
        }
    }

    func play(from seconds: Int) {
        av.seek(to: CMTime(seconds: Double(seconds), preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
        av.play()
    }

    /// Lets go of the file, so the user can move or delete it.
    func stop() {
        av.pause()
        av.replaceCurrentItem(with: nil)
    }

    func openOutside() {
        av.pause()
        // Only known video types: a copied report must not be able to start a program.
        if LocalVideo.isSupported(file) { NSWorkspace.shared.open(URL(fileURLWithPath: file)) }
    }
}

struct PlayerPane: View {
    @EnvironmentObject var store: Store
    @ObservedObject var player: Player
    @AppStorage("playerHeight") private var height = 320.0
    @State private var dragStart: Double?

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                Text((player.file as NSString).lastPathComponent).lineLimit(1).truncationMode(.middle)
                if let notice = player.notice { Text(notice).foregroundStyle(.secondary).lineLimit(2) }
                Spacer()
                Button { player.openOutside() } label: { Label("Open in the default player", systemImage: "arrow.up.forward.square") }
                    .help("Open in the default player")
                Button { store.closePlayer() } label: { Label("Close the player", systemImage: "xmark") }
                    .help("Close the player")
            }
            .labelStyle(.iconOnly)
            .buttonStyle(.borderless)
            .font(.callout)
            .padding(.horizontal, 12)
            .padding(.vertical, 6)

            if player.kind != .failed {
                PlayerScreen(player: player.av)
                    // In a low window the player gets smaller, so the report stays on screen.
                    .frame(minHeight: player.kind == .video ? 160 : 60, maxHeight: player.kind == .video ? height : 60)
            }
            if player.kind == .video { handle } else { Divider() }
        }
    }

    /// Drag it to change the height of the player.
    private var handle: some View {
        Capsule().fill(.tertiary).frame(width: 36, height: 4)
            .frame(maxWidth: .infinity, minHeight: 10)
            .contentShape(Rectangle())
            .onHover { $0 ? NSCursor.resizeUpDown.push() : NSCursor.pop() }
            .gesture(DragGesture(minimumDistance: 1, coordinateSpace: .global)
                .onChanged { g in
                    let start = dragStart ?? height
                    dragStart = start
                    height = min(max(start + g.translation.height, 160), 900)
                }
                .onEnded { _ in dragStart = nil })
            .accessibilityHidden(true)
    }
}

private struct PlayerScreen: NSViewRepresentable {
    let player: AVPlayer

    func makeNSView(context: Context) -> KeyPlayerView {
        let v = KeyPlayerView()
        v.controlsStyle = .inline
        v.player = player
        return v
    }

    func updateNSView(_ v: KeyPlayerView, context: Context) {
        if v.player !== player { v.player = player }
    }

    static func dismantleNSView(_ v: KeyPlayerView, coordinator: ()) { v.player = nil }
}

/// Space: play or pause. Arrow keys: 5 seconds back or forward.
private final class KeyPlayerView: AVPlayerView {
    override var acceptsFirstResponder: Bool { true }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.window?.makeFirstResponder(self)
        }
    }

    override func keyDown(with event: NSEvent) {
        guard let player, event.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty else {
            return super.keyDown(with: event)
        }
        switch event.keyCode {
        case 49: player.rate == 0 ? player.play() : player.pause()
        case 123: skip(-5)
        case 124: skip(5)
        default: super.keyDown(with: event)
        }
    }

    private func skip(_ seconds: Double) {
        guard let player else { return }
        let now = player.currentTime().seconds
        guard now.isFinite else { return }
        player.seek(to: CMTime(seconds: max(0, now + seconds), preferredTimescale: 600), toleranceBefore: .zero, toleranceAfter: .zero)
    }
}
