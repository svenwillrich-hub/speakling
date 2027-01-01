import Core
import SwiftUI

/// Einstellungen. Jede Änderung gilt sofort, einen Speichern-Knopf gibt es nicht.
@MainActor @Observable final class SettingsWindow: NSObject, NSWindowDelegate {
    let settings: Settings
    var server: String
    var name: String
    var password = ""
    private(set) var signedIn: Bool
    private(set) var busy = false
    private(set) var problem = ""
    private(set) var greeted: Date? // die Begrüßung läuft seit
    private(set) var capturing: Keys?
    private(set) var complaint: (which: Keys, text: String)?
    private(set) var microphones: [(uid: String, name: String)] = []
    private(set) var access = (keyboard: true, microphone: true, clipboard: true)
    var autostart: Bool { didSet { if autostart != oldValue { settings.autostart = autostart } } }

    @ObservationIgnored var onShortcuts: () -> Void = {}
    @ObservationIgnored var onOpen: () -> Void = {}
    @ObservationIgnored private let api: Api
    @ObservationIgnored private let keyboard: Keyboard
    @ObservationIgnored private var window: NSWindow?
    @ObservationIgnored private var timer: Timer?

    init(_ settings: Settings, _ api: Api, _ keyboard: Keyboard) {
        (self.settings, self.api, self.keyboard) = (settings, api, keyboard)
        (server, name, signedIn, autostart) = (settings.server, settings.name, api.signedIn, settings.autostart)
    }

    func show() {
        refresh()
        if window == nil {
            let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 560, height: 720), styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
            w.title = "Speakling"
            w.isReleasedWhenClosed = false
            w.contentMinSize = NSSize(width: 480, height: 400)
            w.contentView = NSHostingView(rootView: SettingsView(model: self))
            w.delegate = self
            w.center()
            window = w
            timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.refreshAccess() } } // Häkchen in den Systemeinstellungen zeigen sich sofort
        }
        NSApp.activate()
        window?.makeKeyAndOrderFront(nil)
    }

    /// Meldet die App sich neu an oder ab, soll das Fenster es zeigen.
    func refresh() {
        signedIn = api.signedIn
        autostart = settings.autostart
        microphones = Devices.microphones().map { ($0.uid, $0.name) }
        refreshAccess()
    }

    private func refreshAccess() {
        let now = (keyboard: Access.keyboard, microphone: Access.microphone, clipboard: Access.clipboard)
        if now != access { access = now }
    }

    func windowWillClose(_ notification: Notification) {
        timer?.invalidate()
        endCapture()
        window = nil
    }

    func windowDidResignKey(_ notification: Notification) { endCapture() }

    func login() {
        if [server, name, password].contains(where: { $0.trimmingCharacters(in: .whitespaces).isEmpty }) { problem = "Bitte alle drei Felder ausfüllen."; return }
        (problem, busy) = ("", true)
        Task {
            do { try await api.login(server: server, name: name, password: password); password = ""; greet() }
            catch let e as ApiError { problem = e.message; settings.cookie = "" } catch { problem = "Das hat nicht geklappt." }
            (server, name, signedIn, busy) = (settings.server.isEmpty ? server : settings.server, settings.name.isEmpty ? name : settings.name, api.signedIn, false)
        }
    }

    var greetingLength: Double { settings.invited ? Greeting.longer : Greeting.length }

    /// Anmelden hat geklappt: Das soll niemand übersehen.
    private func greet() {
        let now = Date.now
        greeted = now
        Task {
            try? await Task.sleep(for: .seconds(Greeting.hit))
            if greeted == now, settings.sounds { Sound.welcome() }
            try? await Task.sleep(for: .seconds(greetingLength - Greeting.hit))
            if greeted == now { endGreeting() }
        }
    }

    func endGreeting() { greeted = nil }

    func logout() { api.logout(); signedIn = false }

    /* Tastenkürzel aufnehmen */

    func capture(_ which: Keys) {
        (capturing, complaint) = (which, nil)
        keyboard.locked { $0.capture { s in DispatchQueue.main.async { self.captured(s, which) } } }
    }

    private func endCapture() {
        if capturing == nil { return }
        capturing = nil
        keyboard.locked { $0.capture(nil) }
    }

    private func captured(_ s: Shortcut?, _ which: Keys) {
        capturing = nil
        guard let s else { return }
        if !s.usable { complaint = (which, "Braucht Control, Command oder Fn"); return }
        if Keys.allCases.contains(where: { $0 != which && settings[$0] == s }) { complaint = (which, "Ist schon vergeben"); return }
        settings[which] = s
        onShortcuts()
    }

    #if SELBSTTEST
    var view: NSView? { window?.contentView }
    func close() { window?.close() }
    #endif
}

