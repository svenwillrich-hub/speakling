import Core
import SwiftUI

/// Kleine Anzeige am unteren Bildschirmrand. Nimmt dem aktiven Fenster nie den Fokus.
@MainActor @Observable final class Pill {
    static let bars = 12

    private(set) var session: Session?
    private(set) var levels = [Double](repeating: 0, count: Pill.bars)
    private(set) var frame = 0
    private(set) var milliseconds = 0.0
    private(set) var small = false
    private(set) var stepClock = Stopwatch()
    private var closed = false // eben zugeklickt: erst beim nächsten Hinzeigen wieder öffnen
    var hover = false { didSet { if !hover { closed = false }; if !hover, !moving { shrink() } } }

    /// Verschoben, nil heißt zurückgesetzt.
    @ObservationIgnored var onSpot: ([Double]?) -> Void = { _ in }
    /// Dauer je Schritt offen lassen oder nicht.
    @ObservationIgnored var onDetails: (Bool) -> Void = { _ in }
    @ObservationIgnored var onStop: (Session) -> Void = { _ in }
    @ObservationIgnored var onDiscard: (Session) -> Void = { _ in }
    @ObservationIgnored var onOpen: () -> Void = {}

    @ObservationIgnored private let upper: Bool
    @ObservationIgnored private let wantsDetails: () -> Bool
    @ObservationIgnored private let wantsHover: () -> Bool
    @ObservationIgnored private var spot: [Double]? // nil: unten in der Mitte
    @ObservationIgnored private let panel = QuietPanel(.borderless, title: "Speakling Anzeige")
    @ObservationIgnored private var host: QuietHost<PillView>!
    @ObservationIgnored private var timer: Timer?
    @ObservationIgnored private var away: Task<Void, Never>?
    @ObservationIgnored private var shown = Stopwatch()
    @ObservationIgnored private var screen: NSScreen? // bleibt während einer Aufnahme derselbe
    @ObservationIgnored private weak var dismissed: Session?
    @ObservationIgnored private var activeStep = -1
    @ObservationIgnored private var grip: (mouse: NSPoint, origin: NSPoint)?
    private var moving: Bool { grip != nil }

    init(upper: Bool, spot: [Double]?, details: @escaping () -> Bool, hover: @escaping () -> Bool) {
        self.upper = upper
        self.spot = spot
        (wantsDetails, wantsHover) = (details, hover)
        host = QuietHost(rootView: PillView(pill: self))
        host.onHover = { [weak self] in self?.hover = $0 }
        panel.contentView = host
        panel.level = .statusBar
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
    }

    var visible: Bool { panel.isVisible }

