import AppKit
import Core

@main enum Program {
    @MainActor static func main() {
        #if SELBSTTEST
        Selftest.run()
        #else
        let main = Main(Settings())
        NSApplication.shared.delegate = main
        NSApplication.shared.setActivationPolicy(.accessory) // nur in der Menüleiste
        withExtendedLifetime(main) { NSApplication.shared.run() }
        #endif
    }
}

/// Verbindet Kürzel, Aufnahme, Anzeige und Symbol in der Menüleiste.
@MainActor final class Main: NSObject, NSApplicationDelegate, NSMenuDelegate {
    let settings: Settings
    private let api: Api
    private let keyboard = Keyboard()
    private let lower: Pill, upper: Pill
    private let notice = Notice(), watch = CallWatch()
    private var status: NSStatusItem?
    private var window: SettingsWindow?
    private(set) var live: LiveWindow?
    private(set) var dictation: Session?, notes: Session?
    private var lastText = ""
    private weak var welcomed: Session? // dieses Diktat hat schon geklungen
    private var notesInCall = false // die Notizen enden mit dem Anruf
    private var terminate: (any DispatchSourceSignal)?

    init(_ settings: Settings) {
        self.settings = settings
        api = Api(settings)
        lower = Pill(upper: false, spot: settings.dictationSpot, details: { settings.details }, hover: { settings.hover })
        upper = Pill(upper: true, spot: settings.notesSpot, details: { false }, hover: { false })
        super.init()
        lower.onDetails = { settings.details = $0 }
        lower.onSpot = { settings.dictationSpot = $0 }
        upper.onSpot = { settings.notesSpot = $0 }
        for p in [lower, upper] {
            p.onStop = { [unowned self] s in if s.notes { s.stop() } else { stopDictation() } }
            p.onDiscard = { [unowned self] s in if s === dictation { keyboard.locked { $0.gesture.reset() } }; s.discard() }
            p.onOpen = { [unowned self] in openHistory() }
        }
        connectKeys()
        watch.calls.onStart = { [unowned self] in callStarted($0) }
        watch.calls.onEnd = { [unowned self] in callEnded() }
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = Self.editMenu()
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength), menu = NSMenu()
        item.button?.image = Look.menuIcon(busy: false)
        menu.delegate = self
        item.menu = menu
        status = item

