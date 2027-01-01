import CoreGraphics
import Foundation
import Core

// Dieselben Fälle wie in windows/tests, dazu Matcher (Tasten), den es dort nur zusammen mit Windows gibt.
// Ein schlichtes Programm: Die Testwerkzeuge von Apple gibt es nur mit Xcode.

nonisolated(unsafe) var failed = 0
func expect(_ ok: Bool, _ note: String = "", line: Int = #line) {
    if ok { return }
    failed += 1
    print("FEHLER in Zeile \(line) \(note)")
}

/// d = drücken, u = loslassen, x = fremde Taste, t = nur Zeit, jeweils mit Zeitpunkt
for (name, behavior, script, expected) in [
    ("halten", Behavior.holdAndDouble, "d0 u2000", "Start Stopp"),
    ("doppelt, dann beenden", .holdAndDouble, "d0 u100 d250 u350 t9000 d9000 u9100", "Start Dauer Stopp"),
    ("einmal antippen", .holdAndDouble, "d0 u100 t300 t600", "Start Weg"),
    ("antippen, viel später halten", .holdAndDouble, "d0 u100 d5000 u7000", "Start Weg Start Stopp"),
    ("nach dem Beenden geht es weiter", .holdAndDouble, "d0 u100 d200 u300 d5000 u5100 d6000 u8000", "Start Dauer Stopp Start Stopp"),
    ("Kürzel plus Pfeil", .holdAndDouble, "d0 x150 u400 t2000", "Start Weg"),
    ("Taste während langem Diktat", .holdAndDouble, "d0 x3000 u5000", "Start Stopp"),
    ("nur halten", .holdOnly, "d0 u100 d200 u1500", "Start Weg Start Stopp"),
    ("nur doppelt: einmal", .doubleOnly, "d0 u100 t900 d2000 u4000", ""),
    ("nur doppelt", .doubleOnly, "d0 u100 d200 u300 d4000 u4100", "Start Dauer Stopp"),
    ("umschalten", .toggle, "d0 u100 d4000 u4100", "Start Dauer Stopp"),
] {
    let g = Gesture(behavior)
    var log: [String] = []
    record(g) { log.append($0) }
    for step in script.split(separator: " ") {
        let at = Int(step.dropFirst())!
        switch step.first! {
        case "d": g.down(at)
        case "u": g.up(at)
        case "x": g.otherKey(at)
        default: g.tick(at)
        }
    }
    expect(log.joined(separator: " ") == expected, "\(name): \(log)")
}

func record(_ g: Gesture, _ log: @escaping (String) -> Void) {
    g.onStart = { log("Start") }
    g.onContinuous = { log("Dauer") }
    g.onStop = { log("Stopp") }
    g.onDiscard = { log("Weg") }
}

struct Kuerzel {
    let label = { (_: Int) in "M" }

    func lesen() {
        expect(Shortcut.parse("Ctrl+Alt", .notes).display(label) == "Control + Option")
        expect(Shortcut.parse("Alt+Cmd+46", .dictation).display(label) == "Option + Command + M")
        expect(Shortcut.parse("Ctrl+Shift+101", .notes).display(label) == "Control + Umschalt + F9")
        expect(Shortcut.parse("Ctrl+Shift+101", .notes).description == "Ctrl+Shift+101")
        expect(Shortcut.parse("Cmd+0", .notes) == Shortcut(.cmd, 0)) // Taste A hat die Nummer 0
        for s in [Shortcut.dictation, .notes] { expect(s.usable && Shortcut.parse(s.description, Shortcut(.cmd, 1)) == s) }
    }

    func unbrauchbar() {
        expect(Shortcut.parse("46", .dictation) == .dictation)
        expect(Shortcut.parse("", .dictation) == .dictation)
        expect(!Shortcut(.shift, 0).usable)
        expect(!Shortcut(.alt, 37).usable, "Option+L schreibt ein @")
        expect(!Shortcut(.ctrl).usable)
    }
}

struct Tasten {
    let m = Matcher()
    final class Log { var all: [String] = [] }
    let log = Log()

