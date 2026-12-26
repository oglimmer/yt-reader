import AppKit
import SwiftUI

extension Color {
    /// The orange of the front film frame in the app icon.
    static let iconOrange = Color(red: 0.96, green: 0.56, blue: 0.31)
}

/// The start page: paste a link, check the settings, make the summary.
struct NewVideoView: View {
    @EnvironmentObject var store: Store
    @State private var link = ""
    @State private var clipboardLink: String?
    @FocusState private var fieldFocused: Bool

    private var trimmed: String { link.trimmingCharacters(in: .whitespacesAndNewlines) }

    var body: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 24)

            Image(nsImage: NSApp.applicationIconImage)
                .resizable()
                .frame(width: 88, height: 88)
                .accessibilityHidden(true)

            Text("Read a YouTube video")
                .font(.system(size: 30, weight: .bold))
                .padding(.top, 18)
            Text("Paste a link. You get chapters with pictures and timestamps, a short summary and a long summary.")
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

            Spacer(minLength: 24)
        }
        .frame(maxWidth: 560)
        .padding(.horizontal, 32)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .onAppear {
            readClipboard()
            fieldFocused = true
        }
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            readClipboard()
        }
    }

    private var linkField: some View {
        HStack(spacing: 10) {
            Image(systemName: "link")
                .font(.title3)
                .foregroundStyle(.secondary)
            TextField("https://www.youtube.com/watch?v=…", text: $link)
                .textFieldStyle(.plain)
                .font(.title3)
                .focused($fieldFocused)
                .onSubmit(make)
            if !link.isEmpty {
                Button { link = "" } label: {
                    Image(systemName: "xmark.circle.fill").foregroundStyle(.tertiary)
                }
                .buttonStyle(.plain)
                .help("Clear")
            }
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
                link = clip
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
        link = ""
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