private struct SettingsView: View {
    @Bindable var model: SettingsWindow
    @Bindable var settings: Settings

    init(model: SettingsWindow) { (self.model, settings) = (model, model.settings) }

    var body: some View {
        Form {
            Section("Konto") { account }
            if model.access != (true, true, true) { Section("Freigaben von macOS") { access } }
            Section("Diktat") {
                keys(.dictation, "Diktieren", settings[.dictation].mods.contains(.fn) ? "Öffnet Fn nebenbei Emojis? Systemeinstellungen, Tastatur: Fn auf „Keine Aktion“ stellen." : "Esc verwirft.")
                Picker("Verhalten", selection: $settings.values.behavior) {
                    Text("Halten, oder doppelt drücken für Dauer").tag(Behavior.holdAndDouble)
                    Text("Nur halten").tag(Behavior.holdOnly)
                    Text("Nur doppelt drücken für Dauer").tag(Behavior.doubleOnly)
                    Text("Einmal drücken startet und beendet").tag(Behavior.toggle)
                }.onChange(of: settings.values.behavior) { model.onShortcuts() }
                keys(.pasteLast, "Letzten Text noch einmal einsetzen", nil)
                keys(.remember, "Markiertes Wort merken", "Kommt in dein Wörterbuch, künftige Diktate schreiben es dann richtig.")
                toggle("Ins aktive Fenster einsetzen", "Sonst liegt der Text nur in der Zwischenablage.", $settings.values.paste)
                toggle("Text glätten", "Entfernt Füllwörter und Versprecher und gibt Diktaten und Notizen kurze Namen. Dafür geht der Text, nie der Ton, an Claude von Anthropic.", $settings.values.polish)
                toggle("Töne am Anfang und Ende", nil, $settings.values.sounds)
                toggle("Anderen Ton stumm schalten", "Musik und Videos schweigen, solange du diktierst. Nicht, während Notizen laufen.", $settings.values.mute)
                toggle("Ausführliche Anzeige", "Zeigt bei jedem Diktat die Dauer je Schritt. Ein Klick auf die Anzeige schaltet das um. Im Verlauf steht sie immer.", $settings.values.details)
                toggle("Details beim Hinzeigen", "Zeigt, woran Speakling gerade arbeitet und warum es dauert, solange die Maus auf der Anzeige liegt.", $settings.values.hover)
            }
            Section {
                keys(.notes, "Starten und beenden", "Einmal drücken startet, noch einmal beendet.")
                toggle("Anrufe erkennen", "Nutzt eine App zugleich Mikrofon und Lautsprecher, fragt Speakling, ob Notizen mitlaufen sollen, und beendet sie nach dem Anruf.", $settings.values.calls)
                toggle("Live mitlesen", "Zeigt den Text in einem Fenster, während gesprochen wird. Wer deinen ganzen Bildschirm sieht, sieht auch dieses Fenster.", $settings.values.live)
                // Eine der beiden Quellen braucht es
                toggle("Ton des Computers", "Andere in Besprechungen, Videos, Sprachnachrichten. Beim ersten Mal fragt macOS um Erlaubnis.", $settings.values.notesSystemAudio)
                    .onChange(of: settings.values.notesSystemAudio) { if !settings.values.notesSystemAudio { settings.values.notesMicrophone = true } }
                toggle("Mikrofon", nil, $settings.values.notesMicrophone)
                    .onChange(of: settings.values.notesMicrophone) { if !settings.values.notesMicrophone { settings.values.notesSystemAudio = true } }
            } header: { Text("Notizen") } footer: { hint("Der Text wächst laufend im Verlauf mit. Sag allen Beteiligten vorher Bescheid und hol ihr Einverständnis.") }
            Section {
                Picker("Mikrofon", selection: $settings.values.microphone) {
                    Text("Standard von macOS").tag("")
                    ForEach(model.microphones, id: \.uid) { Text($0.name).tag($0.uid) }
                    if !settings.values.microphone.isEmpty, !model.microphones.contains(where: { $0.uid == settings.values.microphone }) { Text("Nicht angeschlossen").tag(settings.values.microphone) }
                }
                Toggle("Bei der Anmeldung starten", isOn: $model.autostart)
            } header: { Text("Allgemein") } footer: { hint("Speakling sitzt oben in der Menüleiste. Die Anzeige beim Aufnehmen lässt sich mit der Maus verschieben, ein Doppelklick darauf setzt sie zurück.") }
        }
        .formStyle(.grouped)
        .overlay {
            if let start = model.greeted {
                GreetingView(title: "Willkommen, \(settings.values.name)", hint: settings.values.invited ? "Leg auf der Website dein eigenes Passwort fest, erst dann siehst du deinen Verlauf." : "\(settings[.dictation].display(Layout.label)) drücken und lossprechen",
                             start: start, length: model.greetingLength) { model.endGreeting() }
            }
        }
    }