    init() {
        let log = log
        record(m.gesture) { log.all.append($0) }
        m.taps = [(.notes, { log.all.append("Notizen") }), (.pasteLast, { log.all.append("Einsetzen") })]
    }

    func halten() {
        m.modifiers(.ctrl, 0)
        m.modifiers([.ctrl, .alt], 10)
        expect(m.held)
        m.modifiers(.alt, 2000)
        m.modifiers([], 2010)
        expect(log.all == ["Start", "Stopp"] && !m.held)
    }

    func andereAppsBehaltenIhreKuerzel() {
        m.modifiers([.ctrl, .alt], 0)
        expect(!m.key(123, down: true, [.ctrl, .alt], 100)) // Control+Option+Pfeil
        expect(!m.key(123, down: false, [.ctrl, .alt], 150))
        m.modifiers([], 200)
        expect(log.all == ["Start", "Weg"])
        m.modifiers([.ctrl, .alt], 1000)
        m.modifiers([.ctrl, .alt, .cmd], 1050)
        m.modifiers([.ctrl, .alt], 1100) // Loslassen startet nichts
        m.modifiers([], 1150)
        expect(log.all == ["Start", "Weg", "Start", "Weg"])
    }

    func notizen() {
        m.modifiers([.alt, .cmd], 0)
        expect(m.key(46, down: true, [.alt, .cmd], 10))
        expect(m.key(46, down: true, [.alt, .cmd], 500)) // Wiederholung gehört auch uns, löst aber nichts aus
        expect(m.key(46, down: false, [.alt, .cmd], 600))
        expect(log.all == ["Notizen"])
        expect(!m.key(46, down: true, [], 900)) // ein normales M
    }

    func letztenTextEinsetzen() {
        m.modifiers([.ctrl, .cmd], 0)
        expect(m.key(9, down: true, [.ctrl, .cmd], 10) && m.key(9, down: false, [.ctrl, .cmd], 50))
        expect(!m.key(9, down: true, .cmd, 90), "Command+V bleibt, was es ist")
        expect(log.all == ["Einsetzen"])
    }

    func escVerwirft() {
        expect(!m.key(53, down: true, [], 0) && !m.key(53, down: false, [], 10), "ohne Diktat gehört Esc den anderen")
        m.modifiers([.ctrl, .alt], 100)
        expect(m.key(53, down: true, [.ctrl, .alt], 5000) && m.key(53, down: false, [.ctrl, .alt], 5050))
        m.modifiers([], 5100)
        expect(log.all == ["Start", "Weg"])
        m.gesture.startedOutside() // aus dem Menü gestartet
        expect(m.key(53, down: true, [], 6000) && m.key(53, down: false, [], 6050))
        expect(log.all == ["Start", "Weg", "Weg"] && !m.gesture.running)
        m.modifiers([.ctrl, .alt], 7000)
        expect(log.all.last == "Start", "danach geht es normal weiter")
    }

    func fnAllein() {
        m.dictation = Shortcut(.fn)
        expect(m.dictation.usable && Shortcut.parse("Fn", .notes) == m.dictation && m.dictation.display { "\($0)" } == "Fn")
        m.modifiers(.fn, 0)
        m.modifiers([], 2000)
        expect(log.all == ["Start", "Stopp"])
        m.modifiers(.fn, 3000) // Fn+Pfeil ist „an den Anfang“
        expect(!m.key(123, down: true, .fn, 3100) && !m.key(123, down: false, .fn, 3150))
        m.modifiers([], 3200)
        expect(log.all == ["Start", "Stopp", "Start", "Weg"])
        expect(!m.key(123, down: true, .fn, 4000) && !m.key(123, down: false, .fn, 4050), "Pfeile melden Fn, ohne dass es gedrückt ist")
        expect(log.all.count == 4)
    }

    func mitTaste() {
        m.dictation = Shortcut([], 96) // F5
        expect(m.key(96, down: true, .fn, 0)) // so meldet macOS F-Tasten
        expect(m.key(96, down: false, [], 1000))
        expect(log.all == ["Start", "Stopp"])
    }

