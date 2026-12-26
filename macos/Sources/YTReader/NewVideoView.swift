import AppKit
import SwiftUI
import UniformTypeIdentifiers

extension Color {
    /// The orange of the front film frame in the app icon.
    static let iconOrange = Color(red: 0.96, green: 0.56, blue: 0.31)
}

/// The start page: paste a link, check the settings, make the summary.
struct NewVideoView: View {
    @EnvironmentObject var store: Store
    @State private var clipboardLink: String?
    /// Tools that are not on this Mac.
    @State private var missing: [String] = []
    @FocusState private var fieldFocused: Bool

    private var trimmed: String { store.draftLink.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 24)

            Image(nsImage: NSApp.applicationIconImage)
                .resizable()
                .frame(width: 88, height: 88)
                .accessibilityHidden(true)

            Text("Read a video")
                .font(.system(size: 30, weight: .bold))
                .padding(.top, 18)
            Text("Paste a YouTube link or drop a video file here. You get chapters with pictures and timestamps, a short summary and a long summary.")
                .font(.title3)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .padding(.top, 6)

            linkField
                .padding(.top, 28)

            clipboardHint
                .frame(height: 30)
                .padding(.top, 6)

            settingsLine
                .padding(.top, 10)

            Button(action: make) {
                Text("Make summary")
                    .font(.title3.weight(.semibold))
                    .padding(.horizontal, 18)
                    .padding(.vertical, 4)
            }
            .buttonStyle(.borderedProminent)
            .tint(.iconOrange)
            .controlSize(.large)
            .keyboardShortcut(.defaultAction)
            .disabled(trimmed.isEmpty || store.isBusy)
            .padding(.top, 24)

            if store.isBusy {
                Text("Another video is in progress. You can start this one when it is done.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .padding(.top, 10)
            }

            toolsHint

            Spacer(minLength: 24)
        }
        .frame(maxWidth: 560)
        .padding(.horizontal, 32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear {
            readClipboard()
            findMissingTools()
            fieldFocused = true
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            readClipboard()
            findMissingTools()
        }
    }

    private var linkField: some View {
        HStack(spacing: 10) {
            Image(systemName: "link")
                .font(.title3)
                .foregroundStyle(.secondary)
            TextField("YouTube link or video file", text: $store.draftLink)
                .textFieldStyle(.plain)
                .font(.title3)
                .focused($fieldFocused)
                .onSubmit(make)
            if !store.draftLink.isEmpty {
                Button { store.draftLink = "" } label: {
                    Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary)
                }
                .buttonStyle(.plain)
                .help("Clear")
            }
            Button(action: chooseFile) {
                Label("Choose a video file", systemImage: "folder").foregroundStyle(.secondary)
            }
            .labelStyle(.iconOnly)
            .buttonStyle(.plain)
            .help("Choose a video file")
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 12)
        .background(Color(nsColor: .textBackgroundColor), in: RoundedRectangle(cornerRadius: 12))
        .overlay(
            RoundedRectangle(cornerRadius: 12)
                .strokeBorder(fieldFocused ? Color.iconOrange : Color(nsColor: .separatorColor),
                              lineWidth: fieldFocused ? 2 : 1)
        )
        .animation(.easeOut(duration: 0.12), value: fieldFocused)
    }

    @ViewBuilder private var clipboardHint: some View {
        if let clip = clipboardLink, trimmed != clip {
            Button {
                store.draftLink = clip
                fieldFocused = true
            } label: {
                Label("Use the copied link: \(shortened(clip))", systemImage: "doc.on.clipboard")
                    .font(.callout)
            }
            .buttonStyle(.link)
        } else {
            Color.clear
        }
    }

    /// The generation settings, written as one sentence with two menus.
    private var settingsLine: some View {
        HStack(spacing: 6) {
            Text("Write in")
            Picker("Language", selection: $store.lang) {
                ForEach(Lang.allCases) { Text($0.name).tag($0) }
            }
            .labelsHidden()
            .frame(width: 110)
            Text("with")
            Picker("Chapters", selection: $store.detail) {
                ForEach(Detail.allCases) { Text($0.name.lowercased()).tag($0) }
            }
            .labelsHidden()
            .frame(width: 100)
            Text("chapters")
        }
        .foregroundStyle(.secondary)
    }

    private func make() {
        guard !trimmed.isEmpty, !store.isBusy else { return }
        store.start(url: trimmed)
        store.draftLink = ""
    }

    private func chooseFile() {
        let panel = NSOpenPanel()
        panel.message = "Choose a video file"
        panel.allowedContentTypes = LocalVideo.extensions.compactMap { UTType(filenameExtension: $0) }
        guard panel.runModal() == .OK, let url = panel.url else { return }
        store.useFile(url.path)
    }

    /// Tells the user what to install before the first try fails.
    @ViewBuilder private var toolsHint: some View {
        if !missing.isEmpty {
            let brew = missing.filter { $0 != "claude" }
            let command = "brew install \(brew.joined(separator: " "))"
            HStack(spacing: 12) {
                VStack(alignment: .leading, spacing: 4) {
                    Text("Still missing on this Mac: \(missing.map { $0 == "claude" ? "Claude Code" : $0 }.joined(separator: ", ")).")
                    if !brew.isEmpty { Text("Run in Terminal: \(command)") }
                    if missing.contains("claude") {
                        Text("Get Claude Code from [claude.com/claude-code](https://claude.com/claude-code) and log in.")
                    }
                }
                .textSelection(.enabled)
                Spacer(minLength: 0)
                if !brew.isEmpty {
                    Button("Copy command") {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(command, forType: .string)
                    }
                }
            }
            .padding(12)
            .background(.yellow.opacity(0.18), in: RoundedRectangle(cornerRadius: 8))
            .padding(.top, 24)
        }
    }

    private func findMissingTools() {
        // The ffmpeg package brings ffprobe along.
        missing = ["yt-dlp", "ffmpeg", "claude"].filter { !Shell.has($0) }
    }

    private func readClipboard() {
        guard let s = NSPasteboard.general.string(forType: .string)?
            .trimmingCharacters(in: .whitespacesAndNewlines),
            s.count < 300,
            s.range(of: #"^https?://(www\.|m\.)?(youtube\.com/(watch|shorts/|live/)|youtu\.be/)"#,
                    options: .regularExpression) != nil
        else { clipboardLink = nil; return }
        clipboardLink = s
    }

    private func shortened(_ url: String) -> String {
        url.replacingOccurrences(of: #"^https?://(www\.)?"#, with: "", options: .regularExpression)
    }
}
