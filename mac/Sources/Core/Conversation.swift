import Foundation

/// Ein erkannter Satz mit Zeiten in Sekunden. voice ist der Stimmabdruck vom Server, er bleibt im Speicher der App.
public struct Sentence: Sendable {
    public var start, end: Double
    public var text: String
    public var voice: [Float]?
    var other = false // vom Computerton, sonst vom Mikrofon
    var person = -1

    public init(start: Double, end: Double, text: String, voice: [Float]? = nil) {
        (self.start, self.end, self.text, self.voice) = (start, end, text, voice)
    }

    public static func direction(_ base64: String?) -> [Float]? {
        guard let base64, let bytes = Data(base64Encoded: base64) else { return nil }
        return unit(bytes.map { Float(Int8(bitPattern: $0)) })
    }

    public static func unit(_ v: [Float]) -> [Float]? {
        let n = v.reduce(0) { $0 + $1 * $1 }.squareRoot()
        return n == 0 ? nil : v.map { $0 / n }
    }

    var weight: Double { min(8, end - start) }
}

/// Ein Absatz: wer, ab wann, was. draft ist der Teil, der sich noch ändern kann.
public struct Line: Equatable, Sendable {
    public var start: Double
    public var who, text: String, draft = ""
    public var person: Int
    var end = 0.0
    public var all: String { Self.join(text, draft) }
    public var clock: String { String(format: "%d:%02d", Int(start) / 60, Int(start) % 60) }

    /// Uhrzeit des Absatzes, gerechnet ab dem Beginn der Aufnahme.
    public func time(_ began: Date) -> String {
        let t = Calendar.current.dateComponents([.hour, .minute], from: began.addingTimeInterval(start))
        return String(format: "%02d:%02d", t.hour ?? 0, t.minute ?? 0)
    }

    public init(start: Double, who: String, text: String = "", person: Int) { (self.start, self.who, self.text, self.person) = (start, who, text, person) }

    static func join(_ a: String, _ b: String) -> String { a.isEmpty ? b : b.isEmpty ? a : a + " " + b }
}

/// Baut aus Sätzen vom Mikrofon und vom Computerton ein Gespräch in Absätzen. Das Mikrofon ist immer man selbst,
/// im Computerton werden die Stimmen unterschieden. Schwellen gemessen an nachgestellten Gesprächen mit 1 bis 6 Stimmen.
public struct Conversation {
    static let new = 0.4, merge = 0.6, long = 1.5 // Ähnlichkeit für neue Stimme und für doppelte; so lang muss ein Satz sein, um eine neue zu eröffnen
    static let gap = 2.5 // Sekunden Pause, dann neuer Absatz
    static let words = 80 // danach beim nächsten Satz ein neuer Absatz

    let me: String
    var done: [Sentence] = [], drafts: [Sentence] = []
    var names: [Int: String] = [:]
    var voices: [Int: [Float]] = [:]
    var next = 0

    public init(me: String) { self.me = me.trimmingCharacters(in: .whitespaces).isEmpty ? "Ich" : me }

    /// Fertiger Abschnitt. Vorläufiges davor ist damit überholt.
    public mutating func add(other: Bool, until: Double, _ sentences: [Sentence]) {
        drafts.removeAll { $0.other == other && $0.start < until - 0.2 }
        for var s in sentences {
            s.other = other
            if other { s.person = recognize(s, open: true) }
            done.append(s)
        }
        if other { tidy(last: false) }
    }

    public mutating func preview(other: Bool, _ sentences: [Sentence]) {
        drafts.removeAll { $0.other == other }
        for var s in sentences {
            s.other = other
            if other { s.person = recognize(s, open: false) }
            drafts.append(s)
        }
    }

    /// Zum Schluss: Splitter einer Stimme auflösen und fortlaufend nummerieren.
    public mutating func finish() {
        drafts = []
        tidy(last: true)
        var order: [Int] = []
        for s in done.filter(\.other).sorted(by: { $0.start < $1.start }) where !order.contains(s.person) { order.append(s.person) }
        for i in done.indices where done[i].other { done[i].person = order.firstIndex(of: done[i].person)! }
        names = Dictionary(uniqueKeysWithValues: order.enumerated().compactMap { i, old in names[old].map { (i, $0) } })
        voices = [:]
        next = order.count
    }

    public mutating func rename(_ person: Int, _ name: String) {
        let name = name.trimmingCharacters(in: .whitespaces)
        if person >= 0, !name.isEmpty { names[person] = name }
    }