    func verpasstesLoslassen() {
        _ = m.key(0, down: true, [], 0)
        m.modifiers([.ctrl, .alt], 10)
        expect(log.all.isEmpty)
        m.modifiers([], 20)
        m.forget(except: 1) { _ in false }
        m.modifiers([.ctrl, .alt], 30)
        expect(log.all == ["Start"])
    }

    func aufnehmen() {
        var got: [Shortcut?] = []
        m.capture { got.append($0) }
        m.modifiers(.cmd, 0)
        m.modifiers([.cmd, .shift], 10)
        expect(m.key(2, down: true, [.cmd, .shift], 20))
        expect(m.key(2, down: false, [.cmd, .shift], 30))
        m.modifiers([], 40)
        m.capture { got.append($0) }
        m.modifiers([.ctrl, .alt], 50)
        m.modifiers([], 60)
        m.capture { got.append($0) }
        expect(m.key(53, down: true, [], 70) && m.key(53, down: false, [], 80))
        expect(got == [Shortcut([.cmd, .shift], 2), Shortcut([.ctrl, .alt]), nil])
        expect(log.all.isEmpty)
    }
}

/// Rauschen, das bei jedem Lauf gleich ist.
struct Noise: RandomNumberGenerator {
    var state: UInt64
    mutating func next() -> UInt64 { state = state &* 6364136223846793005 &+ 1442695040888963407; return state ^ (state >> 33) }
}

func speech(_ parts: [(Double, Float)]) -> [Float] {
    var r = Noise(state: 1)
    return parts.flatMap { seconds, loud in (0..<Int(seconds * Double(Chunker.rate))).map { _ in loud == 0 ? 0 : Float.random(in: -loud...loud, using: &r) } }
}

func pieces(_ cutting: Cutting, _ sound: [Float]) -> [(at: Double, sound: [Float])] {
    var all: [(at: Double, sound: [Float])] = []
    let c = Chunker(cutting) { all.append(($1, $0)) }
    for i in stride(from: 0, to: sound.count, by: 800) { c.add(Array(sound[i..<min(i + 800, sound.count)])) }
    c.flush()
    expect(c.cuts == all.count)
    return all
}

func seconds(_ s: [Float]) -> Int { Int((Double(s.count) / Double(Chunker.rate)).rounded(.toNearestOrEven)) }

func abschnitte() {
    let tone = speech([(21, 0.5), (1, 0), (73, 0.5)]), parts = pieces(.full, tone).map(\.sound)
    expect(Array(parts.joined()) == tone, "nichts geht verloren")
    expect(parts.allSatisfy { $0.count <= 28 * Chunker.rate })
    expect((21 * Chunker.rate...22 * Chunker.rate).contains(parts[0].count), "getrennt in der Pause")
    let open = Chunker { _, _ in }
    open.add([Float](repeating: 0, count: 500))
    expect(open.peek().count == 500 && open.peek().count == 500 && open.cuts == 0, "Vorschau lässt den Ton liegen")
}

for (name, sound, expected) in [
    ("Pause trennt", [(13, 0.2), (0.8, 0.005), (2.5, 0.2)], [13, 3]),
    ("kurze Pause trennt nicht", [(13, 0.2), (0.3, 0.005), (2.5, 0.2)], [16]),
    ("vor 12 Sekunden wird nicht getrennt", [(8, 0.2), (0.8, 0.005), (2.1, 0.2)], [11]),
    ("nur Rauschen am Ende fällt weg", [(13, 0.2), (3, 0.005)], [13]),
    ("letztes kurzes Wort bleibt", [(13, 0.2), (0.8, 0.005), (0.3, 0.15), (0.4, 0.005)], [13, 1]),
    ("kurzes Diktat bleibt ganz", [(1, 0.2), (1, 0.005)], [2]),
    ("lauter Raum trennt nicht", [(13, 0.2), (1, 0.06), (4, 0.2)], [18]),
] as [(String, [(Double, Float)], [Int])] {
    let got = pieces(.pauses, speech(sound)).map { seconds($0.sound) }
    expect(got == expected, "\(name): \(got)")
}

