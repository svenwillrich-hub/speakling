import Core
import Foundation
import Observation

/// Dieselben sechs Schritte wie auf der Website.
enum Step: Int, CaseIterable {
    case record, upload, decode, recognize, polish, output

    var name: String { ["Aufnehmen", "Übertragen", "Ton aufbereiten", "Sprache erkennen", "Text glätten", "Text ausgeben"][rawValue] }

    static func duration(_ ms: Double) -> String {
        if ms < 1 { return "< 1 ms" }
        if ms < 1000 { return String(format: "%.0f ms", ms) }
        if ms < 60000 { return (ms / 1000).formatted(.number.precision(.fractionLength(0...1)).locale(Locale(identifier: "de_DE"))) + " s" }
        return String(format: "%d:%02d min", Int(ms / 60000), Int(ms / 1000) % 60)
    }
}

enum Phase { case recording, working, done, failed, gone }

/// Ein Diktat oder eine Notiz: aufnehmen, abschnittsweise umwandeln, am Ende abliefern.
@MainActor @Observable final class Session {
    let notes: Bool
    private(set) var continuous: Bool
    private(set) var phase = Phase.recording
    private(set) var message = ""
    private(set) var text = ""
    /// Notizen: das Gespräch in Absätzen, samt Vorschau.
    private(set) var lines: [Line] = []
    /// Gemessene Dauer je Schritt, über alle Abschnitte summiert.
    private(set) var times = [Double](repeating: 0, count: Step.allCases.count)
    /// So viel davon lief schon beim Sprechen, darauf wartet niemand.
    private(set) var ahead = 0.0
    /// Lief das Glätten? Sonst steht dort „aus“.
    private(set) var polished = false
    /// Nummer des laufenden Schritts, 6 heißt fertig.
    private(set) var active = 0
    /// Warum der Server länger braucht, siehe Hint.swift. Nil: kein Grund bekannt.
    private(set) var reason: String?

    /// Uhrzeit, zu der die Aufnahme begann. Leer, solange das Gerät noch öffnet.
    private(set) var began: Date?

    /// Liest jemand mit? Nur dann lohnt sich die Vorschau.
    @ObservationIgnored var watched = false
    @ObservationIgnored var onChange: (Session) -> Void = { _ in }
    @ObservationIgnored var onLoggedOut: () -> Void = {}

    @ObservationIgnored private let api: Api
    @ObservationIgnored private let settings: Settings
    @ObservationIgnored private let deliver: (String, Bool) async -> Bool // Text, ins aktive Fenster einsetzen (sonst nur kopieren); true: eingesetzt
    @ObservationIgnored private var recorder: Recorder?
    @ObservationIgnored private var work: Task<Void, Never>?
    @ObservationIgnored private var stopRequested = false
    @ObservationIgnored private var waiting: Stopwatch? // läuft ab dem Stopp
    @ObservationIgnored private var size = (audio: 0.0, parts: 0, bytes: 0)
    @ObservationIgnored private var finished = [false: 0, true: 0] // fertige Abschnitte: Mikrofon, Computerton
    @ObservationIgnored private var talk: Conversation
    @ObservationIgnored private var stored: [Line] = [] // so steht es im Verlauf
    @ObservationIgnored private var id: Int?
    @ObservationIgnored private var tokens = (recognize: nil as Int?, polishIn: nil as Int?, polishOut: nil as Int?)
    @ObservationIgnored private var raw: String? // Original, wenn geglättet wurde
    @ObservationIgnored private var client: String? = "mac"
    @ObservationIgnored private var current = Step.upload.rawValue // dort steckt der Abschnitt, der gerade umgewandelt wird, auch schon beim Sprechen

    init(_ api: Api, _ settings: Settings, notes: Bool, deliver: @escaping (String, Bool) async -> Bool) {
        (self.api, self.settings, self.deliver) = (api, settings, deliver)
        self.notes = notes
        continuous = notes
        talk = Conversation(me: settings.name)
    }