    func update(_ s: Session) {
        if s !== session {
            levels = levels.map { _ in 0 }
            screen = NSScreen.main // der Bildschirm, an dem gerade gearbeitet wird
            shown = Stopwatch()
            activeStep = -1
        }
        session = s
        away?.cancel()
        if s === dismissed, s.phase == .recording || s.phase == .working || s.phase == .done && !s.notes { return } // ausgeblendet, meldet sich erst zum Schluss
        if s.phase == .gone { hide(); return }
        if s.active != activeStep { activeStep = s.active; stepClock = Stopwatch() }
        shrink()
        if s.phase == .done || s.phase == .failed { leave(after: s.phase == .failed ? 5 : s.notes ? 8 : details ? 4 : 1.2) }
        tick()
        if panel.isVisible { return }
        panel.orderFrontRegardless()
        timer = Timer.scheduledTimer(withTimeInterval: 0.06, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.tick() } }
        timer?.tolerance = 0.01
    }

    private func leave(after seconds: Double) {
        away = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            while self?.hover == true, !Task.isCancelled { try? await Task.sleep(for: .seconds(1)) } // wer hinzeigt, liest noch
            if !Task.isCancelled { self?.hide() }
        }
    }

    private func hide() {
        timer?.invalidate()
        timer = nil
        hover = false
        panel.orderOut(nil)
    }

    /// Bei Notizen sagen die Zeiten wenig, sie laufen nebenher.
    private var steppable: Bool { if let s = session { !s.notes && (s.phase == .working || s.phase == .done) } else { false } }
    var pinned: Bool { wantsDetails() }
    var details: Bool { steppable && !closed && (pinned || hover && wantsHover()) }

    /// Lange Aufnahmen: Nach ein paar Sekunden bleiben nur Punkt und Zeit. Wer hinzeigt, sieht wieder alles.
    private func shrink() {
        let now = session.map { $0.phase == .recording && $0.continuous && !hover && !moving && shown.ms > 4000 } ?? false
        if small != now { small = now }
    }

    private func tick() {
        guard let session else { return }
        frame += 1
        shrink()
        if session.phase == .recording {
            levels = levels.dropFirst() + [min(1, session.level.squareRoot() * 1.9)]
            milliseconds = session.milliseconds
        }
        place()
    }

    private func place() {
        guard !moving, let area = (screen ?? NSScreen.main)?.visibleFrame else { return }
        let size = host.fittingSize, frame = NSRect(origin: Spot.place(area, size, spot, upper: upper), size: size)
        if panel.frame != frame { panel.setFrame(frame, display: true) }
    }

    func drag() {
        let mouse = NSEvent.mouseLocation
        let from = grip ?? (mouse, panel.frame.origin)
        grip = from
        panel.setFrameOrigin(NSPoint(x: from.origin.x + mouse.x - from.mouse.x, y: from.origin.y + mouse.y - from.mouse.y))
    }

    /// Der neue Platz gilt ab jetzt auch für die nächsten Aufnahmen.
    func drop() {
        grip = nil
        let me = panel.frame, middle = NSPoint(x: me.midX, y: me.midY)
        screen = NSScreen.screens.first { $0.frame.contains(middle) } ?? screen
        if let area = screen?.visibleFrame { spot = Spot.from(area, me); onSpot(spot) }
        place()
    }

    func resetSpot() { spot = nil; onSpot(nil); place() }

    func dismiss() { dismissed = session; hide() }

    /// Fertige Notizen öffnen den Verlauf. Beim Diktat bleiben die Einzelheiten offen oder gehen wieder zu.
    func click() {
        if session?.notes == true, session?.phase == .done { onOpen(); hide() } else if steppable {
            closed = pinned
            onDetails(!closed)
        }
    }

    #if SELBSTTEST
    var view: NSView { host }
    func moveForTest(_ x: Double, _ y: Double) { grip = (.zero, panel.frame.origin); panel.setFrameOrigin(NSPoint(x: panel.frame.minX + x, y: panel.frame.minY + y)); drop() }
    #endif
}

struct PillView: View {
    let pill: Pill

    var body: some View {
        if let s = pill.session {
            let shape = RoundedRectangle(cornerRadius: 14)
            VStack(alignment: .leading, spacing: 0) {
                // oben: so bleibt die Zeile am unteren Rand unter der Maus
                if pill.details { StepCard(session: s, clock: pill.stepClock, pulse: pulse, frame: pill.frame, click: pill.hover ? pill.pinned ? "Klicken schließt das wieder" : "Klicken lässt das offen" : "").padding(.init(top: 6, leading: 0, bottom: 4, trailing: 2)) }
                row(s).frame(height: 24) // feste Höhe: nur die Breite ändert sich
            }
            .font(.system(size: 12))
            .foregroundStyle(Look.ink)
            .padding(.init(top: 2, leading: 11, bottom: 2, trailing: 9))
            .background(Look.panel, in: shape)
            .overlay(shape.strokeBorder(Look.line))
            .opacity(0.94)
            .shadow(color: .black.opacity(0.3), radius: 4, y: 1)
            .contentShape(shape)
            .gesture(DragGesture(minimumDistance: 4).onChanged { _ in pill.drag() }.onEnded { _ in pill.drop() })
            .onTapGesture(count: 2) { pill.resetSpot() }
            .onTapGesture { pill.click() }
            .padding(10)
            .fixedSize()
        }
    }

    private var pulse: Double { 0.35 + 0.65 * abs(sin(Double(pill.frame) * 0.1)) }

