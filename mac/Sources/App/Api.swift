import Core
import Foundation

struct ApiError: Error {
    let status: Int, message: String
    var loggedOut: Bool { status == 401 }
    /// Lohnt ein neuer Versuch? Status 0 heißt: keine Verbindung.
    var temporary: Bool { status == 0 || status == 401 || status >= 500 }
    static let offline = ApiError(status: 0, message: "Keine Verbindung zum Server.")
    static let address = ApiError(status: 400, message: "Die Adresse stimmt nicht.")
}

struct Transcript {
    var text = "", audio = 0.0
    var tokens: Int?
    var lines: [Sentence]? // nur auf Wunsch
}

/// Ein Eintrag im Verlauf, siehe Aufnahme in web/app/main.py.
struct Entry: Encodable {
    struct Paragraph: Encodable { let at: Double, who: String, text: String }
    struct Times: Encodable { let record, upload, decode, recognize: Double, polish: Double?, output, ahead: Double }
    struct Tokens: Encodable { let recognize, polish_in, polish_out: Int? }
    let text: String, raw: String?, lines: [Paragraph]?
    let audio: Double, parts, bytes: Int
    let times: Times, tokens: Tokens
    let kind, client: String?, name: Bool
}

/// Dieselbe Schnittstelle wie die Website, dadurch derselbe Verlauf.
@MainActor final class Api {
    private let settings: Settings
    private let http: URLSession

    init(_ settings: Settings) {
        self.settings = settings
        let c = URLSessionConfiguration.ephemeral
        c.httpShouldSetCookies = false // das Cookie führen die Einstellungen
        c.httpCookieAcceptPolicy = .never
        c.timeoutIntervalForRequest = 180
        http = URLSession(configuration: c)
    }

    var signedIn: Bool { !settings.server.isEmpty && !settings.cookie.isEmpty }

    private func request(_ method: String, _ path: String, _ body: Data? = nil, type: String = "application/json", timeout: Double = 180) throws -> URLRequest {
        guard let url = URL(string: settings.server + path) else { throw ApiError.address }
        var r = URLRequest(url: url, timeoutInterval: timeout)
        r.httpMethod = method
        r.httpBody = body
        if body != nil { r.setValue(type, forHTTPHeaderField: "Content-Type") }
        if !settings.cookie.isEmpty { r.setValue(settings.cookie, forHTTPHeaderField: "Cookie") }
        return r
    }

    /// Übernimmt ein frisches Cookie und macht aus Fehlern des Servers eine Meldung.
    private func check(_ answer: URLResponse, _ body: () async throws -> Data) async throws {
        guard let answer = answer as? HTTPURLResponse else { throw ApiError.address }
        if let set = answer.value(forHTTPHeaderField: "Set-Cookie"), let found = set.firstMatch(of: /speakling=[^;,\s]{11,}/) { settings.cookie = String(found.0) }
        if (200..<300).contains(answer.statusCode) { return }
        struct Problem: Decodable { let detail: String }
        let detail = try? JSONDecoder().decode(Problem.self, from: await body()).detail
        throw ApiError(status: answer.statusCode, message: detail ?? "Der Server meldet Fehler \(answer.statusCode).")
    }

    private static func translated<T>(_ what: () async throws -> T) async throws -> T {
        do { return try await what() } catch let e as URLError {
            switch e.code {
            case .cancelled: throw CancellationError()
            case .badURL, .unsupportedURL: throw ApiError.address
            default: throw ApiError.offline
            }
        }
    }

    private func send<T: Decodable>(_ method: String, _ path: String, _ body: (any Encodable)? = nil, timeout: Double = 180) async throws -> T {
        let r = try request(method, path, body.map { try JSONEncoder().encode($0) }, timeout: timeout)
        let (data, answer) = try await Self.translated { try await http.data(for: r) }
        try await check(answer) { data }
        guard let result = try? JSONDecoder().decode(T.self, from: data) else { throw ApiError(status: 400, message: "Unter dieser Adresse läuft kein Speakling.") }
        return result
    }

    private struct Fine: Decodable { let ok: Bool }

    func login(server: String, name: String, password: String) async throws {
        var server = server.trimmingCharacters(in: .whitespaces)
        while server.hasSuffix("/") { server.removeLast() }
        if !server.contains("://") { server = "https://" + server }
        guard let url = URL(string: server), let host = url.host(), url.scheme == "https" || url.scheme == "http" && ["localhost", "127.0.0.1", "::1"].contains(host)
        else { throw ApiError(status: 400, message: "Bitte eine Adresse mit https:// angeben.") }
        settings.server = server
        settings.cookie = ""
        let _: Fine = try await send("POST", "/api/login", ["name": name, "password": password])
        try await check()
    }