    var level: Double { recorder?.level ?? 0 }
    var milliseconds: Double { recorder?.milliseconds ?? 0 }

    func start() {
        Task { await api.warm(polish: settings.polish) }
        work = Task {
            do { try await run() } catch is CancellationError {} catch {
                Log.write("Aufnahme: \(error)")
                set(.failed, "Das hat nicht geklappt")
            }
        }
    }

    func keepGoing() { continuous = true; onChange(self) }

    func stop() {
        if stopRequested { return }
        stopRequested = true
        waiting = Stopwatch()
        active = current
        times[0] = milliseconds
        set(.working, "")
        if let recorder { Task { await recorder.stop() } } // sonst öffnet das Gerät noch, run() holt das Beenden nach
    }

    func discard() {
        stopRequested = true
        work?.cancel()
        recorder?.close()
        set(.gone, "")
    }

    private func run() async throws {
        var microphone = !notes || settings.notesMicrophone || !settings.notesSystemAudio
        var system = notes && settings.notesSystemAudio
        #if SELBSTTEST
        if !notes, settings.microphone == "computerton" { (microphone, system) = (false, true) }
        #endif
        if microphone, await !Access.askMicrophone() {
            if !system { set(.failed, "Mikrofon nicht erlaubt, siehe Einstellungen"); return }
            microphone = false
        }
        // In Sprechpausen vorab erkennen. An den Nahtstellen setzt das Modell gern falsche Punkte, die räumt erst das Glätten auf
        let cutting: Cutting = notes ? .talk : settings.polish ? .pauses : .full
        let (pieces, feed) = AsyncStream.makeStream(of: Piece.self)
        let (chosen, mic, sound) = (settings.microphone, microphone, system)
        // Geräte zu öffnen kann dauern, das darf die Oberfläche nicht anhalten
        let r = await Task.detached { Recorder(microphone: mic ? chosen : nil, system: sound, cutting, feed) }.value
        if Task.isCancelled { r.close(); return }
        if !r.running { r.close(); set(.failed, microphone ? "Kein Mikrofon gefunden" : "Kein Audiogerät gefunden"); return }
        recorder = r
        began = Date.now.addingTimeInterval(-r.milliseconds / 1000)
        if stopRequested { await r.stop() }
        let preview = notes ? Task { await self.preview(r) } : nil, warning = Task { await self.warn(r) }
        defer { preview?.cancel(); warning.cancel() }
        try await convert(pieces)
    }

    private static let mute = "Mikrofon ist stumm, in den Einstellungen wechseln"

    /// Ein stummes Mikrofon soll sofort auffallen, nicht erst nach dem Diktat.
    private func warn(_ recorder: Recorder) async {
        while phase == .recording {
            if recorder.mute, message.isEmpty { set(.recording, Self.mute) } else if !recorder.mute, message == Self.mute { set(.recording, "") }
            do { try await Task.sleep(for: .milliseconds(250)) } catch { return }
        }
    }

