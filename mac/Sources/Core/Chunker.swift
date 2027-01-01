import Foundation

/// Bei Diktaten auf Wunsch schon in Sprechpausen teilen: Dann ist nach dem Loslassen das meiste fertig.
public enum Cutting: Sendable { case full, pauses, /* Notizen: dazu lange Stille weglassen, denn daraus würde das Modell Wörter erfinden */ talk }

/// Teilt laufenden Ton (16 kHz, Mono) in Abschnitte von höchstens 28 Sekunden, getrennt an der leisesten Stelle.
public final class Chunker {
    public static let rate = 16000
    static let longest = 28 * rate, search = 10 * rate, frame = rate / 5
    static let early = 12 * rate, pause = rate / 2, short = rate / 50 // gemessen: ab 12 s bleibt es so genau wie am Stück, ab 6 s nicht
    static let talkPause = rate * 5 / 2, lead = rate * 3 / 10, settle = 2 * rate

    let emit: ([Float], Double) -> Void // Ton und Beginn in Sekunden
    let cutting: Cutting
    var buffer: [Float] = []

    var recent: [Double] = [] // Lautstärke der letzten 10 Sekunden, daran misst sich in Notizen, was Sprache ist
    var limit = Double.greatestFiniteMagnitude
    var position = 0 // so viele Werte liegen schon vor dem offenen Abschnitt
    var heard = 0    // bis hierhin ist der offene Abschnitt ausgewertet
    var spoken = 0, lastSpoken = 0 // laute Stücke darin, und wo das letzte endet
    var voice = 0.0  // Lautstärke der Stimme, daran misst sich, was eine Pause ist

    /// Zahl der abgegebenen Abschnitte.
    public private(set) var cuts = 0
    public var start: Double { Double(position) / Double(Self.rate) }

    public init(_ cutting: Cutting = .full, emit: @escaping ([Float], Double) -> Void) {
        self.cutting = cutting
        self.emit = emit
        buffer.reserveCapacity(Self.longest + Self.rate)
    }

    public func add(_ samples: [Float]) {
        buffer += samples
        if cutting == .talk { listen() }
        while buffer.count > Self.longest { cut(quietest()) }
        if cutting == .talk { talk(); return }
        if cutting == .full || buffer.count < Self.early { return }
        let loud = loudness().sorted()
        voice = max(voice, loud[loud.count * 9 / 10])
        if spoken(from: buffer.count - Self.pause) == 0 { cut(buffer.count - Self.pause / 2) }
    }

    /// Laut ist, was sich klar vom Grundrauschen abhebt. Gleichmäßiges Rauschen ist nie Sprache.
    func listen() {
        if recent.isEmpty, buffer.count < Self.rate / 2 { return } // erst zuhören, dann urteilen
        let fresh = loudness(from: heard)
        if fresh.isEmpty { return }
        recent = (recent + fresh).suffix(500)
        let sorted = recent.sorted()
        let floor = sorted[sorted.count / 10], top = sorted[sorted.count * 97 / 100]
        limit = top < floor * 3 ? 0.02 : max(0.0015, floor + (top - floor) * 0.12)
        for v in fresh {
            heard += Self.short
            if v > limit { spoken += 1; lastSpoken = heard }
        }
    }

    func talk() {
        let quiet = buffer.count - lastSpoken
        if spoken < 8 {
            if buffer.count >= Self.settle, quiet >= Self.rate, loud(loudness()) < 8 { drop(buffer.count - Self.lead) }
        } else if quiet >= Self.talkPause || (quiet >= Self.pause && buffer.count >= Self.early) {
            trim()
            cut(lastSpoken + Self.lead)
        }
    }

    func loud(_ all: some Sequence<Double>) -> Int { all.reduce(0) { $0 + ($1 > limit ? 1 : 0) } }

    /// Stille vor dem ersten Wort weglassen.
    func trim() {
        let first = (loudness().firstIndex { $0 > limit } ?? 0) * Self.short
        if first > Self.lead { drop(first - Self.lead) }
    }

    func drop(_ count: Int) {
        buffer.removeFirst(count)
        position += count
        heard = max(0, heard - count)
        lastSpoken = max(0, lastSpoken - count)
        spoken = lastSpoken == 0 ? 0 : loud(loudness().prefix(heard / Self.short))
    }

    /// Lautstärke in Stücken von 20 ms.
    func loudness(from: Int = 0) -> [Double] {
        buffer.withUnsafeBufferPointer { b in
            stride(from: from, through: b.count - Self.short, by: Self.short).map { Self.level(b[$0..<$0 + Self.short]) }
        }
    }

    static func energy(_ s: Slice<UnsafeBufferPointer<Float>>) -> Double { var e = 0.0; for v in s { e += Double(v * v) }; return e }
    static func level(_ s: Slice<UnsafeBufferPointer<Float>>) -> Double { (energy(s) / Double(s.count)).squareRoot() }

    func spoken(from: Int) -> Int { let least = max(voice * 0.15, 0.0015); return loudness(from: from).filter { $0 > least }.count }

    /// Kopie des noch offenen Abschnitts, für die Vorschau.
    public func peek() -> [Float] { cutting == .talk && spoken < 8 ? [] : buffer }

    public func flush() {
        // Nach der letzten Pause kam nichts mehr: Aus Rauschen würde das Modell Wörter erfinden
        if cutting == .pauses && cuts > 0 && spoken(from: 0) < 8 || cutting == .talk && spoken < 8 { buffer = [] }
        if cutting == .talk, !buffer.isEmpty { trim() }
        if !buffer.isEmpty { cut(buffer.count) }
    }

    func quietest() -> Int {
        buffer.withUnsafeBufferPointer { b in
            let starts = stride(from: Self.longest - Self.search, through: Self.longest - Self.frame, by: Self.frame)
            return starts.map { (at: $0, energy: Self.energy(b[$0..<$0 + Self.frame])) }.min { $0.energy < $1.energy }!.at + Self.frame / 2
        }
    }

    func cut(_ count: Int) {
        let part = Array(buffer.prefix(count)), at = start
        drop(min(count, buffer.count))
        cuts += 1
        emit(part, at)
    }

    public static func silent(_ s: [Float]) -> Bool { s.count < rate / 4 || !s.contains { abs($0) >= 0.0015 } }

    /// Hebt leise Aufnahmen an, höchstens auf das Zwanzigfache. Lautes bleibt, wie es ist.
    public static func boost(_ s: [Float]) -> [Float] {
        let peak = s.reduce(0) { max($0, abs($1)) }
        if peak == 0 || peak > 0.5 { return s }
        let gain = min(20, 0.7 / peak)
        return s.map { $0 * gain }
    }

    public static func wav(_ s: [Float], _ rate: Int = rate) -> Data {
        var d = Data(capacity: 44 + s.count * 2)
        func int<T: FixedWidthInteger>(_ v: T) { withUnsafeBytes(of: v.littleEndian) { d.append(contentsOf: $0) } }
        d.append(contentsOf: Array("RIFF".utf8)); int(UInt32(36 + s.count * 2)); d.append(contentsOf: Array("WAVEfmt ".utf8)); int(UInt32(16))
        int(UInt16(1)); int(UInt16(1)); int(UInt32(rate)); int(UInt32(rate * 2)); int(UInt16(2)); int(UInt16(16))
        d.append(contentsOf: Array("data".utf8)); int(UInt32(s.count * 2))
        s.map { Int16(max(-1, min(1, $0)) * 32767).littleEndian }.withUnsafeBytes { d.append(contentsOf: $0) }
        return d
    }
}