    static func alike(_ a: [Float], _ b: [Float]) -> Double { zip(a, b).reduce(0) { $0 + Double($1.0 * $1.1) } }

    func nearest(_ voice: [Float]) -> Int? {
        var best: (id: Int, value: Double)?
        for id in voices.keys.sorted() {
            let v = Self.alike(voices[id]!, voice)
            if v > best?.value ?? -.infinity { best = (id, v) }
        }
        return best?.id
    }

    mutating func recognize(_ s: Sentence, open: Bool) -> Int {
        let last = done.last(where: \.other)?.person ?? 0
        guard let voice = s.voice else { if open { next = max(next, 1) }; return last } // zu kurz: gehört wohl zum Vorigen
        if let k = nearest(voice), !open || Self.alike(voices[k]!, voice) >= Self.new || s.end - s.start < Self.long { return k }
        if !open { return last }
        // Ohne bekannte Stimme gehört Vorheriges ohne Abdruck zur ersten
        let id = voices.isEmpty ? 0 : next
        next = max(next, id + 1)
        voices[id] = voice
        return id
    }

    mutating func centers() {
        voices = [:]
        for (person, all) in Dictionary(grouping: done.filter { $0.other && $0.voice != nil }, by: \.person) {
            let long = all.filter { $0.end - $0.start >= 1 }, clear = long.isEmpty ? all : long
            var sum = [Float](repeating: 0, count: clear[0].voice!.count)
            for s in clear { for (i, v) in s.voice!.enumerated() { sum[i] += v * Float(s.weight) } }
            voices[person] = Sentence.unit(sum)
        }
    }

    mutating func tidy(last: Bool) {
        centers()
        let ids = voices.keys.sorted()
        for a in ids {
            for b in ids where b > a {
                guard let x = voices[a], let y = voices[b], Self.alike(x, y) >= Self.merge else { continue }
                if let one = names[a], let two = names[b], one != two { continue } // von Hand getrennt benannt
                for i in done.indices where done[i].person == b { done[i].person = a }
                if names[a] == nil { names[a] = names[b] }
                names[b] = nil
                voices[b] = nil
            }
        }
        centers()
        if last {
            let spoken = Dictionary(grouping: done.filter(\.other), by: \.person).mapValues { $0.reduce(0) { $0 + $1.weight } }
            if spoken.values.contains(where: { $0 >= 3 }) { voices = voices.filter { spoken[$0.key]! >= 3 || names[$0.key] != nil } }
        }
        for i in done.indices where done[i].other { if let v = done[i].voice, let n = nearest(v) { done[i].person = n } }
        centers()
    }

    static func bare(_ text: String) -> [Substring] { text.lowercased().split { !$0.isLetter && !$0.isNumber } }

    /// Kommt der Computerton über Lautsprecher und Mikrofon noch einmal, zählt er nur einmal.
    static func echo(_ s: Sentence, _ others: [Sentence]) -> Bool {
        let words = bare(s.text)
        if words.count < 3 { return false }
        let heard = Set(others.filter { $0.start < s.end + 1.5 && $0.end > s.start - 1.5 }.flatMap { bare($0.text) })
        return Double(words.filter(heard.contains).count) >= Double(words.count) * 0.75
    }

    public func lines() -> [Line] {
        let all = done.map { (s: $0, draft: false) } + drafts.map { (s: $0, draft: true) }
        let others = all.map(\.s).filter(\.other)
        var result: [Line] = []
        for (s, draft) in all.filter({ $0.s.other || !Self.echo($0.s, others) }).sorted(by: { $0.s.start < $1.s.start }) {
            let who = !s.other ? me : names[s.person] ?? "Person \(s.person + 1)"
            if let l = result.last, l.who == who, s.start - l.end <= Self.gap, l.all.split(separator: " ").count <= Self.words {} else {
                result.append(Line(start: s.start, who: who, person: s.other ? s.person : -1))
            }
            let i = result.count - 1
            if draft || !result[i].draft.isEmpty { result[i].draft = Line.join(result[i].draft, s.text) } else { result[i].text = Line.join(result[i].text, s.text) }
            result[i].end = max(result[i].end, s.end)
        }
        return result
    }

    /// Als Text. Mit Beginn der Aufnahme steht die Uhrzeit vor jedem Absatz, sonst die Zeit seit dem Start.
    public static func plain(_ lines: [Line], began: Date? = nil) -> String {
        lines.map { l in "\(began.map { l.time($0) } ?? l.clock) \(l.who): \(l.all)" }.joined(separator: "\n\n")
    }
}
