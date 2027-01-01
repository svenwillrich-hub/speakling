/// Erkennt Anrufe daran, dass eine andere App zugleich das Mikrofon nutzt und Ton ausgibt. Eine Sprachnachricht
/// nutzt nur das Mikrofon, ein Video gibt nur Ton aus. Reine Logik ohne Uhr und System, Zeiten in Millisekunden.
public final class Calls {
    public struct Use: Sendable {
        public var hears, speaks: Bool
        public init(hears: Bool, speaks: Bool) { (self.hears, self.speaks) = (hears, speaks) }
    }

    public static let startAfter = 4000 // ein kurzer Mikrofontest zählt nicht
    public static let endAfter = 6000   // so lange darf alles still sein, z. B. beim Wechsel des Headsets

    public var onStart: (String) -> Void = { _ in }
    public var onEnd: () -> Void = {}
    /// Die App, mit der gerade telefoniert wird.
    public private(set) var current: String?

    var candidate: (app: String, since: Int)?
    var seen = 0

    public init() {}

    /// Hilfsprozesse gehören zu ihrer App. Nur am Mac nötig, unter Windows heißen sie gleich.
    public static func family(_ id: String) -> String { id.firstRange(of: ".helper").map { String(id[..<$0.lowerBound]) } ?? id }

    /// Regelmäßig aufrufen, mit allen Apps, die gerade Ton nutzen.
    public func see(_ apps: [String: Use], at t: Int) {
        if let now = current {
            // Wer sich stumm schaltet, gibt das Mikrofon manchmal frei: Solange noch Ton kommt, läuft der Anruf
            if let use = apps[now], use.hears || use.speaks { seen = t } else if t - seen >= Self.endAfter { (current, candidate) = (nil, nil); onEnd() }
            return
        }
        let talking = apps.filter { $0.value.hears && $0.value.speaks }.keys.sorted()
        guard let app = talking.first(where: { $0 == candidate?.app }) ?? talking.first else { candidate = nil; return }
        if candidate?.app != app { candidate = (app, t) }
        if t - candidate!.since >= Self.startAfter { (current, seen) = (app, t); onStart(app) }
    }
}
