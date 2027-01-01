#if SELBSTTEST
import AppKit
import AVFoundation
import Core

/// Echter Durchlauf auf einem Mac gegen einen lokalen Server: Tasten, Mikrofon, Computerton, Einsetzen, Verlauf.
/// Nur in Test-Builds (build.sh --selbsttest). Speichert keinen Ton, nur Text und Bilder der eigenen Fenster.
/// Zweites Argument „ton“: nur Aufnahme, Notizen und Mitschrift, stört beim Arbeiten nicht. „tippen“: nur Diktat und Einsetzen, braucht den Fokus.
@MainActor enum Selftest {
    private static let folder = URL(filePath: CommandLine.arguments[1])
    private static let part = CommandLine.arguments.count > 2 ? CommandLine.arguments[2] : ""
    private static var failed = 0
    private static let F13 = 105, F14 = 107, F20 = 90

    private static func say(_ line: String) { print(line); fflush(stdout) }
    private static func check(_ what: String, _ ok: Bool, _ more: String = "") { if !ok { failed += 1 }; say((ok ? "ok      " : "FEHLER  ") + what + (more.isEmpty ? "" : ": " + more)) }

    static func run() {
        let settings = Settings(folder: folder.appending(path: "daten"))
        settings.values = .init()
        settings.dictationKeys = "\(F13)"
        settings.notesKeys = "\(F14)"
        let main = Main(settings)
        NSApplication.shared.setActivationPolicy(.accessory)
        NSApp.mainMenu = Main.editMenu() // sonst nimmt das eigene Testfenster kein Command+V an
        Task {
            do {
                try await signIn(settings)
                check("Freigaben", Access.keyboard && Access.microphone && Access.clipboard, "Bedienungshilfen \(Access.keyboard), Mikrofon \(Access.microphone), Zwischenablage \(Access.clipboard)")
                main.followKeyboard()
                await around(main)
                if part != "tippen" { await sources(); settings.microphone = "computerton"; try await meeting(settings, main) }
                settings.microphone = "computerton" // unabhängig von Raum und Lautstärke
                if part != "ton" { try await typing(settings, main); try await window(settings, main) }
                try await clean(settings)
            } catch { check("Durchlauf", false, "\(error)") }
            say(failed == 0 ? "Selbsttest bestanden." : "\(failed) Fehler.")
            exit(failed == 0 ? 0 : 1)
        }
        NSApplication.shared.run()
    }

    /* ---------- Helfer ---------- */

    private static func post(_ code: Int, _ kind: CGEventType, _ flags: CGEventFlags = []) {
        let e = CGEvent(keyboardEventSource: CGEventSource(stateID: .combinedSessionState), virtualKey: CGKeyCode(code), keyDown: kind == .keyDown)
        e?.type = kind
        e?.flags = flags
        e?.post(tap: .cghidEventTap)
    }

    private static func pause(_ ms: Int) async { try? await Task.sleep(for: .milliseconds(ms)) }
    private static func tap(_ code: Int) async { post(code, .keyDown); await pause(80); post(code, .keyUp) }

    private static func until(_ seconds: Double, _ done: () -> Bool) async -> Bool {
        let clock = Stopwatch()
        while !done(), clock.ms < seconds * 1000 { await pause(20) }
        return done()
    }

    /// Sätze nacheinander, dazwischen eine Sprechpause.
    private struct Sound {
        let players: [AVAudioPlayer]
        var isPlaying: Bool { players.contains(where: \.isPlaying) }
    }

    private static func play(_ names: String...) throws -> Sound {
        let all = try names.map { try AVAudioPlayer(contentsOf: folder.appending(path: $0 + ".wav")) }
        var at = all[0].deviceCurrentTime + 0.5 // schläft der Lautsprecher, fehlte sonst der Anfang
        for p in all {
            p.volume = 0.05 // der Computerton wird vor dem Lautstärkeregler abgegriffen, leise genügt
            p.play(atTime: at)
            at += p.duration + 0.7
        }
        return Sound(players: all)
    }