for (name, sound, expected) in [
    ("nur Rauschen", [(40, 0.005)], ""),
    ("nur Stille", [(40, 0)], ""),
    ("Beiträge", [(10, 0.002), (3, 0.2), (20, 0.002), (4, 0.2), (6, 0.002)], "10+4 33+5"),
    ("Beiträge aus der Stille", [(10, 0), (3, 0.2), (20, 0), (4, 0.2), (0.4, 0)], "10+4 33+5"),
    ("sofort gesprochen", [(3, 0.2), (3, 0.004)], "0+3"),
    ("Pause nach 12 Sekunden", [(13, 0.2), (0.8, 0.003), (2.5, 0.2)], "0+13 14+3"),
] as [(String, [(Double, Float)], String)] {
    let got = pieces(.talk, speech(sound)).map { "\(Int($0.at.rounded(.toNearestOrEven)))+\(seconds($0.sound))" }
    expect(got.joined(separator: " ") == expected, "Notizen, \(name): \(got)")
}

struct Gespraech {
    func voice(_ who: Int) -> [Float] {
        var r = Noise(state: UInt64(who + 7))
        return Sentence.unit((0..<32).map { ($0 == who ? 1 : 0) + Float.random(in: -0.1...0.1, using: &r) })!
    }
    func say(_ at: Double, _ text: String, _ voice: [Float]? = nil, _ seconds: Double = 2) -> Sentence { Sentence(start: at, end: at + seconds, text: text, voice: voice) }
    func show(_ c: Conversation) -> [String] { c.lines().map { "\($0.clock) \($0.who): \($0.text)\($0.draft.isEmpty ? "" : "~" + $0.draft)" } }

    func absaetze() {
        var talk = Conversation(me: "Sven")
        talk.add(other: true, until: 10, [say(0, "Guten Morgen.", voice(1)), say(2.2, "Fangen wir an?", voice(1)), say(4.5, "Ja gern.", voice(2))])
        talk.preview(other: false, [say(7, "Ich auch")])
        expect(show(talk) == ["0:00 Person 1: Guten Morgen. Fangen wir an?", "0:04 Person 2: Ja gern.", "0:07 Sven: ~Ich auch"])
        talk.add(other: false, until: 9, [say(7, "Ich auch.")])
        talk.add(other: true, until: 80, [say(65, "Dann los.", voice(1)), say(67.1, "Hm.", nil, 0.3), say(75, "Erstens, ja genau.", voice(1))])
        talk.rename(0, "Lars")
        expect(show(talk) == ["0:00 Lars: Guten Morgen. Fangen wir an?", "0:04 Person 2: Ja gern.", "0:07 Sven: Ich auch.", "1:05 Lars: Dann los. Hm.", "1:15 Lars: Erstens, ja genau."])
        talk.add(other: false, until: 90, [say(75.3, "erstens ja genau"), say(80, "Nein, zweitens bitte.")])
        expect(show(talk).last == "1:20 Sven: Nein, zweitens bitte." && talk.lines().count == 6, "Echo zählt nicht doppelt")
        expect(Conversation.plain(talk.lines()).hasPrefix("0:00 Lars: Guten Morgen. Fangen wir an?\n\n0:04"))
        let began = Calendar.current.date(from: DateComponents(year: 2026, month: 1, day: 1, hour: 23, minute: 58, second: 55))!
        expect(Conversation.plain([talk.lines()[3]], began: began) == "00:00 Lars: Dann los. Hm.", "Uhrzeit statt Laufzeit")
    }

    func dreiStimmen() {
        var many = Conversation(me: "")
        for i in 0..<60 { many.add(other: true, until: Double(i) * 4 + 4, [say(Double(i) * 4, "Satz.", i == 20 ? voice(9) : voice(i % 3), i == 20 ? 1.6 : 3)]) }
        many.finish()
        expect(Set(many.lines().map(\.who)) == ["Person 1", "Person 2", "Person 3"], "Splitter aufgelöst")
    }

