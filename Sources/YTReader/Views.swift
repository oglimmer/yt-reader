import AppKit
import SwiftUI

@main
enum Main {
    /// `YTReader --cli <url> [en|de]` runs the pipeline without a window (for testing).
    static func main() {
        let args = CommandLine.arguments
        if args.count >= 3, args[1] == "--snapshot" {
            MainActor.assumeIsolated { Snapshot.start(args[2]) }
            return
        }
        if args.count >= 4, args[1] == "--ask" {
            // YTReader --ask <video id> <question>   (prints the answer, saves nothing)
            let sem = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    let versions = Storage.loadAll().filter { $0.videoId == args[2] }
                    print(try await Asker.ask(args[3], videoId: args[2], reports: versions,
                                              history: Storage.loadQuestions(videoId: args[2])))
                } catch { print("ERROR: \(error.localizedDescription)") }
                sem.signal()
            }
            sem.wait()
            return
        }
        if args.count >= 3, args[1] == "--cli" {
            // YTReader --cli <url or video id> [en|de] [coarse|medium|fine]
            let lang = args.count >= 4 ? Lang(rawValue: args[3]) ?? .en : .en
            let detail = args.count >= 5 ? Detail(rawValue: args[4]) ?? .medium : .medium
            let sem = DispatchSemaphore(value: 0)
            Task.detached {
                do {
                    let p = Pipeline(lang: lang, detail: detail) { step, state in print("\(step.label): \(state)") }
                    // A link runs everything; a saved video id only adds a language version.
                    let r = args[2].contains("/") ? try await p.run(url: args[2]) : try await p.remake(videoId: args[2])
                    print(r.markdown)
                    print("Saved in \(Storage.folder(for: r.videoId).path)")
                } catch { print("ERROR: \(error.localizedDescription)") }
                sem.signal()
            }
            sem.wait()
            return
        }
        YTReaderApp.main()
    }
}

struct YTReaderApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var delegate
    @StateObject private var store = Store()

    var body: some Scene {
        // The main window must be the first scene, or macOS opens Settings at launch.
        WindowGroup("YT Reader") {
            ContentView()
                .environmentObject(store)
                .frame(minWidth: 900, minHeight: 600)
        }
        .commands {
            CommandGroup(replacing: .newItem) {
                Button("New Video") { store.selection = Store.newVideo }
                    .keyboardShortcut("n", modifiers: .command)
            }
            TextSizeCommands()
            CommandMenu("Language") {
                Picker("Language", selection: $store.lang) {
                    Text("English").tag(Lang.en)
                    Text("Deutsch").tag(Lang.de)
                }
                .pickerStyle(.inline)
                Divider()
                Button("Switch to English") { store.lang = .en }.keyboardShortcut("1", modifiers: [.command, .option])
                Button("Auf Deutsch wechseln") { store.lang = .de }.keyboardShortcut("2", modifiers: [.command, .option])
            }
            CommandMenu("Chapters") {
                Picker("Chapters", selection: $store.detail) {
                    ForEach(Detail.allCases) { Text($0.name).tag($0) }
                }
                .pickerStyle(.inline)
                Divider()
                Button("Coarse") { store.detail = .coarse }.keyboardShortcut("7", modifiers: [.command, .option])
                Button("Medium") { store.detail = .medium }.keyboardShortcut("8", modifiers: [.command, .option])
                Button("Fine") { store.detail = .fine }.keyboardShortcut("9", modifiers: [.command, .option])
            }
        }

        Settings { SettingsView() }
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        // Needed when started with `swift run` (no .app bundle).
        NSApp.setActivationPolicy(.regular)
        NSApp.activate(ignoringOtherApps: true)
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
}

struct ContentView: View {
    @EnvironmentObject var store: Store
    @AppStorage("showAsk") private var showAsk = false

