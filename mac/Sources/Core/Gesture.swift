public enum Behavior: Int, Codable, Sendable, CaseIterable { case holdAndDouble, holdOnly, doubleOnly, toggle }

/// Macht aus Drücken und Loslassen des Diktat-Kürzels: Start, Dauerbetrieb, Stopp oder Verwerfen.
/// Reine Logik ohne Uhr und macOS, damit sie sich testen lässt. Zeiten in Millisekunden.
public final class Gesture {
    public static let holdMin = 300   // kürzer gilt als Antippen
    public static let doubleMax = 400 // so lange wartet ein Antippen auf das zweite
    static let otherKeyMax = 800      // danach stört eine weitere Taste die Aufnahme nicht mehr

    enum State { case idle, held, tapWait, continuous, ignore }

    public var behavior: Behavior
    public var onStart, onContinuous, onStop, onDiscard: () -> Void
    var state = State.idle
    var since = 0
    var recording = false

    public init(_ behavior: Behavior = .holdAndDouble) {
        self.behavior = behavior
        (onStart, onContinuous, onStop, onDiscard) = ({}, {}, {}, {})
    }

    public var waiting: Bool { state == .tapWait }
    /// Ein Diktat läuft, das Kürzel hat es begonnen oder kann es beenden.
    public var running: Bool { recording }

    public func down(_ t: Int) {
        tick(t)
        switch state {
        case .idle where behavior == .toggle:
            begin()
            state = .continuous
            onContinuous()
        case .idle:
            if behavior != .doubleOnly { begin() } // sofort, damit das erste Wort nicht fehlt
            state = .held
            since = t
        case .tapWait:
            if !recording { begin() }
            state = .continuous
            onContinuous()
        case .continuous:
            state = .ignore
            end(onStop)
        case .held, .ignore: break
        }
    }

    public func up(_ t: Int) {
        if state == .ignore { state = .idle; return }
        guard state == .held else { return }
        if t - since >= Self.holdMin {
            state = .idle
            if recording { end(onStop) }
        } else if behavior == .holdOnly {
            state = .idle
            end(onDiscard)
        } else {
            state = .tapWait
            since = t
        }
    }

    /// Eine fremde Taste kam dazu, z. B. Control+Option+Pfeil: Es war gar kein Diktat gemeint.
    public func otherKey(_ t: Int) {
        guard state == .held, t - since <= Self.otherKeyMax else { return }
        state = .ignore
        if recording { end(onDiscard) }
    }

    /// Esc: Das Diktat verwerfen, egal wie lange es schon läuft.
    public func cancel() {
        guard recording else { return }
        state = state == .held ? .ignore : .idle // das Loslassen danach zählt nicht mehr
        end(onDiscard)
    }

    public func tick(_ t: Int) {
        guard state == .tapWait, t - since >= Self.doubleMax else { return }
        state = .idle
        if recording { end(onDiscard) }
    }

    /// Von außen beendet, z. B. über die Anzeige.
    public func reset() { state = .idle; recording = false }

    /// Von außen gestartet: Das Kürzel beendet dann.
    public func startedOutside() { state = .continuous; recording = true }

    func begin() { recording = true; onStart() }
    func end(_ what: () -> Void) { recording = false; what() }
}
