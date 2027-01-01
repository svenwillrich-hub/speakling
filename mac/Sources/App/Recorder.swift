import Core
import CoreAudio
import Foundation
import os

/// Ein Abschnitt: Ton, Herkunft und Beginn in Sekunden.
struct Piece: Sendable {
    let samples: [Float]
    let other: Bool // Computerton, sonst Mikrofon
    let start: Double
}

/// Nimmt Mikrofon und auf Wunsch den Ton des Computers auf. Beides bleibt getrennt, so ist klar, wer spricht.
final class Recorder: @unchecked Sendable {
    // So viel darf eine Quelle hinterherhinken, bevor Stille eingesetzt wird. Beim Mikrofon nur im Notfall: Lücken würden Wörter zerschneiden
    private static let late = Chunker.rate * 35 / 100, lateMicrophone = Chunker.rate * 3 / 2

    private let queue = DispatchQueue(label: "Aufnahme", qos: .userInitiated) // Spuren und closed gehören ihr
    private let timer: any DispatchSourceTimer
    private let feed: AsyncStream<Piece>.Continuation
    private let tracks: [Track]
    private var closed = false, beat = 0, silence = Silence()
    private let clock = Stopwatch()
    private let shown = OSAllocatedUnfairLock(initialState: (level: 0.0, stopped: nil as Double?, mute: false))

    let running: Bool // mindestens eine Quelle liefert
    var level: Double { shown.withLock { $0.level } }
    /// Das Mikrofon liefert seit dem Start keinen Ton.
    var mute: Bool { shown.withLock { $0.mute } }
    var milliseconds: Double { shown.withLock { $0.stopped } ?? clock.ms }

    /// microphone: Kennung, leer für das Standardgerät, nil für keins. Öffnet die Geräte und blockiert so lange.
    init(microphone: String?, system: Bool, _ cutting: Cutting, _ feed: AsyncStream<Piece>.Continuation) {
        self.feed = feed
        tracks = (microphone.map { [Track(other: false, wanted: $0, cutting, feed)] } ?? []) + (system ? [Track(other: true, wanted: "", cutting, feed)] : [])
        for t in tracks { t.open() }
        running = tracks.contains(where: \.running)
        timer = DispatchSource.makeTimerSource(queue: queue)
        timer.schedule(deadline: .now() + .milliseconds(50), repeating: .milliseconds(50))
        timer.setEventHandler { [weak self] in self?.pump(last: false) }
        timer.activate()
    }

    /// Je Quelle, was seit dem letzten Abschnitt dazukam, und wie viele Abschnitte es bis dahin gab.
    func peek() -> [(piece: Piece, cuts: Int)] {
        queue.sync { tracks.map { (Piece(samples: $0.chunks.peek(), other: $0.other, start: $0.chunks.start), $0.chunks.cuts) } }
    }

    private func pump(last: Bool) {
        if closed { return }
        // Fehlt einer Quelle Ton, Lücken auffüllen, damit beide Spuren im Takt bleiben
        if tracks.count > 1 {
            let due = Int(clock.ms) * Chunker.rate / 1000, longest = tracks.map(\.written).max()!
            for t in tracks { t.pad(to: last ? longest : due - (t.other ? Self.late : Self.lateMicrophone)) }
        }
        var level = 0.0
        for t in tracks {
            let s = t.take()
            if !s.isEmpty { level = max(level, (s.reduce(0) { $0 + Double($1 * $1) } / Double(s.count)).squareRoot()) }
            if !t.other { silence.hear(s) }
            t.chunks.add(s)
        }
        let mute = tracks.contains { !$0.other } && silence.mute(after: clock.ms)
        shown.withLock { $0.mute = mute }
        if level > 0 { shown.withLock { [level] in $0.level = min(1, level) } }
        beat += 1
        if last { for t in tracks { t.chunks.flush() }; end() } else if beat % 40 == 0 { for t in tracks { t.follow() } } // alle zwei Sekunden
    }

    private func end() {
        closed = true
        timer.cancel()
        feed.finish()
    }

