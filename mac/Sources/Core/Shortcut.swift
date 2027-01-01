public struct Mods: OptionSet, Sendable, Hashable {
    public let rawValue: Int
    public init(rawValue: Int) { self.rawValue = rawValue }
    public static let ctrl = Mods(rawValue: 1), alt = Mods(rawValue: 2), shift = Mods(rawValue: 4), cmd = Mods(rawValue: 8)
    public static let fn = Mods(rawValue: 16) // gibt es nur am Mac

    static let all: [(mod: Mods, id: String, name: String)] =
        [(.fn, "Fn", "Fn"), (.ctrl, "Ctrl", "Control"), (.alt, "Alt", "Option"), (.shift, "Shift", "Umschalt"), (.cmd, "Cmd", "Command")]
}

/// Tastenkürzel aus Zusatztasten und höchstens einer weiteren Taste. „Ctrl+Alt“ geht also auch.
/// Gespeichert wird die Nummer der Taste. Was darauf steht, hängt von der Tastatur ab, siehe Layout.swift.
public struct Shortcut: Equatable, Sendable, CustomStringConvertible {
    public let mods: Mods
    public let key: Int? // leer: nur Zusatztasten

    public static let dictation = Shortcut([.ctrl, .alt])
    public static let notes = Shortcut([.alt, .cmd], 46) // M
    public static let pasteLast = Shortcut([.ctrl, .cmd], 9) // V
    public static let remember = Shortcut([.ctrl, .cmd], 13) // W

    public init(_ mods: Mods, _ key: Int? = nil) { self.mods = mods; self.key = key }

    public static let functionKeys = [122, 120, 99, 118, 96, 97, 98, 100, 101, 109, 103, 111, 105, 107, 113, 106, 64, 79, 80, 90] // F1 bis F20

    /// Verhindert Kürzel, die normales Tippen stören. Option allein reicht nicht: Damit schreibt man am Mac @ und €.
    /// Fn allein geht, damit tippt man nichts.
    public var usable: Bool {
        guard let key else { return mods.contains(.fn) || Mods.all.filter { mods.contains($0.mod) }.count >= 2 }
        return Self.functionKeys.contains(key) || !mods.isDisjoint(with: [.ctrl, .cmd, .fn])
    }

    public static func parse(_ text: String, _ fallback: Shortcut) -> Shortcut {
        var mods: Mods = [], key: Int?
        for part in text.split(separator: "+") {
            if let m = Mods.all.first(where: { $0.id == part }) { mods.insert(m.mod) } else { key = Int(part) }
        }
        let s = Shortcut(mods, key)
        return s.usable ? s : fallback
    }

    public var description: String { (Mods.all.filter { mods.contains($0.mod) }.map(\.id) + (key.map { ["\($0)"] } ?? [])).joined(separator: "+") }

    /// Für Menschen. label liefert, was auf der Taste steht.
    public func display(_ label: (Int) -> String) -> String {
        let last = key.map { k in Self.functionKeys.firstIndex(of: k).map { "F\($0 + 1)" } ?? label(k) }
        return (Mods.all.filter { mods.contains($0.mod) }.map(\.name) + (last.map { [$0] } ?? [])).joined(separator: " + ")
    }
}
