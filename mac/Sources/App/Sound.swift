import AppKit
import Core
import CoreAudio

/// Töne am Anfang und Ende eines Diktats und nach dem Anmelden.
@MainActor enum Sound {
    private static let started = NSSound(data: Tone.start), stopped = NSSound(data: Tone.stop), welcomed = NSSound(data: Tone.welcome)
    static func start() { started?.play() }
    static func stop() { stopped?.play() }
    static func welcome() { welcomed?.play() }
}

/// Schaltet den Ton des Computers während eines Diktats stumm, sonst nimmt das Mikrofon die Musik aus dem Lautsprecher mit auf.
/// Was schon stumm war, bleibt es. Geräte ohne Stummschaltung, z. B. manche Bildschirme, spielen weiter.
final class Mute: Sendable {
    private static let queue = DispatchQueue(label: "Stumm", qos: .userInitiated) // der Reihe nach, und nie auf dem Oberflächen-Thread
    private nonisolated(unsafe) static var device: AudioObjectID? // gehört der Queue

    static func on() {
        queue.async {
            guard device == nil, let d = Devices.standard(output: true), Devices.muted(d) == false, Devices.mute(d, true) else { return }
            device = d
        }
    }

    static func off() { queue.async { release() } }

    /// Beim Beenden: kehrt erst zurück, wenn der Ton wieder da ist.
    static func offNow() { queue.sync { release() } }

    private static func release() { if let d = device { _ = Devices.mute(d, false); device = nil } }
}

/// Fragt alle paar Sekunden, welche Apps gerade Ton nutzen, und erkennt daran Anrufe. Hört selbst nichts mit und braucht keine Freigabe.
@MainActor final class CallWatch {
    let calls = Calls()
    private var timer: Timer?
    private let clock = Stopwatch()
    private let queue = DispatchQueue(label: "Anrufe", qos: .utility)

    func follow(_ on: Bool) {
        if on == (timer != nil) { return }
        timer?.invalidate()
        timer = on ? Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.look() } } : nil
        timer?.tolerance = 0.5
    }

    private func look() {
        let inCall = calls.current != nil
        queue.async {
            let apps = inCall || Devices.listening() ? Devices.apps() : [:] // ohne Mikrofon kein Anruf, das spart die lange Abfrage
            DispatchQueue.main.async { MainActor.assumeIsolated { self.calls.see(apps, at: Int(self.clock.ms)) } }
        }
    }

    /// So heißt die App für Menschen. Nil: ein Dienst, mit dem niemand etwas anfangen kann.
    static func name(_ id: String) -> String? {
        if id == "com.apple.avconferenced" { return "FaceTime" }
        if let app = NSRunningApplication.runningApplications(withBundleIdentifier: id).first(where: { $0.activationPolicy == .regular }) { return app.localizedName }
        return NSWorkspace.shared.urlForApplication(withBundleIdentifier: id).map { FileManager.default.displayName(atPath: $0.path).replacing(".app", with: "") }
    }
}