    private func convert(_ pieces: AsyncStream<Piece>) async throws {
        for await piece in pieces {
            let t = try await retry {
                reached(Step.upload.rawValue)
                return try await api.transcribe(piece.samples, lines: notes, step: measured) { reason = reason ?? $0 }
            }
            current = Step.upload.rawValue
            finished[piece.other]! += 1
            if notes {
                talk.add(other: piece.other, until: piece.start + Double(piece.samples.count) / Double(Chunker.rate), Self.sentences(t, from: piece.start))
                refresh()
            }
            guard let t else { continue }
            size = (size.audio + t.audio, size.parts + 1, size.bytes + piece.samples.count * 2)
            if let n = t.tokens { tokens.recognize = (tokens.recognize ?? 0) + n }
            if !notes, !t.text.isEmpty { text = text.isEmpty ? t.text : text + " " + t.text }
            if notes { onChange(self) }
            // Notizen wachsen im Verlauf mit: Dort lässt sich mitlesen, und bei einem Absturz fehlt höchstens der letzte Abschnitt
            if notes, !text.isEmpty, phase == .recording { _ = try await save(tries: 1, last: false) }
        }
        try Task.checkCancellation()
        times[0] = milliseconds
        if notes { talk.finish(); refresh() }
        // Genau null kommt nur von einem stummen Gerät, z. B. dem eingebauten Mikrofon bei zugeklapptem MacBook
        if text.isEmpty { set(.failed, notes ? "Es war nichts zu hören" : level == 0 ? Self.mute : "Nichts verstanden"); return }
        if !notes {
            if settings.polish { try await polish() }
            active = Step.output.rawValue
            onChange(self)
            let clock = Stopwatch()
            let inserted = await deliver(text, settings.paste)
            times[Step.output.rawValue] = clock.ms
            active = Step.allCases.count
            let n = text.split(whereSeparator: \.isWhitespace).count
            set(.done, "\(n) \(n == 1 ? "Wort" : "Wörter") \(inserted ? "eingefügt" : "kopiert")")
        }
        if try await save(tries: 4, last: true) {
            if notes { set(.done, "Notizen gespeichert, hier öffnen") }
        } else if notes {
            _ = await deliver(Conversation.plain(lines, began: began), false)
            set(.failed, "Nicht gespeichert, Text ist in der Zwischenablage")
        } else { set(.failed, "Text ist da, fehlt aber im Verlauf") }
    }

    /// Wandelt den offenen Abschnitt alle paar Sekunden vorläufig um. Wartet danach doppelt so lange, wie es gedauert hat:
    /// So bleibt der Server auch bei langen Besprechungen für anderes frei.
    private func preview(_ recorder: Recorder) async {
        var seen = [false: 0.0, true: 0.0] // bis zu dieser Sekunde schon angesehen: Mikrofon, Computerton
        var wait = 1500.0, turn = false
        while phase == .recording {
            do { try await Task.sleep(for: .milliseconds(wait)) } catch { return }
            wait = 700
            if !watched || phase != .recording { continue }
            turn.toggle() // abwechselnd, damit beide Seiten drankommen
            for (piece, cuts) in recorder.peek().sorted(by: { ($0.piece.other == turn ? 0 : 1) < ($1.piece.other == turn ? 0 : 1) }) {
                if cuts != finished[piece.other] { continue } // der fertige Abschnitt geht vor
                let known = max(0, Int((seen[piece.other]! - piece.start) * Double(Chunker.rate)))
                if piece.samples.count - known < Chunker.rate || Chunker.silent(Array(piece.samples.dropFirst(known))) { continue } // nichts Neues gesagt
                seen[piece.other] = piece.start + Double(piece.samples.count) / Double(Chunker.rate)
                let clock = Stopwatch()
                do {
                    let t = try await api.transcribe(piece.samples, lines: true)
                    if cuts == finished[piece.other] { talk.preview(other: piece.other, Self.sentences(t, from: piece.start)); refresh() }
                    onChange(self)
                } catch is ApiError { wait = 5000; break } // Meldungen zeigt der eigentliche Abschnitt
                catch { return }
                wait = max(1500, clock.ms * 2)
                break
            }
        }
    }

    /// Sätze eines Abschnitts mit Zeiten seit dem Start der Aufnahme.
    private static func sentences(_ t: Transcript?, from start: Double) -> [Sentence] {
        guard let t, !t.text.isEmpty else { return [] }
        var all = t.lines ?? [Sentence(start: 0, end: t.audio, text: t.text)] // älterer Server: ohne Sätze
        for i in all.indices { all[i].start += start; all[i].end += start }
        return all
    }

    private func refresh() {
        lines = talk.lines()
        text = lines.map(\.text).filter { !$0.isEmpty }.joined(separator: "\n")
    }

