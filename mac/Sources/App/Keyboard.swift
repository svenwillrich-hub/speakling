import AppKit
import Core

/// Hört systemweit auf die Kürzel. Läuft auf einem eigenen Thread, damit eine träge Oberfläche nie das Tippen bremst.
/// Es wird nichts aufgezeichnet, nur mit den eingestellten Kürzeln verglichen (Matcher).
final class Keyboard: @unchecked Sendable {
    private static let own: Int64 = 0x53504B4C // kennzeichnet eigene Tastendrücke

    private let lock = NSLock() // schützt matcher und ticking
    private let matcher = Matcher()
    private var ticking = false
    private let clock = Stopwatch()
    private let queue = DispatchQueue(label: "Tasten")
    @MainActor private var tap: CFMachPort?

    @MainActor init() {}

    private var now: Int { Int(clock.ms) }

    /// Der Matcher unter der Sperre. Seine Ereignisse kommen vom Tastatur-Thread und dürfen ihn nicht aufhalten.
    func locked<T>(_ what: (Matcher) -> T) -> T { lock.withLock { what(matcher) } }

    /// Regelmäßig aufrufen: beginnt, sobald macOS es erlaubt. Wird die Erlaubnis entzogen, muss der Lauscher weg, sonst hängt das Tippen.
    @MainActor func follow() {
        if Access.keyboard { if tap == nil { open() } } else if let tap {
            CFMachPortInvalidate(tap)
            self.tap = nil
            locked { $0.gesture.reset() }
        }
    }

    private static let callback: CGEventTapCallBack = { _, kind, event, me in
        Unmanaged<Keyboard>.fromOpaque(me!).takeUnretainedValue().hear(kind, event) ? nil : Unmanaged.passUnretained(event)
    }

    @MainActor private func open() {
        let kinds: [CGEventType] = [.keyDown, .keyUp, .flagsChanged]
        tap = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                eventsOfInterest: kinds.reduce(0) { $0 | 1 << $1.rawValue }, callback: Self.callback, userInfo: Unmanaged.passUnretained(self).toOpaque())
        guard let tap else { return Log.write("Tastatur: kein Zugriff") }
        nonisolated(unsafe) let source = CFMachPortCreateRunLoopSource(nil, tap, 0)
        let thread = Thread { @Sendable in
            CFRunLoopAddSource(CFRunLoopGetCurrent(), source, .commonModes)
            CFRunLoopRun() // endet von selbst, sobald der Lauscher weg ist
        }
        thread.name = "Tastatur"
        thread.qualityOfService = .userInteractive
        thread.start()
    }

    private func hear(_ kind: CGEventType, _ event: CGEvent) -> Bool {
        if kind == .tapDisabledByTimeout || kind == .tapDisabledByUserInput {
            DispatchQueue.main.async { if Access.keyboard, let tap = self.tap { CGEvent.tapEnable(tap: tap, enable: true) } }
            return false
        }
        if event.getIntegerValueField(.eventSourceUserData) == Self.own { return false }
        let code = Int(event.getIntegerValueField(.keyboardEventKeycode)), mods = Mods(event.flags)
        // Nach dem Loslassen von Fn schickt macOS diese Taste hinterher und öffnet damit Emojis oder wechselt die Tastatur
        if code == 179 { return lock.withLock { matcher.dictation == Shortcut(.fn) } }
        return lock.withLock {
            defer { if !ticking, matcher.held || matcher.gesture.waiting { ticking = true; later() } }
            if kind == .flagsChanged { matcher.modifiers(mods, now); return false }
            matcher.forget(except: code) { CGEventSource.keyState(.combinedSessionState, key: CGKeyCode($0)) }
            return matcher.key(code, down: kind == .keyDown, mods, now)
        }
    }

    private func later() { queue.asyncAfter(deadline: .now() + .milliseconds(50), execute: tick) }

    /// Läuft nur, solange das Kürzel gehalten oder auf das zweite Antippen gewartet wird.
    private func tick() {
        lock.withLock {
            matcher.gesture.tick(now)
            // Das Loslassen kann verloren gehen, z. B. bei einem Passwortfeld. Die Aufnahme darf dann nicht ewig laufen
            let mods = Self.modifiersDown
            if matcher.held, !mods.isSuperset(of: matcher.dictation.mods) { matcher.modifiers(mods, now) }
            ticking = matcher.held || matcher.gesture.waiting
            if ticking { later() }
        }
    }

    /* ---------- Tasten senden ---------- */

    /// Was gerade gehalten wird. Fängt ein anderes Programm eine Taste ab, weiß die Sitzung nichts davon, die Tastatur schon.
    private static var modifiersDown: Mods { Mods(CGEventSource.flagsState(.combinedSessionState)).union(Mods(CGEventSource.flagsState(.hidSystemState))) }
    static var anyModifierDown: Bool { !modifiersDown.isEmpty }

    /// Command und ein Buchstabe. code: wo er liegt, wenn die Tastatur ihn nicht kennt.
    @MainActor static func send(_ letter: String, _ code: Int) {
        let source = CGEventSource(stateID: .combinedSessionState)
        source?.userData = own
        let key = CGKeyCode(Layout.code(letter) ?? code)
        for down in [true, false] {
            let e = CGEvent(keyboardEventSource: source, virtualKey: key, keyDown: down)
            e?.flags = .maskCommand
            e?.post(tap: .cghidEventTap)
        }
    }
}

extension Mods {
    init(_ f: CGEventFlags) {
        self = []
        if f.contains(.maskSecondaryFn) { insert(.fn) }
        if f.contains(.maskControl) { insert(.ctrl) }
        if f.contains(.maskAlternate) { insert(.alt) }
        if f.contains(.maskShift) { insert(.shift) }
        if f.contains(.maskCommand) { insert(.cmd) }
    }
}
