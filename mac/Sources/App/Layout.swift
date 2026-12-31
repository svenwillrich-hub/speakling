import Carbon

/// Was auf den Tasten steht. Die Nummer einer Taste ist überall gleich, die Beschriftung nicht (Z und Y).
@MainActor enum Layout {
    private static let named = [49: "Leertaste", 36: "Eingabe", 48: "Tab", 51: "Rückschritt", 117: "Entfernen", 123: "Links", 124: "Rechts", 125: "Unten", 126: "Oben"]

    static func label(_ code: Int) -> String { named[code] ?? letter(code)?.uppercased() ?? "Taste \(code)" }

    static func code(_ letter: String) -> Int? { (0..<128).first { self.letter($0) == letter } }

    private static func letter(_ code: Int) -> String? {
        guard let source = TISCopyCurrentKeyboardLayoutInputSource()?.takeRetainedValue(), let raw = TISGetInputSourceProperty(source, kTISPropertyUnicodeKeyLayoutData) else { return nil }
        let data = Unmanaged<CFData>.fromOpaque(raw).takeUnretainedValue() as Data
        var dead: UInt32 = 0, length = 0, text = [UniChar](repeating: 0, count: 4)
        let e = data.withUnsafeBytes {
            UCKeyTranslate($0.bindMemory(to: UCKeyboardLayout.self).baseAddress, UInt16(code), UInt16(kUCKeyActionDisplay), 0, UInt32(LMGetKbdType()), OptionBits(kUCKeyTranslateNoDeadKeysMask), &dead, 4, &length, &text)
        }
        let s = String(utf16CodeUnits: text, count: length)
        return e == noErr && s.contains(where: { !$0.isWhitespace && $0.unicodeScalars.first!.value > 32 }) ? s : nil
    }
}
