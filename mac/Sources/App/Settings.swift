import Core
import Foundation
import Observation
import ServiceManagement

/// Einstellungen in ~/Library/Application Support/Speakling. Das Passwort wird nie gespeichert.
@MainActor @Observable @dynamicMemberLookup final class Settings {
    struct Values: Codable {
        var server = "", name = ""
        var dictationKeys = Shortcut.dictation.description, notesKeys = Shortcut.notes.description
        var behavior = Behavior.holdAndDouble
        var paste = true, polish = true
        /// Dauer je Schritt bleibt in der Anzeige offen. Ein Klick darauf schaltet es um, sonst bleibt sie schlank.
        var details = false
        /// Dasselbe, solange die Maus darauf zeigt.
        var hover = true
        /// Verschobene Anzeigen, siehe Spot.swift. Leer: unten in der Mitte.
        var dictationSpot: [Double]?, notesSpot: [Double]?
        /// Mitschrift während der Notizen zeigen, und wie breit das Fenster zuletzt war.
        var live = true, liveWidth = 0.0
        var notesMicrophone = true, notesSystemAudio = true
        var microphone = "" // Kennung des Geräts, leer: Standard von macOS
    }

    var values: Values { didSet { save() } }
    var cookie: String { didSet { if cookie != oldValue { login.write(cookie) } } }
    @ObservationIgnored private let folder: URL
    @ObservationIgnored private let login: Login

    nonisolated static let folder = URL.applicationSupportDirectory.appending(path: "Speakling")

    init(folder: URL = Settings.folder) {
        self.folder = folder
        login = Login(file: folder.appending(path: "login"))
        values = Self.load(folder)
        cookie = login.read()
    }

    subscript<T>(dynamicMember path: WritableKeyPath<Values, T>) -> T {
        get { values[keyPath: path] }
        set { values[keyPath: path] = newValue }
    }

    var dictation: Shortcut { .parse(values.dictationKeys, .dictation) }
    var notes: Shortcut { .parse(values.notesKeys, .notes) }

    /// Legt Gespeichertes über die Vorgaben: Kommt eine Einstellung neu dazu, bleiben die übrigen erhalten.
    private static func load(_ folder: URL) -> Values {
        func object(_ d: Data?) -> [String: Any] { d.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] } ?? [:] }
        let all = object(try? JSONEncoder().encode(Values())).merging(object(try? Data(contentsOf: folder.appending(path: "settings.json")))) { $1 }
        return (try? JSONSerialization.data(withJSONObject: all)).flatMap { try? JSONDecoder().decode(Values.self, from: $0) } ?? Values()
    }

    private func save() {
        do {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
            try JSONEncoder().encode(values).write(to: folder.appending(path: "settings.json"), options: .atomic)
        } catch { Log.write("Einstellungen: \(error.localizedDescription)") }
    }

    var autostart: Bool {
        get { SMAppService.mainApp.status == .enabled }
        set {
            do { if newValue { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() } }
            catch { Log.write("Autostart: \(error.localizedDescription)") }
        }
    }
}

/// Die Anmeldung, lesbar nur für das eigene Benutzerkonto, wie unter Windows. Nicht im Schlüsselbund: Der hängt an der Signatur
/// und fragt ohne Zertifikat nach jedem neuen Build nach, oder gibt den alten Eintrag nicht mehr frei.
private struct Login {
    let file: URL

    func read() -> String { (try? String(contentsOf: file, encoding: .utf8)) ?? "" }

    func write(_ value: String) {
        try? FileManager.default.removeItem(at: file)
        if value.isEmpty { return }
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        if !FileManager.default.createFile(atPath: file.path, contents: Data(value.utf8), attributes: [.posixPermissions: 0o600]) { Log.write("Anmeldung nicht gespeichert") }
        var (file, noBackup) = (file, URLResourceValues())
        noBackup.isExcludedFromBackup = true
        try? file.setResourceValues(noBackup)
    }
}

/// Kleines Fehlerprotokoll neben den Einstellungen. Enthält nie Gesprochenes.
enum Log {
    private static let queue = DispatchQueue(label: "Protokoll")

    static func write(_ line: String) {
        let text = Date.now.formatted(.iso8601.dateSeparator(.dash).dateTimeSeparator(.space).timeZone(separator: .omitted)) + " " + line + "\n"
        queue.async {
            let file = Settings.folder.appending(path: "log.txt")
            try? FileManager.default.createDirectory(at: Settings.folder, withIntermediateDirectories: true)
            if let size = try? file.resourceValues(forKeys: [.fileSizeKey]).fileSize, size > 200_000 { try? FileManager.default.removeItem(at: file) }
            if let h = try? FileHandle(forWritingTo: file) { _ = try? h.seekToEnd(); try? h.write(contentsOf: Data(text.utf8)) } else { try? Data(text.utf8).write(to: file) }
        }
    }
}

struct Stopwatch: Sendable {
    let start = ContinuousClock.now
    var ms: Double { let d = ContinuousClock.now - start; return Double(d.components.seconds) * 1000 + Double(d.components.attoseconds) / 1e15 }
}