    /// Gibt einer Stimme einen Namen, in allen ihren Absätzen. Nach dem Ende auch im Verlauf.
    func rename(_ line: Line, _ name: String) async {
        let n = stored.firstIndex { $0.start == line.start && $0.person == line.person }
        talk.rename(line.person, name)
        refresh()
        onChange(self)
        guard phase == .done, let id, let n else { return } // sonst geht es mit dem nächsten Speichern mit
        do { try await api.rename(id, line: n, name: name) } catch { Log.write("Umbenennen: \(error)") }
    }

    private func polish() async throws {
        polished = true
        active = Step.polish.rawValue
        onChange(self)
        let clock = Stopwatch()
        do {
            if let better = try await api.polish(text) { (raw, text, tokens.polishIn, tokens.polishOut) = (text, better.text, better.tokens_in, better.tokens_out) }
        } catch is ApiError { polished = false; return } // auf dem Server nicht eingerichtet
        times[Step.polish.rawValue] = clock.ms
        try Task.checkCancellation()
    }

    private func measured(_ step: Step, _ ms: Double) {
        times[step.rawValue] += ms
        ahead += max(0, ms - (waiting?.ms ?? 0))
        reached(step.rawValue + 1)
    }

    private func reached(_ step: Int) {
        current = step
        if phase != .working { return } // Abschnitte, die schon während des Sprechens fertig werden
        active = step
        onChange(self)
    }

    /// Versucht es bei Netzproblemen weiter, bis es klappt oder verworfen wird. So geht nichts Gesprochenes verloren.
    private func retry(_ what: () async throws -> Transcript) async throws -> Transcript? {
        var n = 0
        while true {
            do {
                let t = try await what()
                if n > 0 { set(phase, "") }
                return t
            } catch let e as ApiError where e.temporary {
                if e.loggedOut, n == 0 { onLoggedOut() }
                set(phase, e.loggedOut ? "Bitte neu anmelden" : e.status == 0 ? "Keine Verbindung, ich versuche es weiter" : e.message)
                try await Task.sleep(for: .milliseconds(min(2000 + n * 1000, 10000)))
                n += 1
            } catch let e as ApiError {
                Log.write("Abschnitt übersprungen: \(e.message)")
                return nil
            }
        }
    }

    private func save(tries: Int, last: Bool) async throws -> Bool {
        stored = lines.filter { !$0.text.isEmpty }
        var n = 1
        while true {
            func t(_ s: Step) -> Double { times[s.rawValue] }
            let entry = Entry(
                text: text, raw: raw, lines: notes ? stored.map { .init(at: ($0.start * 10).rounded() / 10, who: $0.who, text: $0.text) } : nil,
                audio: (size.audio * 10).rounded() / 10, parts: size.parts, bytes: size.bytes,
                times: .init(record: phase == .recording ? milliseconds : t(.record), upload: t(.upload), decode: t(.decode), recognize: t(.recognize),
                             polish: polished ? t(.polish) : nil, output: t(.output), ahead: ahead),
                tokens: .init(recognize: tokens.recognize, polish_in: tokens.polishIn, polish_out: tokens.polishOut),
                kind: notes ? "notes" : nil, client: client,
                name: last && notes && settings.polish) // Diktate bekommen ihren kurzen Namen beim Glätten von selbst
            do { id = try await api.store(id, entry); return true } catch let e as ApiError {
                if e.status == 422, client != nil { client = nil; continue } // älterer Server: kennt die Mac-App noch nicht
                Log.write("Verlauf: \(e.message)")
                if e.status == 404 { id = nil } // auf der Website gelöscht: neu anlegen
                if n >= tries { return false }
                try await Task.sleep(for: .milliseconds(1500 * n))
                n += 1
            }
        }
    }

    private func set(_ phase: Phase, _ message: String) {
        if self.phase == .gone { return }
        (self.phase, self.message) = (phase, message)
        onChange(self)
    }
}
