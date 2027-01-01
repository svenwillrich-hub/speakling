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
    private var status: NSStatusItem?
    private var window: SettingsWindow?
    private(set) var live: LiveWindow?
    private(set) var dictation: Session?, notes: Session?
    private var lastText = ""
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
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.mainMenu = Self.editMenu()
        let item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength), menu = NSMenu()
        item.button?.image = Look.menuIcon(busy: false)
        menu.delegate = self
        item.menu = menu
        status = item

        keyboard.follow()
        let timer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [keyboard] _ in MainActor.assumeIsolated { keyboard.follow() } }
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
            $0.gesture.onStart = onUi { [unowned self] in begin(notes: false) }
            $0.gesture.onContinuous = onUi { [unowned self] in dictation?.keepGoing() }
            $0.gesture.onStop = onUi { [unowned self] in dictation?.stop() }
            $0.gesture.onDiscard = onUi { [unowned self] in dictation?.discard() }
            $0.onNotes = onUi { [unowned self] in toggleNotes() }
        }
        applyShortcuts()
    }

    private func applyShortcuts() {
        let (dictation, notes, behavior) = (settings.dictation, settings.notes, settings.behavior)
        keyboard.locked { ($0.dictation, $0.notes, $0.gesture.behavior) = (dictation, notes, behavior) }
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
        if asNotes { notes = s } else { dictation = s }
        s.start()
        if asNotes, settings.live { showLive() }
        show(s)
    }

    private func show(_ s: Session) {
        if s !== dictation, s !== notes { return } // ein neueres Diktat hat die Anzeige übernommen
        if s.phase == .failed, s === dictation { keyboard.locked { $0.gesture.reset() } }
        (s.notes ? upper : lower).update(s)
        if s.notes, s.phase != .gone { live?.update(s) }
        status?.button?.image = Look.menuIcon(busy: running(dictation) || running(notes))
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