    func abdruck() { expect(Sentence.direction(Data([0, 0x81]).base64EncodedString()) == [0, -1]) }
}

func ton() {
    expect(Chunker.wav([Float](repeating: 0, count: 100)).count == 244)
    expect(Chunker.wav([0, 1, -1]).suffix(6) == Data([0, 0, 0xFF, 0x7F, 0x01, 0x80]))
    expect(Chunker.boost([0.1, -0.05])[0] == 0.7)
    expect(Chunker.boost([0.015625])[0] == 0.3125, "höchstens zwanzigfach")
    expect(Chunker.boost([0.9])[0] == 0.9)
    expect(Chunker.silent([Float](repeating: 0, count: Chunker.rate)))
}

/// Ein Ton von 1 kHz muss gleich laut bleiben, einer von 11 kHz darf nicht als falscher Ton auftauchen.
for rate in [48000, 44100, 96000, 24000, 16000, 8000] {
    func loud(_ hz: Double) -> Double {
        var r = Resampler(Double(rate)), o: [Float] = []
        for b in 0..<100 { o += r.process((b * rate / 100..<(b + 1) * rate / 100).map { Float(sin(2 * .pi * hz * Double($0) / Double(rate))) }) }
        if hz == 1000 { expect(abs(o.count - Chunker.rate) < 60) }
        let part = o.dropFirst(500).prefix(14000)
        return (part.reduce(0) { $0 + Double($1 * $1) } / Double(part.count) * 2).squareRoot()
    }
    expect(abs(loud(1000) - 1) < 0.02)
    if rate > 22000 { expect(loud(11000) < 0.01) }
}

func platz() {
    let screen = CGRect(x: 0, y: 0, width: 1920, height: 1000), small = CGSize(width: 120, height: 40)
    expect(Spot.place(screen, small, nil, upper: false) == CGPoint(x: 900, y: 0))
    expect(Spot.place(screen, small, nil, upper: true) == CGPoint(x: 900, y: 30))
    let second = CGRect(x: 1920, y: 0, width: 2560, height: 1400)
    let spot = Spot.from(second, CGRect(origin: CGPoint(x: 3000, y: 200), size: small))
    expect(Spot.place(second, small, spot, upper: false) == CGPoint(x: 3000, y: 200), "bleibt, wo sie hingezogen wurde")
    expect(Spot.place(second, CGSize(width: 200, height: 40), spot, upper: false) == CGPoint(x: 2960, y: 200), "wächst um die Mitte")
    expect(Spot.place(screen, small, [1.2, -0.5], upper: false) == CGPoint(x: 1800, y: 0), "bleibt auf dem Schirm")
}

func stille() {
    var s = Silence()
    s.hear([0, 0])
    expect(!s.mute(after: 1900) && s.mute(after: 2000))
    s.hear([0, 0.0001])
    expect(!s.mute(after: 9000), "Rauschen genügt")
}

func anrufe() {
    let c = Calls()
    var log: [String] = []
    c.onStart = { log.append($0) }
    c.onEnd = { log.append("Ende") }
    let video = Calls.Use(hears: false, speaks: true), nachricht = Calls.Use(hears: true, speaks: false), anruf = Calls.Use(hears: true, speaks: true)
    for t in stride(from: 0, to: 20000, by: 2000) { c.see(["Film": video, "Chat": nachricht], at: t) }
    expect(log.isEmpty, "weder Video noch Sprachnachricht")
    c.see(["Film": anruf], at: 20000)
    c.see([:], at: 22000)
    c.see(["Film": anruf], at: 24000)
    expect(log.isEmpty, "zu kurz")
    for t in stride(from: 26000, through: 30000, by: 2000) { c.see(["Film": anruf, "Anderes": video], at: t) }
    expect(log == ["Film"] && c.current == "Film")
    c.see(["Film": video], at: 90000) // stumm geschaltet
    c.see([:], at: 92000)
    c.see(["Film": nachricht], at: 95000)
    c.see(["Anderes": anruf], at: 100000)
    expect(log == ["Film"])
    c.see([:], at: 101000)
    expect(log == ["Film", "Ende"] && c.current == nil)
    expect(Calls.family("com.google.Chrome.helper") == "com.google.Chrome" && Calls.family("us.zoom.xos") == "us.zoom.xos")
}

