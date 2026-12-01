import Foundation
import SwiftUI

@MainActor
final class Job: ObservableObject {
    enum Kind { case link(String), remake(String) }

    let kind: Kind
    let lang: Lang
    let detail: Detail
    @Published var states: [Step: StepState] = Dictionary(uniqueKeysWithValues: Step.allCases.map { ($0, .pending) })
    @Published var error: String?
    let started = Date()

    init(kind: Kind, lang: Lang, detail: Detail) { self.kind = kind; self.lang = lang; self.detail = detail }

    var videoId: String? { if case .remake(let id) = kind { return id }; return nil }
    var label: String {
        switch kind {
        case .link(let url): return url
        case .remake(let id): return "\(id) → \(lang.name), \(detail.name)"
        }
    }
}

@MainActor
final class Store: ObservableObject {
    /// All versions: one item per video and language.
    @Published var reports: [VideoReport] = Storage.loadAll()
    /// Tag of the "New Video" row in the sidebar.
    static let newVideo = "__new_video__"
    /// Selected video id, or `newVideo`.
    @Published var selection: String? = Store.newVideo
    @Published var job: Job?
    @Published var lang: Lang = Lang(rawValue: UserDefaults.standard.string(forKey: "lang") ?? "") ?? .en {
        didSet { UserDefaults.standard.set(lang.rawValue, forKey: "lang") }
    }
    @Published var detail: Detail = Detail(rawValue: UserDefaults.standard.string(forKey: "detail") ?? "") ?? .medium {
        didSet { UserDefaults.standard.set(detail.rawValue, forKey: "detail") }
    }

    var isBusy: Bool { job != nil && job?.error == nil }

    /// One item per video, newest first.
    var videos: [VideoReport] {
        var seen = Set<String>()
        return reports.filter { seen.insert($0.videoId).inserted }
    }

    func languages(of videoId: String) -> [Lang] {
        Lang.allCases.filter { l in reports.contains { $0.videoId == videoId && $0.lang == l } }
    }

    /// The version in the chosen language, else any version.
    func report(for videoId: String) -> VideoReport? {
        reports.first { $0.videoId == videoId && $0.lang == lang } ?? reports.first { $0.videoId == videoId }
    }

    func start(url raw: String) {
        let url = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !url.isEmpty else { return }
        run(Job(kind: .link(url), lang: lang, detail: detail))
    }

    /// Makes the video again in the chosen language and chapter detail.
    func remake(videoId: String) {
        run(Job(kind: .remake(videoId), lang: lang, detail: detail))
    }

    func retry(_ job: Job) {
        self.job = nil
        run(Job(kind: job.kind, lang: job.lang, detail: job.detail))
    }

    private func run(_ job: Job) {
        guard !isBusy else { return }
        self.job = job
        if case .link = job.kind { selection = nil }
        Task {
            let pipeline = Pipeline(lang: job.lang, detail: job.detail) { step, state in
                await MainActor.run { job.states[step] = state }
            }
            do {
                let report: VideoReport
                switch job.kind {
                case .link(let url): report = try await pipeline.run(url: url)
                case .remake(let id): report = try await pipeline.remake(videoId: id)
                }
                reports = Storage.loadAll()
                self.job = nil
                selection = report.videoId
            } catch {
                job.error = error.localizedDescription
            }
        }
    }

    func delete(videoId: String) {
        try? FileManager.default.removeItem(at: Storage.folder(for: videoId))
        if selection == videoId { selection = nil }
        reports = Storage.loadAll()
    }
}