    var body: some View {
        NavigationSplitView {
            VStack(spacing: 0) {
                List(selection: $store.selection) {
                    Label("New Video", systemImage: "plus.rectangle.on.rectangle")
                        .tag(Store.newVideo)
                    if let job = store.job {
                        Section("Working") {
                            JobRow(job: job)
                                .contentShape(Rectangle())
                                .onTapGesture { store.selection = nil }
                        }
                    }
                    Section("Videos") {
                        ForEach(store.videos) { r in
                            VStack(alignment: .leading, spacing: 2) {
                                Text(r.title).lineLimit(2)
                                HStack(spacing: 4) {
                                    Text("\(r.channel) · \(Time.format(Int(r.duration)))")
                                    Spacer()
                                    ForEach(store.languages(of: r.videoId)) { l in
                                        Text(l.code).font(.caption2.bold())
                                            .padding(.horizontal, 4).padding(.vertical, 1)
                                            .background(.quaternary, in: RoundedRectangle(cornerRadius: 3))
                                    }
                                }
                                .font(.caption).foregroundStyle(.secondary)
                            }
                            .padding(.vertical, 4)
                            .tag(r.videoId)
                            .contextMenu {
                                Button("Show in Finder") {
                                    NSWorkspace.shared.activateFileViewerSelecting([Storage.folder(for: r.videoId)])
                                }
                                Button("Delete", role: .destructive) { store.delete(videoId: r.videoId) }
                            }
                        }
                    }
                }
            }
            .navigationSplitViewColumnWidth(min: 260, ideal: 300)
        } detail: {
            if store.selection == Store.newVideo {
                NewVideoView()
            } else if let job = store.job, store.selection == nil || store.selection == job.videoId {
                JobView(job: job)
            } else if let report = shownReport {
                ReportView(report: report)
                    .inspector(isPresented: $showAsk) {
                        AskPanel(report: report)
                            .id(report.videoId)   // a new video starts with an empty text field
                            .inspectorColumnWidth(min: 280, ideal: 360, max: 600)
                    }
            } else {
                NewVideoView()
            }
        }
        .toolbar {
            // Separate items: macOS adds the gaps between them and the edge margin.
            if let report = shownReport {
                ToolbarItemGroup(placement: .primaryAction) {
                    Toggle(isOn: $showAsk) {
                        Label("Ask", systemImage: "bubble.left.and.text.bubble.right")
                    }
                    .keyboardShortcut("k", modifiers: .command)
                    .help("Ask a question about this video (⌘K)")
                    Button {
                        NSPasteboard.general.clearContents()
                        NSPasteboard.general.setString(report.markdown, forType: .string)
                    } label: { Label("Copy as Markdown", systemImage: "doc.on.doc") }
                    .help("Copy as Markdown")
                    Button {
                        NSWorkspace.shared.activateFileViewerSelecting([Storage.folder(for: report.videoId)])
                    } label: { Label("Show in Finder", systemImage: "folder") }
                    .help("Show in Finder")
                }
            }
            ToolbarItem(placement: .primaryAction) {
                Picker("Chapters", selection: $store.detail) {
                    ForEach(Detail.allCases) { Text($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                .help("How many chapters (⌥⌘7 Coarse, ⌥⌘8 Medium, ⌥⌘9 Fine)")
            }
            ToolbarItem(placement: .primaryAction) {
                Picker("Language", selection: $store.lang) {
                    ForEach(Lang.allCases) { Text($0.code).tag($0) }
                }
                .pickerStyle(.segmented)
                .help("Summary language (⌥⌘1 English, ⌥⌘2 Deutsch)")
            }
        }
    }

    /// The report shown in the main area, if any.
    private var shownReport: VideoReport? {
        guard let id = store.selection, id != Store.newVideo else { return nil }
        if let job = store.job, id == job.videoId { return nil }
        return store.report(for: id)
    }
}

struct JobRow: View {
    @ObservedObject var job: Job
    var body: some View {
        HStack {
            if job.error == nil { ProgressView().controlSize(.small) } else {
                Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.red)
            }
            Text(job.label).lineLimit(1).truncationMode(.middle)
        }
    }
}

struct JobView: View {
    @EnvironmentObject var store: Store
    @ObservedObject var job: Job

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 0) {
                Text(job.error == nil ? "Making the summary" : "Could not make the summary")
                    .font(.title2.bold())
                Text(job.label)
                    .foregroundStyle(.secondary)
                    .lineLimit(1).truncationMode(.middle)
                    .textSelection(.enabled)
                    .padding(.top, 4)
                Text("\(job.lang.name), \(job.detail.name.lowercased()) chapters")
                    .foregroundStyle(.secondary)
                    .padding(.top, 2)

                VStack(alignment: .leading, spacing: 12) {
                    ForEach(Step.allCases) { step in
                        HStack(spacing: 10) {
                            icon(job.states[step] ?? .pending).frame(width: 20, height: 20)
                            Text(step.label)
                                .foregroundStyle((job.states[step] ?? .pending) == .pending ? .secondary : .primary)
                        }
                    }
                }
                .padding(.top, 24)

                if let error = job.error {
                    Text(error)
                        .font(.system(.callout, design: .monospaced))
                        .textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(12)
                        .background(Color.red.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
                        .overlay(RoundedRectangle(cornerRadius: 8).strokeBorder(Color.red.opacity(0.35)))
                        .padding(.top, 24)
                    HStack(spacing: 10) {
                        Button("Try again") { store.retry(job) }
                            .buttonStyle(.borderedProminent)
                            .keyboardShortcut(.defaultAction)
                        Button("Close") { store.job = nil }
                    }
                    .controlSize(.large)
                    .padding(.top, 16)
                } else {
                    TimelineView(.periodic(from: .now, by: 1)) { ctx in
                        Text("Running for \(Int(ctx.date.timeIntervalSince(job.started))) s")
                            .foregroundStyle(.secondary).monospacedDigit()
                    }
                    .padding(.top, 24)
                }
            }
            .padding(.horizontal, 40)
            .padding(.vertical, 32)
            .frame(maxWidth: 720, alignment: .leading)
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    @ViewBuilder private func icon(_ s: StepState) -> some View {
        switch s {
        case .pending: Image(systemName: "circle").foregroundStyle(.secondary)
        case .running: ProgressView().controlSize(.small)
        case .done: Image(systemName: "checkmark.circle.fill").foregroundStyle(.green)
        case .failed: Image(systemName: "xmark.circle.fill").foregroundStyle(.red)
        }
    }
}

struct ReportView: View {
    @EnvironmentObject var store: Store
    @AppStorage(ReadingFont.familyKey) private var family = ReadingFont.defaultFamily
    @AppStorage(ReadingFont.sizeKey) private var size = ReadingFont.defaultSize
    let report: VideoReport

    private var r: Reading { Reading(family: family, size: size) }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                if report.lang != store.lang {
                    HStack {
                        Image(systemName: "globe")
                        Text(store.lang.missing)
                        Spacer()
                        Button(store.lang.makeVersion) { store.remake(videoId: report.videoId) }
                            .disabled(store.isBusy)
                    }
                    .padding(12)
                    .background(.yellow.opacity(0.18), in: RoundedRectangle(cornerRadius: 8))
                } else if report.chapterDetail != store.detail {
                    HStack {
                        Image(systemName: "list.bullet.indent")
                        Text(report.lang.detailNote(made: report.chapterDetail))
                        Spacer()
                        Button(report.lang.remakeAs(store.detail)) { store.remake(videoId: report.videoId) }
                            .disabled(store.isBusy)
                    }
                    .padding(12)
                    .background(.blue.opacity(0.12), in: RoundedRectangle(cornerRadius: 8))
                }

                VStack(alignment: .leading, spacing: 6) {
                    Text(report.title).font(r(2, .bold))
                    HStack {
                        Text("\(report.channel) · \(Time.format(Int(report.duration)))").foregroundStyle(.secondary)
                        Link(report.lang.openOnYouTube, destination: URL(string: report.url)!)
                    }
                }

                section(report.lang.shortSummary) {
                    Text(report.shortSummary).font(r(1.15))
                }

                section(report.lang.longSummary) {
                    VStack(alignment: .leading, spacing: 10) {
                        ForEach(paragraphs, id: \.self) { p in Text(markdown(p)) }
                    }
                }

                Text(report.lang.chapters).font(r(1.45, .bold))
                ForEach(report.chapters) { c in
                    ChapterRow(report: report, chapter: c, r: r)
                    if c.id != report.chapters.last?.id { Divider() }
                }
            }
            .font(r())
            .lineSpacing(size * 0.25)
            .textSelection(.enabled)
            // About 70 characters per line, so the text is easy to read.
            .frame(maxWidth: max(600, size * 46), alignment: .leading)
            .padding(.horizontal, 40)
            .padding(.vertical, 32)
            .frame(maxWidth: .infinity)
        }
    }

    private var paragraphs: [String] {
        report.longSummary.components(separatedBy: "\n\n")
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
    }

    private func markdown(_ s: String) -> AttributedString {
        (try? AttributedString(markdown: s, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace)))
            ?? AttributedString(s)
    }

    private func section<C: View>(_ title: String, @ViewBuilder _ content: () -> C) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(r(1.45, .bold))
            content()
        }
    }
}