    @ViewBuilder private var account: some View {
        if model.signedIn {
            LabeledContent {
                Button("Verlauf öffnen") { model.onOpen() }
                Button("Abmelden") { model.logout() }
            } label: { Text("Angemeldet als \(settings.values.name)"); hint(settings.values.invited ? "Leg auf der Website dein eigenes Passwort fest, erst dann siehst du deinen Verlauf." : settings.values.server.replacing("https://", with: "")) }
        } else {
            TextField("Adresse", text: $model.server, prompt: Text("https://"))
            TextField("Dein Name", text: $model.name)
            SecureField("Passwort", text: $model.password).onSubmit { model.login() }
            LabeledContent { Button(model.busy ? "Einen Moment …" : "Anmelden") { model.login() }.buttonStyle(.borderedProminent).keyboardShortcut(.defaultAction).disabled(model.busy) }
                label: { Text(model.problem).foregroundStyle(.red) }
        }
    }

    @ViewBuilder private var access: some View {
        if !model.access.microphone { allow("Mikrofon", "Zum Aufnehmen.") { Task { await Access.allowMicrophone() } } }
        if !model.access.keyboard { allow("Bedienungshilfen", "Für die Tastenkürzel und zum Einsetzen des Texts.") { Access.allowKeyboard() } }
        if !model.access.clipboard { allow("Aus anderen Apps einsetzen", "Damit nach einem Diktat wieder in der Zwischenablage liegt, was vorher darin war. Wähle dort „Erlauben“.") { Access.allowClipboard() } }
    }

    private func allow(_ title: String, _ text: String, _ action: @escaping () -> Void) -> some View {
        LabeledContent { Button("Erlauben …", action: action) } label: { Text(title); hint(text) }
    }

    private func toggle(_ title: String, _ text: String?, _ on: Binding<Bool>) -> some View {
        Toggle(isOn: on) { Text(title); if let text { hint(text) } }
    }

    private func keys(_ which: Keys, _ title: String, _ text: String?) -> some View {
        LabeledContent {
            Button(model.capturing == which ? "Jetzt drücken, Esc bricht ab" : settings[which].display(Layout.label)) { model.capture(which) }.disabled(!model.access.keyboard)
        } label: {
            Text(title)
            if let c = model.complaint, c.which == which { Text(c.text).foregroundStyle(.red) } else if let text { hint(text) }
        }
    }

    private func hint(_ text: String) -> some View { Text(text).font(.callout).foregroundStyle(.secondary) }
}