        keyboard.follow()
        watch.follow(settings.calls)
        let timer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [keyboard, watch, settings] _ in MainActor.assumeIsolated { keyboard.follow(); watch.follow(settings.calls) } }
        timer.tolerance = 1
        // build.sh beendet so die alte Fassung, ohne dass eine Aufnahme verloren geht
        signal(SIGTERM, SIG_IGN)
        terminate = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .main)
        terminate?.setEventHandler { NSApp.terminate(nil) }
        terminate?.activate()

        if !api.signedIn || !Access.keyboard || !Access.microphone { showSettings() }
        if api.signedIn { Task {
            do { try await api.check() } catch let e as ApiError where e.loggedOut { signInAgain() } catch { Log.write("Beim Start: \(error)") }
        } }
    }

    /// Noch einmal geöffnet, z. B. über Spotlight.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows: Bool) -> Bool { showSettings(); return false }

    private func connectKeys() {
        func onUi(_ what: @escaping @MainActor () -> Void) -> () -> Void { { DispatchQueue.main.async { MainActor.assumeIsolated(what) } } }
        keyboard.locked {
            $0.gesture.onStart = onUi { [unowned self] in begin(notes: false); welcomeIfMeant() }
            $0.gesture.onContinuous = onUi { [unowned self] in dictation?.keepGoing(); welcome() }
            $0.gesture.onStop = onUi { [unowned self] in dictation?.stop() }
            $0.gesture.onDiscard = onUi { [unowned self] in dictation?.discard() }
        }
        applyShortcuts()
    }

    private func applyShortcuts() {
        func onUi(_ k: Keys, _ what: @escaping @MainActor () -> Void) -> (Shortcut, () -> Void) { (settings[k], { DispatchQueue.main.async { MainActor.assumeIsolated(what) } }) }
        let taps = [onUi(.notes) { [unowned self] in toggleNotes() }, onUi(.pasteLast) { [unowned self] in pasteLast() }, onUi(.remember) { [unowned self] in rememberWord() }]
        let (dictation, behavior) = (settings[.dictation], settings.behavior)
        keyboard.locked { ($0.dictation, $0.taps, $0.gesture.behavior) = (dictation, taps, behavior) }
    }

    /* ---------- Aufnehmen ---------- */

    private func running(_ s: Session?) -> Bool { s?.phase == .recording }

    private func begin(notes asNotes: Bool) {
        if !api.signedIn { keyboard.locked { $0.gesture.reset() }; showSettings(); return }
        let s = Session(api, settings, notes: asNotes) { [unowned self] text, paste in
            lastText = text
            if paste { return await Paster.insert(text) }
            Paster.copy(text)
            return false
        }
        s.onChange = { [unowned self] in show($0) }
        s.onLoggedOut = { [unowned self] in signInAgain() }
        if asNotes { notes = s; notesInCall = watch.calls.current != nil; notice.hide() } else { dictation = s }
        s.start()
        if asNotes, settings.live { showLive() }
        show(s)
    }

    private func show(_ s: Session) {
        if s !== dictation, s !== notes { return } // ein neueres Diktat hat die Anzeige übernommen
        if s.phase == .failed, s === dictation { keyboard.locked { $0.gesture.reset() } }
        if s === welcomed, s.phase != .recording { farewell(s) }
        (s.notes ? upper : lower).update(s)
        if s.notes, s.phase != .gone { live?.update(s) }
        status?.button?.image = Look.menuIcon(busy: running(dictation) || running(notes))
    }

    /* ---------- Töne ---------- */

    /// Erst wenn klar ist, dass ein Diktat gemeint ist: Control+Option+Pfeil in einer anderen App soll nicht klingeln.
    private func welcomeIfMeant() {
        Task {
            try? await Task.sleep(for: .milliseconds(Gesture.holdMin))
            if keyboard.locked({ $0.held }) { welcome() }
        }
    }

    private func welcome() {
        guard let s = dictation, running(s), s !== welcomed else { return }
        welcomed = s
        if settings.sounds { Sound.start() }
        if !settings.mute || running(notes) { return } // im Gespräch sollen die anderen zu hören bleiben
        Task {
            if settings.sounds { try? await Task.sleep(for: .milliseconds(250)) } // der eigene Ton soll noch zu hören sein
            if running(s) { Mute.on() }
        }
    }

    private func farewell(_ s: Session) {
        welcomed = nil
        Mute.off()
        if s.phase != .working || !settings.sounds { return }
        Task { try? await Task.sleep(for: .milliseconds(300)); Sound.stop() } // erst nach dem Nachlauf, sonst käme er mit in die Aufnahme
    }

    /* ---------- Anrufe ---------- */

    private func callStarted(_ app: String) {
        if running(notes) { notesInCall = notes!.milliseconds < 120_000; return } // kurz vorher gestartet: gehören zu diesem Anruf
        if !api.signedIn { return }
        notice.show(CallWatch.name(app).map { "Anruf in \($0)" } ?? "Anruf erkannt", seconds: 20, button: "Notizen starten", run: { [unowned self] in if !running(notes) { begin(notes: true) } })
    }

    private func callEnded() {
        guard running(notes), notesInCall else { notice.hide(); return }
        notesInCall = false
        let s = notes
        notice.show("Anruf beendet, Notizen enden gleich", seconds: 10, button: "Weiter aufnehmen", late: { s?.stop() })
    }

    /* ---------- Letzter Text und Wörterbuch ---------- */

    private func pasteLast() {
        if lastText.isEmpty { notice.show("Es gibt noch keinen Text zum Einsetzen"); return }
        Task { if await !Paster.insert(lastText) { notice.show("Text ist in der Zwischenablage") } }
    }

    private func rememberWord() {
        if !api.signedIn { showSettings(); return }
        Task {
            guard let text = await Paster.selection() else { showSettings(); return } // dort steht, welche Freigabe fehlt
            let word = text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            if word.isEmpty || word.count > 80 { notice.show(word.isEmpty ? "Markier zuerst ein Wort" : "Markier nur ein Wort oder einen Namen"); return }
            do { notice.show("„\(try await api.remember(word))“ gemerkt") } catch {
                if (error as? ApiError)?.loggedOut == true { signInAgain() } else { notice.show((error as? ApiError)?.message ?? "Das hat nicht geklappt") }
            }
        }
    }

    private func showLive() {
        guard let notes else { return }
        if live == nil {
            let l = LiveWindow(settings)
            l.onStop = { $0.stop() }
            l.onCopy = { Paster.copy(Conversation.plain($0.lines, began: $0.began)) }
            l.onRename = { s, line, name in Task { await s.rename(line, name) } }
            l.onOpen = { [unowned self] in openHistory() }
            l.onClosed = { [unowned self] in live = nil }
            l.show()
            live = l
        }
        live?.update(notes)
    }

    private func toggleNotes() { if running(notes) { notes?.stop() } else { begin(notes: true) } }

    private func toggleDictation() {
        if running(dictation) { stopDictation(); return }
        begin(notes: false)
        if running(dictation) { dictation?.keepGoing(); keyboard.locked { $0.gesture.startedOutside() } }
    }

    private func stopDictation() {
        keyboard.locked { $0.gesture.reset() }
        dictation?.stop()
    }

    /* ---------- Menü und Fenster ---------- */

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        func add(_ title: String, _ enabled: Bool = true, _ action: @escaping () -> Void) {
            let i = ActionItem(title, action)
            i.isEnabled = enabled
            menu.addItem(i)
        }
        menu.autoenablesItems = false
        add(running(dictation) ? "Diktat beenden" : "Diktat starten") { [unowned self] in toggleDictation() }
        add(running(notes) ? "Notizen beenden" : "Notizen starten") { [unowned self] in toggleNotes() }
        if running(notes), live == nil { add("Mitschrift zeigen") { [unowned self] in showLive() } }
        add("Letzten Text einsetzen", !lastText.isEmpty) { [unowned self] in pasteLast() }
        add("Letzten Text kopieren", !lastText.isEmpty) { [unowned self] in Paster.copy(lastText) }
        menu.addItem(.separator())
        add("Verlauf öffnen", api.signedIn) { [unowned self] in openHistory() }
        add("Einstellungen …") { [unowned self] in showSettings() }
        menu.addItem(.separator())
        add("Speakling beenden") { NSApp.terminate(nil) }
    }

    private func openHistory() { if let url = URL(string: settings.server) { NSWorkspace.shared.open(url) } }

    private func signInAgain() { api.logout(); showSettings() }

    @discardableResult func showSettings() -> SettingsWindow {
        let w = window ?? SettingsWindow(settings, api, keyboard)
        w.onShortcuts = { [unowned self] in applyShortcuts() }
        w.onOpen = { [unowned self] in openHistory() }
        window = w
        w.show()
        return w
    }

    /// Laufende Aufnahmen werden noch zu Ende gebracht, höchstens 20 Sekunden lang.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        if running(notes) { notes?.stop() }
        if running(dictation) { stopDictation() }
        Mute.offNow()
        func busy() -> Bool { notes?.phase == .working || dictation?.phase == .working }
        if !busy() { return .terminateNow }
        Task {
            for _ in 0..<100 where busy() { try? await Task.sleep(for: .milliseconds(200)) }
            NSApp.reply(toApplicationShouldTerminate: true)
        }
        return .terminateLater
    }

    /// Unsichtbar, aber nötig: Ohne dieses Menü gingen Command+V und Command+W in den eigenen Fenstern nicht.
    static func editMenu() -> NSMenu {
        let bar = NSMenu(), edit = NSMenu(title: "Bearbeiten"), file = NSMenu(title: "Ablage")
        for (title, action, key) in [("Ausschneiden", #selector(NSText.cut(_:)), "x"), ("Kopieren", #selector(NSText.copy(_:)), "c"), ("Einsetzen", #selector(NSText.paste(_:)), "v"), ("Alles auswählen", #selector(NSText.selectAll(_:)), "a")] {
            edit.addItem(withTitle: title, action: action, keyEquivalent: key)
        }
        file.addItem(withTitle: "Schließen", action: #selector(NSWindow.performClose(_:)), keyEquivalent: "w")
        for m in [file, edit] { let i = NSMenuItem(); i.submenu = m; bar.addItem(i) }
        return bar
    }

    #if SELBSTTEST
    var pills: [Pill] { [lower, upper] }
    var noticeForTest: Notice { notice }
    func callForTest(_ app: String?) { if let app { callStarted(app) } else { callEnded() } }
    func followKeyboard() { keyboard.follow() }
    func shortcutsForTest() { applyShortcuts() }
    #endif
}

private final class ActionItem: NSMenuItem {
    private let run: () -> Void

    init(_ title: String, _ run: @escaping () -> Void) {
        self.run = run
        super.init(title: title, action: #selector(go), keyEquivalent: "")
        target = self
    }

    required init(coder: NSCoder) { fatalError("nicht vorgesehen") }

    @objc private func go() { run() }
}