    /// Prüft die Anmeldung und verlängert sie nebenbei.
    func check() async throws {
        struct Me: Decodable { let name: String, own_password: Bool? }
        let me: Me = try await send("GET", "/api/me")
        settings.name = me.name
        settings.invited = me.own_password == false
    }

    func logout() { settings.cookie = "" }

    /// Gleich wird gesprochen: Verbindung und Server laufen so lange schon an. Klappt es nicht, macht das nichts.
    func warm(polish: Bool) async {
        let _: Fine? = try? await send("POST", "/api/warm?polish=\(polish)", timeout: 15)
    }

    private struct Report: Decodable {
        struct Spoken: Decodable { let start, end: Double, text: String, voice: String? }
        let step: String, ms: Double?, text: String?, tokens: Int?, lines: [Spoken]?, detail: String?, retry: Bool?, reason: String?
    }

    private nonisolated static func body(_ samples: [Float]) async -> Data { Chunker.wav(Chunker.boost(samples)) } // nicht auf dem Oberflächen-Thread

    /// slow meldet, warum der Server länger braucht, siehe Hint.swift.
    func transcribe(_ samples: [Float], lines: Bool, step: (Step, Double) -> Void = { _, _ in }, slow: (String) -> Void = { _ in }) async throws -> Transcript {
        var t = Transcript(audio: Double(samples.count) / Double(Chunker.rate))
        if Chunker.silent(samples) { return t }
        let clock = Stopwatch()
        let r = try request("POST", "/api/transcribe" + (lines ? "?lines=1" : ""), await Self.body(samples), type: "audio/wav")
        return try await Self.translated {
            let (bytes, answer) = try await http.bytes(for: r)
            try await check(answer) { var all = Data(); for try await b in bytes { all.append(b) }; return all }
            for try await line in bytes.lines {
                guard let m = try? JSONDecoder().decode(Report.self, from: Data(line.utf8)) else { continue }
                switch m.step {
                case "received": step(.upload, clock.ms)
                case "decoded": step(.decode, m.ms ?? 0)
                case "slow": if let r = m.reason { slow(r) }
                case "done":
                    step(.recognize, m.ms ?? 0)
                    t.text = m.text ?? ""
                    t.tokens = m.tokens
                    t.lines = m.lines?.map { Sentence(start: $0.start, end: $0.end, text: $0.text, voice: Sentence.direction($0.voice)) }
                    return t
                case "error": throw ApiError(status: m.retry == true ? 500 : 422, message: m.detail ?? "")
                default: break
                }
            }
            try Task.checkCancellation()
            throw ApiError.offline
        }
    }

    func rename(_ id: Int, line: Int, name: String) async throws {
        struct Speaker: Encodable { let line: Int, name: String }
        let _: Fine = try await send("PUT", "/api/recordings/\(id)/speaker", Speaker(line: line, name: name))
    }

    struct Polished: Decodable { let text: String, tokens_in, tokens_out: Int? }

    /// Glättet den Text. Nil heißt: hat nicht geklappt, das Original bleibt.
    func polish(_ text: String) async throws -> Polished? {
        do {
            let p: Polished = try await send("POST", "/api/polish", ["text": text], timeout: 20)
            return p.text.isEmpty ? nil : p
        } catch let e as ApiError where e.status != 501 { // 501: auf dem Server nicht eingerichtet
            Log.write("Glätten: \(e.message)")
            return nil
        }
    }

    /// Nimmt ein Wort ins eigene Wörterbuch auf und liefert es so, wie es dort steht.
    func remember(_ word: String) async throws -> String {
        struct Word: Codable { let word: String }
        let w: Word = try await send("POST", "/api/words", Word(word: word), timeout: 20)
        return w.word
    }

    /// Legt einen Eintrag im Verlauf an oder schreibt ihn fort. Liefert die Nummer.
    func store(_ id: Int?, _ entry: Entry) async throws -> Int {
        struct Stored: Decodable { let id: Int }
        let r: Stored = try await send(id == nil ? "POST" : "PUT", "/api/recordings" + (id.map { "/\($0)" } ?? ""), entry)
        return r.id
    }
}