    @ViewBuilder private func row(_ s: Session) -> some View {
        let recording = s.phase == .recording, working = s.phase == .working, over = pill.hover, small = pill.small
        let trouble = (recording || working) && !s.message.isEmpty
        HStack(spacing: 0) {
            Circle().fill(recording || s.phase == .failed ? Look.red : Look.mint).frame(width: 8, height: 8)
                .opacity(working ? pulse : small ? 0.45 + 0.55 * pill.levels.last! : 1) // auch klein ist zu sehen, dass der Ton ankommt
            if !s.message.isEmpty || recording && s.notes && !small { Text(s.message.isEmpty ? "Notizen" : s.message).fontWeight(.semibold).padding(.leading, 8) }
            if (recording || working) && !small && !trouble { wave(working).padding(.leading, 8) }
            if recording && s.continuous { Text(Duration.milliseconds(pill.milliseconds).formatted(.time(pattern: pill.milliseconds < 3_600_000 ? .minuteSecond : .hourMinuteSecond))).monospacedDigit().padding(.leading, 8).padding(.trailing, 2) }
            if recording && s.continuous && !small { PillButton(icon: "stop.fill", tip: "Beenden") { pill.onStop(s) }.padding(.leading, 6) }
            // Notizen lassen sich hier nicht verwerfen: ein Fehlklick würde ein ganzes Gespräch kosten
            if working && trouble || !s.notes && recording && s.continuous && !small { PillButton(icon: "xmark", tip: "Verwerfen") { pill.onDiscard(s) } }
            // Schließen: Notizen laufen dabei weiter, fertige Diktate verschwinden sofort
            if over, s.notes && recording || s.phase == .done || s.phase == .failed || working && !trouble { PillButton(icon: "minus", tip: "Ausblenden, läuft weiter") { pill.dismiss() } }
        }
    }

    private func wave(_ working: Bool) -> some View {
        HStack(spacing: 2) {
            ForEach(0..<Pill.bars, id: \.self) { i in
                Capsule().fill(Look.mint).frame(width: 2, height: 2 + (working ? 5 * max(0, sin(Double(pill.frame) * 0.25 - Double(i) * 0.55)) : pill.levels[i] * 13))
            }
        }.frame(height: 16)
    }
}

private struct PillButton: View {
    let icon: String, tip: String, action: () -> Void

    var body: some View {
        Button(action: action) { Image(systemName: icon).font(.system(size: 10, weight: .bold)).frame(width: 24, height: 24).contentShape(Circle()) }
            .buttonStyle(Round()).help(tip).accessibilityLabel(tip)
    }

    private struct Round: ButtonStyle {
        func makeBody(configuration: Configuration) -> some View { configuration.label.background(configuration.isPressed ? Look.hover : .clear, in: Circle()) }
    }
}

/// Die sechs Schritte mit ihrer Dauer. Der längste fällt auf: Dort lohnt sich Optimieren.
private struct StepCard: View {
    let session: Session, clock: Stopwatch, pulse: Double, frame: Int, click: String // frame: zeichnet den laufenden Schritt neu

    var body: some View {
        let after = Step.allCases.dropFirst(), slowest = session.phase == .done ? after.max { session.times[$0.rawValue] < session.times[$1.rawValue] } : nil
        VStack(alignment: .leading, spacing: 4) {
            ForEach(Step.allCases, id: \.self) { step in
                let done = step.rawValue < session.active, now = running(step), ms = time(step)
                HStack(spacing: 0) {
                    Circle().fill(done ? Look.mint : .clear).strokeBorder(done || now ? Look.mint : Look.line, lineWidth: 1.5).frame(width: 9, height: 9).opacity(now ? pulse : 1).padding(.trailing, 10)
                    Text(step.name)
                    Spacer(minLength: 28)
                    Text(done && step == .polish && !session.polished ? "aus" : done || now || ms > 0 ? Step.duration(ms) : "–").monospacedDigit() // mehrere Abschnitte: Gemessenes bleibt stehen
                }
                .fontWeight(step == slowest ? .bold : .regular)
                .foregroundStyle(step == slowest ? Look.mint : done || now ? Look.ink : Look.soft)
            }
            Look.line.frame(height: 1).padding(.top, 2)
            HStack { Text("Nach dem Stopp"); Spacer(); Text(Step.duration(max(0, after.reduce(0) { $0 + time($1) } - session.ahead))).monospacedDigit() }.fontWeight(.semibold)
            let look = slowest ?? Step(rawValue: session.active), why = look.map { Hint.text($0.rawValue, ms: time($0), spoken: session.times[0], reason: session.reason) } ?? ""
            if !why.isEmpty { Text(why).foregroundStyle(Look.mint).fixedSize(horizontal: false, vertical: true).padding(.top, 2) }
            if !click.isEmpty { Text(click).font(.system(size: 11)).foregroundStyle(Look.soft).padding(.top, 2) }
        }.frame(width: 230)
    }

    private func running(_ step: Step) -> Bool { step.rawValue == session.active && session.phase == .working }
    private func time(_ step: Step) -> Double { session.times[step.rawValue] + (running(step) ? clock.ms : 0) }
}
