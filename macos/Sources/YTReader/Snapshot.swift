import AppKit
import SwiftUI

/// `YTReader --snapshot <dir>` draws the main screens off-screen to PNG files.
/// For visual review without screen-recording permission.
@MainActor
enum Snapshot {
    static func run(outDir: String) {
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        app.finishLaunching()
        try? FileManager.default.createDirectory(atPath: outDir, withIntermediateDirectories: true)

        let store = Store()
        let videoId = store.videos.first?.videoId

        for dark in [false, true] {
            let suffix = dark ? "dark" : "light"

            store.job = nil
            store.selection = Store.newVideo
            shot("1-new-\(suffix)", store, dark: dark, size: CGSize(width: 1200, height: 800))

            if let videoId {
                store.selection = videoId
                shot("2-report-\(suffix)", store, dark: dark, size: CGSize(width: 1200, height: 800))
            }

            let job = Job(kind: .link("https://www.youtube.com/watch?v=aircAruvnKk"), lang: .en, detail: .medium)
            job.states[.info] = .done
            job.states[.transcript] = .done
            job.states[.video] = .running
            job.states[.claude] = .running
            store.job = job
            store.selection = nil
            shot("3-job-\(suffix)", store, dark: dark, size: CGSize(width: 1200, height: 800))

            job.error = "yt-dlp failed (exit 1):\nERROR: [youtube] aircAruvnKk: Video unavailable"
            shot("4-error-\(suffix)", store, dark: dark, size: CGSize(width: 1200, height: 800))
            store.job = nil
        }

        // Smallest window size.
        store.selection = videoId ?? Store.newVideo
        shot("5-report-min", store, dark: false, size: CGSize(width: 900, height: 600))
        store.selection = Store.newVideo
        shot("5-new-min", store, dark: false, size: CGSize(width: 900, height: 600))

        // Question panel: an answer, a running question, and an error.
        if let videoId {
            let ud = UserDefaults.standard
            let old = ud.object(forKey: "showAsk")
            ud.set(true, forKey: "showAsk")
            store.selection = videoId
            store.questions[videoId] = []
            shot("8-ask-empty", store, dark: false, size: CGSize(width: 1200, height: 800))
            store.questions[videoId] = [QA(question: "What is the main point?", answer: """
                The video compares **three things** [1:03]:

                - Quality [1:10]
                - Control and price [1:02:06]
                """)]
            store.asking[videoId] = "And who is the winner?"
            shot("8-ask-dark", store, dark: true, size: CGSize(width: 1200, height: 800))
            store.asking[videoId] = nil
            store.askErrors[videoId] = .init(question: "And who is the winner?", message: "claude failed (exit 1)")
            shot("8-ask-min", store, dark: false, size: CGSize(width: 900, height: 600))
            ud.set(old, forKey: "showAsk")
        }

        // The player, when there is a report of a video file.
        if let report = store.videos.first(where: { $0.localFile != nil }) {
            store.selection = report.videoId
            store.play(report, from: 1)
            shot("9-player", store, dark: false, size: CGSize(width: 1200, height: 800))
            store.closePlayer()
        }
        shot("9-drop", AnyView(DropHint()), dark: false, size: CGSize(width: 900, height: 600), bridged: false)

        // Full report, tall, to see all chapters.
        if let videoId, let report = store.report(for: videoId) {
            shot("6-report-full", AnyView(ReportView(report: report).environmentObject(store)),
                 dark: false, size: CGSize(width: 900, height: 6000), bridged: false)
        }

        // Chapter rows alone (a window cannot be taller than the screen).
        if let videoId, let report = store.report(for: videoId) {
            let r = Reading(family: ReadingFont.defaultFamily, size: ReadingFont.defaultSize)
            let rows = VStack(alignment: .leading, spacing: 22) {
                ForEach(report.chapters.prefix(4)) { c in
                    ChapterRow(report: report, chapter: c, r: r)
                    Divider()
                }
            }
            .font(r())
            .lineSpacing(3.5)
            .frame(width: 644)
            .padding(40)
            shot("6-chapters", AnyView(rows), dark: false, size: CGSize(width: 724, height: 1000), bridged: false)
        }

        shot("7-settings", AnyView(SettingsView()), dark: false, size: CGSize(width: 460, height: 420), bridged: false)
    }

    private static func shot(_ name: String, _ store: Store, dark: Bool, size: CGSize) {
        let view = ContentView().environmentObject(store).frame(minWidth: 900, minHeight: 600)
        shot(name, AnyView(view), dark: dark, size: size, bridged: true)
    }

    private static func shot(_ name: String, _ view: AnyView, dark: Bool, size: CGSize, bridged: Bool) {
        let host = NSHostingView(rootView: AnyView(view.background(Color(nsColor: .windowBackgroundColor))))
        if bridged { host.sceneBridgingOptions = [.toolbars, .title] }
        let win = NSWindow(contentRect: CGRect(origin: .zero, size: size),
                           styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView],
                           backing: .buffered, defer: false)
        win.title = "YT Reader"
        win.appearance = NSAppearance(named: dark ? .darkAqua : .aqua)
        win.contentView = host
        win.setFrameOrigin(CGPoint(x: -20000, y: -20000))
        win.orderFrontRegardless()
        RunLoop.main.run(until: Date().addingTimeInterval(1.2))

        let target = bridged ? (win.contentView?.superview ?? host) : host
        target.layoutSubtreeIfNeeded()
        guard let rep = target.bitmapImageRepForCachingDisplay(in: target.bounds) else { return }
        target.cacheDisplay(in: target.bounds, to: rep)
        let url = URL(fileURLWithPath: Snapshot.outDir(name))
        try? rep.representation(using: .png, properties: [:])?.write(to: url)
        win.orderOut(nil)
        print("wrote \(url.path)")
    }

    private static var dir = ""
    private static func outDir(_ name: String) -> String { (dir as NSString).appendingPathComponent(name + ".png") }

    static func start(_ outDir: String) {
        dir = outDir
        run(outDir: outDir)
    }
}