struct ChapterRow: View {
    let report: VideoReport
    let chapter: Chapter
    let r: Reading

    var body: some View {
        // Picture beside the text, or above it when the question panel makes the page narrow.
        ViewThatFits(in: .horizontal) {
            HStack(alignment: .top, spacing: 16) {
                picture
                text.frame(minWidth: 240, idealWidth: 240, maxWidth: .infinity, alignment: .leading)
            }
            VStack(alignment: .leading, spacing: 12) {
                picture
                text
            }
        }
    }

    private var picture: some View {
        Link(destination: report.link(at: chapter.start)) {
            Group {
                if let name = chapter.image,
                   let img = NSImage(contentsOf: Storage.folder(for: report.videoId).appendingPathComponent(name)) {
                    Image(nsImage: img).resizable().aspectRatio(contentMode: .fill)
                } else {
                    Rectangle().fill(.quaternary)
                        .overlay(Image(systemName: "photo").foregroundStyle(.secondary))
                }
            }
            .frame(width: 260, height: 146)
            .clipShape(RoundedRectangle(cornerRadius: 8))
        }
        .buttonStyle(.plain)
        .help("Open at \(Time.format(chapter.start))")
    }

    private var text: some View {
        VStack(alignment: .leading, spacing: 4) {
            Link(Time.format(chapter.start), destination: report.link(at: chapter.start))
                .font(r(0.9, .semibold).monospacedDigit())
                .help("Open on YouTube at \(Time.format(chapter.start))")
            Text(chapter.title).font(r(1.15, .semibold))
            Text(chapter.summary).padding(.top, 2)
        }
    }
}
