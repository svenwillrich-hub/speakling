/// Vergleicht gedrückte Tasten mit den eingestellten Kürzeln. Merkt sich nur, was gerade unten ist, sonst nichts.
/// Rückgabe true heißt: Die Taste gehört uns, die aktive App bekommt sie nicht.
public final class Matcher {
    static let escape = 53

    public var dictation = Shortcut.dictation, notes = Shortcut.notes
    public let gesture = Gesture()
    public var onNotes: () -> Void = {}

    var keys = Set<Int>(), swallowed = Set<Int>()
    var mods: Mods = []
    /// Das Diktat-Kürzel ist gerade gedrückt.
    public private(set) var held = false

    var capture: ((Shortcut?) -> Void)?
    var captured: (mods: Mods, key: Int?) = ([], nil)

    public init() {}

    /// Nimmt das nächste gedrückte Kürzel auf, nil bei Esc. Ohne done wird die Aufnahme abgebrochen.
    public func capture(_ done: ((Shortcut?) -> Void)?) { capture = done; captured = ([], nil) }

    /// Eine Zusatztaste ging runter oder hoch. now ist, was jetzt gehalten wird.
    public func modifiers(_ now: Mods, _ t: Int) {
        let added = now.subtracting(mods), removed = mods.subtracting(now)
        mods = now
        if capture != nil {
            captured.mods.formUnion(added)
            finishCapture()
            return
        }
        if held, !removed.isDisjoint(with: dictation.mods) { held = false; gesture.up(t) }
        if added.isEmpty { return }
        if matches(notes) { toggleNotes(t) } else if matches(dictation) { press(t) } else if held { gesture.otherKey(t) }
    }

    public func key(_ code: Int, down: Bool, _ now: Mods, _ t: Int) -> Bool {
        mods = now // verpasste Wechsel nachholen, z. B. nach dem Sperrbildschirm
        if capture != nil { return onCapture(code, down) }
        if !down {
            keys.remove(code)
            if held, dictation.key == code { held = false; gesture.up(t) }
            return swallowed.remove(code) != nil
        }
        if !keys.insert(code).inserted { return swallowed.contains(code) } // Tastenwiederholung
        if matches(notes) { swallowed.insert(code); toggleNotes(t); return true }
        if matches(dictation) { swallowed.insert(code); press(t); return true }
        if held { gesture.otherKey(t) }
        return false
    }

    /// Verpasste Loslass-Ereignisse aufräumen. isDown fragt das System.
    public func forget(except code: Int, _ isDown: (Int) -> Bool) {
        keys = keys.filter { $0 == code || swallowed.contains($0) || isDown($0) }
    }

    func press(_ t: Int) { held = true; gesture.down(t) }

    func toggleNotes(_ t: Int) {
        if held { held = false; gesture.otherKey(t) }
        onNotes()
    }

    func matches(_ s: Shortcut) -> Bool { mods == s.mods && (s.key.map { keys == [$0] } ?? keys.isEmpty) }

    func onCapture(_ code: Int, _ down: Bool) -> Bool {
        if down {
            swallowed.insert(code)
            if code == Self.escape { finish(nil); return true }
            keys.insert(code)
            captured.mods.formUnion(mods)
            if captured.key == nil { captured.key = code }
            return true
        }
        keys.remove(code)
        let mine = swallowed.remove(code) != nil
        finishCapture()
        return mine
    }

    /// Fertig, sobald alles losgelassen ist.
    func finishCapture() {
        guard mods.isEmpty, keys.isEmpty, !captured.mods.isEmpty || captured.key != nil else { return }
        finish(Shortcut(captured.mods, captured.key))
    }

    func finish(_ s: Shortcut?) { let done = capture; capture = nil; done?(s) }
}