func toene() {
    for t in [Tone.start, Tone.stop] { expect(abs(t.count - 44 - 2 * Int(0.14 * 44100)) < 5 && t.prefix(4) == Data("RIFF".utf8), "\(t.count)") }
    expect(Tone.start != Tone.stop)
}

stille()
anrufe()
toene()

/// Warum dauert es? Nur, wenn es wirklich länger dauert als üblich.
func hinweise() {
    for (name, step, ms, spoken, reason, expected) in [
        ("normal: kein Hinweis", 3, 900, 8000, nil, ""),
        ("langes Diktat ist kein Problem", 3, 7757, 74000, nil, ""),
        ("nach langer Pause", 3, 20447, 11000, "cold", "Der Server war länger unbenutzt und läuft erst an."),
        ("kalt, aber trotzdem schnell", 3, 900, 8000, "cold", ""),
        ("jemand ist vorher dran", 3, 5000, 8000, "busy", "Der Server hat noch eine andere Aufnahme erkannt."),
        ("ausgelastet", 3, 5000, 8000, nil, "Der Server ist ausgelastet."),
        ("Netz", 1, 5000, 8000, "cold", "Die Verbindung zum Server ist langsam."),
        ("Glätten normal", 4, 1700, 74000, "cold", ""),
        ("Glätten hängt", 4, 5000, 8000, nil, "Claude antwortet langsam. Klappt es nicht, bleibt der Originaltext."),
        ("Einsetzen", 5, 9000, 0, nil, ""),
    ] as [(String, Int, Double, Double, String?, String)] {
        let got = Hint.text(step, ms: ms, spoken: spoken, reason: reason)
        expect(got == expected, "\(name): \(got)")
    }
}

/// Begrüßung: beginnt und endet unsichtbar, dazwischen sitzt alles an seinem Platz.
func begruessung() {
    expect(Greeting.cover(0, 3) == 0 && Greeting.cover(1.5, 3) == 1 && Greeting.cover(3, 3) < 1e-9, "blendet ein und aus")
    expect(Greeting.disc(0) == 0 && Greeting.disc(0.4) > 1.05 && abs(Greeting.disc(2) - 1) < 1e-9, "Scheibe federt und steht")
    expect(Greeting.bar(0.3, 1) > 0.3 && Greeting.tick(0.3) == 0 && Greeting.bar(2, 1) == 0 && Greeting.tick(2) == 1, "aus Balken wird Häkchen")
    expect(Greeting.wave(1.1, 0) > Greeting.wave(1.1, 1) && Greeting.wave(1.1, 2) == 0 && Greeting.wave(3, 2) == 1, "Wellen nacheinander")
    expect(Greeting.text(2, 0) == 1 && Greeting.text(2, 1) == 1 && Greeting.spark(2) == 1, "Text bleibt stehen")
}

begruessung()
hinweise()
abschnitte()
ton()
platz()
Kuerzel().lesen()
Kuerzel().unbrauchbar()
for test in [Tasten.halten, Tasten.andereAppsBehaltenIhreKuerzel, Tasten.notizen, Tasten.letztenTextEinsetzen, Tasten.escVerwirft, Tasten.fnAllein, Tasten.mitTaste, Tasten.verpasstesLoslassen, Tasten.aufnehmen] { test(Tasten())() }
for test in [Gespraech.absaetze, Gespraech.dreiStimmen, Gespraech.abdruck] { test(Gespraech())() }

print(failed == 0 ? "Alle Tests bestanden." : "\(failed) Fehler.")
exit(failed == 0 ? 0 : 1)