    private static func picture(_ v: NSView?, _ name: String) {
        guard let v, let b = v.bitmapImageRepForCachingDisplay(in: v.bounds) else { return check("Bild \(name)", false) }
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: b)
        (v.window?.backgroundColor ?? .clear).setFill() // gehört zum Fenster, nicht zum Inhalt
        v.bounds.fill()
        NSGraphicsContext.restoreGraphicsState()
        v.cacheDisplay(in: v.bounds, to: b)
        try? b.representation(using: .png, properties: [:])?.write(to: folder.appending(path: name + ".png"))
    }

    /// Wartet, bis am Mac gerade niemand arbeitet, und holt dann den Tastaturfokus ins Testfenster. Nie in fremde Fenster schreiben:
    /// Los geht es erst, wenn eine harmlose Taste nachweislich hier ankommt.
    private static func quiet(_ w: NSWindow) async throws {
        var arrived = false
        let ear = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { if $0.keyCode == F20 { arrived = true; return nil }; return $0 }
        defer { if let ear { NSEvent.removeMonitor(ear) } }
        for _ in 0..<600 {
            if w.isKeyWindow || CGEventSource.secondsSinceLastEventType(.hidSystemState, eventType: CGEventType(rawValue: ~0)!) > 10 {
                w.makeKeyAndOrderFront(nil)
                await pause(300)
                if w.isKeyWindow {
                    post(F20, .keyDown)
                    post(F20, .keyUp)
                    if await until(1, { arrived }), w.isKeyWindow { return }
                }
                w.orderOut(nil)
            }
            await pause(1000)
        }
        throw ApiError(status: 0, message: "Am Mac wird gearbeitet, Test abgebrochen.")
    }

    /* ---------- Ablauf ---------- */

    /// Beide Quellen getrennt: nur Zeiten und Längen. Nimmt das erste Mikrofon, das nicht stumm ist.
    private static func sources() async {
        var chosen = ""
        for m in Devices.microphones() {
            let clock = Stopwatch(), r = await Task.detached { Recorder(microphone: m.uid, system: false, .full, AsyncStream.makeStream(of: Piece.self).continuation) }.value
            let opened = clock.ms, heard = await until(1) { r.level > 0 }
            say(String(format: "        \(m.name): offen nach %.0f ms, ", opened) + (heard ? String(format: "Ton nach %.0f ms", clock.ms) : "stumm"))
            r.close()
            if heard { chosen = m.uid; break }
        }
        let (stream, feed) = AsyncStream.makeStream(of: Piece.self), mic = chosen
        let r = await Task.detached { Recorder(microphone: mic, system: true, .full, feed) }.value
        let sound = try? play("kurz")
        await pause(2500)
        await r.stop()
        for p in sound?.players ?? [] { p.stop() }
        // Der Computerton muss Sprache sein. Das Mikrofon hört nur den Raum, der darf still sein: Dort zählt, dass ohne Lücken Werte kommen
        for await p in stream { check(p.other ? "Computerton" : "Mikrofon", p.other ? !Chunker.silent(p.samples) : p.samples.count > 32000 && p.samples.count { $0 != 0 } > p.samples.count / 2, String(format: "%.1f s, Spitze %.4f", Double(p.samples.count) / 16000, p.samples.map(abs).max() ?? 0)) }
    }

    private static func typing(_ settings: Settings, _ main: Main) async throws {
        // Bekommt den Tastaturfokus, ohne dass die App nach vorn muss: Das erlaubt macOS Programmen im Hintergrund nicht
        let w = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 700, height: 220), styleMask: [.titled, .nonactivatingPanel], backing: .buffered, defer: false), box = NSTextView(frame: NSRect(x: 0, y: 0, width: 700, height: 220))
        w.title = "Speakling Selbsttest"
        w.isReleasedWhenClosed = false
        w.contentView = box
        w.level = .floating
        w.hidesOnDeactivate = false
        w.center()
        w.makeFirstResponder(box)
        let lower = main.pills[0], board = NSPasteboard.general

        // 1 Halten
        try await quiet(w)
        let before = board.string(forType: .string)?.hashValue
        post(F13, .keyDown)
        await pause(500) // niemand spricht schon beim Drücken, das Gerät muss erst öffnen
        var sound = try play("kurz")
        await pause(1500)
        picture(lower.view, "halten")
        check("Halten: Anzeige da, Fokus bleibt", lower.visible && w.isKeyWindow)
        _ = await until(12) { !sound.isPlaying }
        if !w.isKeyWindow { main.dictation?.discard(); throw ApiError(status: 0, message: "Fokus verloren, Test abgebrochen.") }
        post(F13, .keyUp)
        var stopped = Stopwatch()
        check("Halten: eingesetzt", await until(25) { !box.string.isEmpty } && box.string.hasPrefix("Guten Tag") && box.string.hasSuffix("Fenster stehen. "), String(format: "nach %.0f ms: ", stopped.ms) + box.string)
        await pause(100)
        picture(lower.view, "schlank")
        await pause(700)
        check("Zwischenablage wie vorher", board.string(forType: .string)?.hashValue == before)

        // 2 Doppelt drücken, mit ausführlicher Anzeige, dann verschieben
        settings.details = true
        box.string = ""
        await pause(1500)
        try await quiet(w)
        sound = try play("gespraech1", "gespraech2", "gespraech3") // länger als 12 s: wird schon beim Sprechen erkannt
        await tap(F13); await pause(120); await tap(F13)
        await pause(1500)
        picture(lower.view, "dauer")
        await pause(3500)
        check("Anzeige schrumpft", lower.small)
        picture(lower.view, "klein")
        lower.moveForTest(300, 200)
        check("Verschoben und gemerkt", settings.dictationSpot != nil && w.isKeyWindow)
        lower.resetSpot()
        _ = await until(40) { !sound.isPlaying }
        if !w.isKeyWindow { main.dictation?.discard(); throw ApiError(status: 0, message: "Fokus verloren, Test abgebrochen.") }
        await tap(F13)
        stopped = Stopwatch()
        check("Dauer: eingesetzt", await until(25) { !box.string.isEmpty }, String(format: "nach %.0f ms, davon vorab %.0f ms: ", stopped.ms, main.dictation?.ahead ?? 0) + box.string)
        await pause(300)
        picture(lower.view, "schritte")

        // 3 Kurz antippen darf nichts einsetzen, das übliche Kürzel hält und verwirft bei einer fremden Taste
        box.string = ""
        await pause(300)
        await tap(F13)
        await pause(900)
        check("Antippen ohne Folgen", box.string.isEmpty && main.dictation?.phase == .gone)
        settings.dictationKeys = Shortcut.dictation.description
        main.shortcutsForTest()
        let both: CGEventFlags = [.maskControl, .maskAlternate]
        post(59, .flagsChanged, .maskControl); post(58, .flagsChanged, both)
        await pause(400)
        check("Control + Option nimmt auf", main.dictation?.phase == .recording)
        post(123, .keyDown, both); post(123, .keyUp, both)
        await pause(150)
        check("Pfeiltaste dazu verwirft", main.dictation?.phase == .gone)
        post(58, .flagsChanged, .maskControl); post(59, .flagsChanged)

        // 4 Esc verwirft auch ein längeres Diktat, der letzte Text lässt sich noch einmal einsetzen, ein markiertes Wort merken
        try await quiet(w)
        post(59, .flagsChanged, .maskControl); post(58, .flagsChanged, both)
        await pause(1500)
        await tap(53)
        await pause(150)
        check("Esc verwirft", main.dictation?.phase == .gone && box.string.isEmpty)
        post(58, .flagsChanged, .maskControl); post(59, .flagsChanged)
        await pause(200) // erst muss das Loslassen ankommen, dann gilt das neue Kürzel
        settings.dictationKeys = Shortcut(.fn).description
        main.shortcutsForTest()
        post(63, .flagsChanged, .maskSecondaryFn)
        await pause(1200)
        check("Fn allein nimmt auf", main.dictation?.phase == .recording)
        post(63, .flagsChanged)
        check("Fn loslassen beendet", await until(1) { main.dictation?.phase != .recording })
        _ = await until(10) { main.dictation?.phase != .working } // es war nichts gesagt
        box.string = ""
        func press(_ key: Int) async {
            let flags: CGEventFlags = [.maskControl, .maskCommand]
            post(59, .flagsChanged, .maskControl); post(55, .flagsChanged, flags)
            post(key, .keyDown, flags); post(key, .keyUp, flags)
            post(55, .flagsChanged, .maskControl); post(59, .flagsChanged)
        }
        await press(9)
        check("Letzter Text noch einmal", await until(3) { box.string.contains("Schreiner") }, box.string)
        await pause(600)
        box.string = "Hostinger"
        box.selectAll(nil)
        await press(13)
        check("Markiertes Wort gemerkt", await until(5) { main.noticeForTest.text.contains("gemerkt") }, main.noticeForTest.text)
        w.close()
    }

    /// Notizen nur mit dem Ton des Computers.
    private static func meeting(_ settings: Settings, _ main: Main) async throws {
        let upper = main.pills[1], front = NSWorkspace.shared.frontmostApplication
        settings.notesMicrophone = false
        await tap(F14)
        await pause(800)
        let sound = try play("gespraech1", "gespraech2", "gespraech3")
        check("Mitschrift offen, Fokus bleibt", main.live != nil && NSWorkspace.shared.frontmostApplication == front && !NSApp.isActive)
        let clock = Stopwatch()
        check("Live mitgelesen", await until(12) { main.live?.lines.contains { !$0.draft.isEmpty } == true }, String(format: "nach %.1f s", clock.ms / 1000))
        await pause(2500)
        picture(upper.view, "notizen")
        picture(main.live?.view, "live")
        if let f = main.live?.frame, let a = NSScreen.main?.visibleFrame { check("Mitschrift rechts über die volle Höhe", f.maxX == a.maxX && f.height == a.height, "\(f)") }
        _ = await until(40) { !sound.isPlaying }
        await tap(F14)
        check("Notizen gespeichert", await until(25) { main.notes?.phase == .done }, main.notes?.message ?? "")
        let i = main.live?.lines.firstIndex { $0.person == 1 } ?? 0
        main.live?.rename(i)
        await pause(200)
        picture(main.live?.view, "umbenennen")
        main.live?.newName = "Lars"
        main.live?.endRename(save: true)
        await pause(500)
        picture(main.live?.view, "live-fertig")
        check("Zwei Stimmen, eine benannt", Set(main.live?.lines.map(\.who) ?? []) == ["Person 1", "Lars"], main.live?.lines.map { "\($0.clock) \($0.who): \($0.all)" }.joined(separator: " / ") ?? "")
        if let long = await main.live?.fillForTest() { // 61 Absätze zu je drei Zeilen
            check("Lange Mitschrift", long.height > 61 * 90 && long.atEnd && long.stays, "\(long)")
            await pause(100)
            picture(main.live?.view, "live-lang")
        }
        main.live?.close()
    }

    private static func window(_ settings: Settings, _ main: Main) async throws {
        let s = main.showSettings()
        await pause(500)
        picture(s.view, "einstellungen")
        s.logout()
        await pause(300)
        picture(s.view, "anmelden")
        s.close()
        let file = folder.appending(path: "daten/login").path
        check("Abgemeldet", settings.cookie.isEmpty && !FileManager.default.fileExists(atPath: file))
        try await signIn(settings)
        let rights = try FileManager.default.attributesOfItem(atPath: file)[.posixPermissions] as? Int
        check("Anmeldung gemerkt", Settings(folder: folder.appending(path: "daten")).cookie == settings.cookie && rights == 0o600)
    }

    private static let password = "selbsttest am mac"

    /// Beim ersten Mal mit der Einladung, dann legt der Test sein eigenes Passwort fest. Ohne das bliebe der Verlauf zu.
    private static func signIn(_ settings: Settings) async throws {
        let api = Api(settings)
        do { try await api.login(server: "http://localhost:8091", name: "Selbsttest", password: password) } catch let e as ApiError where e.loggedOut {
            try await api.login(server: "http://localhost:8091", name: "Selbsttest", password: "lokal")
            check("Hinweis auf das eigene Passwort", settings.invited)
            var r = URLRequest(url: URL(string: settings.server + "/api/password")!)
            r.httpMethod = "POST"
            r.httpShouldHandleCookies = false
            r.setValue(settings.cookie, forHTTPHeaderField: "Cookie")
            r.setValue("application/json", forHTTPHeaderField: "Content-Type")
            r.httpBody = try JSONEncoder().encode(["new": password])
            _ = try await URLSession.shared.data(for: r)
            try await api.login(server: "http://localhost:8091", name: "Selbsttest", password: password)
        }
        check("Angemeldet", !settings.invited)
    }

    /// Meldungen und Stummschalten, ohne Tastatur. Der Ton ist danach wieder wie vorher.
    private static func around(_ main: Main) async {
        let n = main.noticeForTest
        main.callForTest("com.apple.Terminal")
        await pause(200)
        check("Anruf: fragt nach Notizen", n.visible && n.button == "Notizen starten", n.text)
        picture(n.view, "anruf")
        main.callForTest(nil)
        check("Anruf vorbei, Frage weg", !n.visible)
        guard let d = Devices.standard(output: true), let before = Devices.muted(d) else { return say("        Ausgabegerät ohne Stummschaltung") }
        Mute.on()
        await pause(200)
        let during = Devices.muted(d)
        Mute.offNow()
        check("Anderer Ton stumm und zurück", during == true && Devices.muted(d) == before)
    }

    /// Prüft den Verlauf und löscht die eigenen Einträge wieder.
    private static func clean(_ settings: Settings) async throws {
        var r = URLRequest(url: URL(string: settings.server + "/api/recordings")!)
        r.httpShouldHandleCookies = false
        r.setValue(settings.cookie, forHTTPHeaderField: "Cookie")
        let (data, _) = try await URLSession.shared.data(for: r)
        try data.write(to: folder.appending(path: "verlauf.json"))
        let text = String(decoding: data, as: UTF8.self)
        let entries = text.components(separatedBy: #""client":"mac""#).count - 1
        check("Verlauf", entries == (part == "ton" ? 1 : part == "tippen" ? 2 : 3) && (part == "tippen" || text.contains(#""kind":"notes""#) && text.contains(#""who":"Lars""#)), "\(entries) Einträge")
        r.url = URL(string: settings.server + "/api/recordings")
        r.httpMethod = "DELETE"
        _ = try await URLSession.shared.data(for: r)
    }
}
#endif