    /// Beendet mit kurzem Nachlauf, damit das letzte Wort nicht abreißt.
    func stop() async {
        try? await Task.sleep(for: .milliseconds(250))
        shown.withLock { [clock] in $0.stopped = $0.stopped ?? clock.ms }
        await withCheckedContinuation { done in
            queue.async { [self] in
                for t in tracks { t.close() }
                pump(last: true)
                done.resume()
            }
        }
    }

    /// Verwirft, was noch nicht abgegeben ist.
    func close() {
        queue.async { [self] in
            for t in tracks { t.close() }
            if !closed { end() }
        }
    }
}

/// Eine Tonquelle. Wechselt mit, wenn macOS ein anderes Standardgerät wählt, z. B. ein Headset.
private final class Track: @unchecked Sendable {
    let other: Bool
    let chunks: Chunker
    private let wanted: String
    private let sound = OSAllocatedUnfairLock(initialState: (buffer: [Float](), written: 0))

    private var proc: AudioDeviceIOProcID?
    private var device = AudioObjectID(0) // davon wird aufgenommen
    private var source = AudioObjectID(0) // danach richtet sich ein Wechsel: beim Computerton das Ausgabegerät
    private var rate = 0.0
    private var tap: SystemSound?

    init(other: Bool, wanted: String, _ cutting: Cutting, _ feed: AsyncStream<Piece>.Continuation) {
        self.other = other
        self.wanted = wanted
        chunks = Chunker(cutting) { feed.yield(Piece(samples: $0, other: other, start: $1)) }
    }

    var running: Bool { proc != nil }
    var written: Int { sound.withLock { $0.written } }

    private func find() -> AudioObjectID? {
        if !wanted.isEmpty, let d = Devices.microphones().first(where: { $0.uid == wanted }) { return d.id } // abgezogen: Standardgerät
        return Devices.standard(output: other)
    }

    func open() {
        guard let source = find() else { return }
        self.source = source
        if other {
            tap = SystemSound()
            guard let tap else { return }
            device = tap.device
        } else { device = source }
        guard let rate = Devices.rate(device) else { return Log.write("Tonquelle ohne Eingang") }
        self.rate = rate

        nonisolated(unsafe) var resampler = Resampler(rate) // nur auf der eigenen Queue benutzt
        let queue = DispatchQueue(label: "Ton", qos: .userInteractive)
        var e = AudioDeviceCreateIOProcIDWithBlock(&proc, device, queue) { [sound] _, input, _, _, _ in
            let result = resampler.process(Self.mono(input))
            sound.withLock { $0.buffer += result; $0.written += result.count }
        }
        if e == noErr { e = AudioDeviceStart(device, proc) }
        if e != noErr { Log.write("Tonquelle: Fehler \(e)"); close() }
    }

    /// Gerät weg, Standard gewechselt oder andere Abtastrate (z. B. Bluetooth im Gesprächsmodus): neu öffnen.
    func follow() {
        guard let now = find(), !running || now != source || Devices.rate(device) != rate else { return }
        close()
        open()
    }

    func close() {
        if let proc { AudioDeviceStop(device, proc); AudioDeviceDestroyIOProcID(device, proc) }
        proc = nil
        tap = nil
    }

    func pad(to samples: Int) {
        sound.withLock { s in
            if s.written >= samples { return }
            s.buffer += [Float](repeating: 0, count: samples - s.written)
            s.written = samples
        }
    }

    func take() -> [Float] { sound.withLock { s in defer { s.buffer = [] }; return s.buffer } }

    /// Mittelt alle Kanäle.
    private static func mono(_ input: UnsafePointer<AudioBufferList>) -> [Float] {
        let buffers = UnsafeMutableAudioBufferListPointer(UnsafeMutablePointer(mutating: input))
        var result: [Float] = [], channels = 0
        for b in buffers {
            let n = Int(b.mNumberChannels)
            guard n > 0, let data = b.mData?.assumingMemoryBound(to: Float.self) else { continue }
            let frames = Int(b.mDataByteSize) / MemoryLayout<Float>.size / n
            if result.isEmpty { result = [Float](repeating: 0, count: frames) }
            for i in 0..<min(frames, result.count) { for c in 0..<n { result[i] += data[i * n + c] } }
            channels += n
        }
        return channels > 1 ? result.map { $0 / Float(channels) } : result
    }
}
