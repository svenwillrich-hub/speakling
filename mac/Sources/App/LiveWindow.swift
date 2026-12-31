import Core
import SwiftUI

/// Farben der Mitschrift, hell wie die Website.
private enum Paper {
    static let panel = Look.color(0xF3F6F5), line = Look.color(0xCFDAD6), ink = Look.color(0x10211E), soft = Look.color(0x586B67), red = Look.color(0xB3301B)
    static let voices = [0x0B6E5F, 0x2F5FA8, 0xA34A12, 0x7A4BB0, 0xA8326B, 0x5D6612].map(Look.color)
}

/// Mitschrift während der Notizen, rechts über die volle Höhe. Fester Text ist dunkel, was sich noch ändern kann, blasser.
@MainActor @Observable final class LiveWindow: NSObject, NSWindowDelegate {
    private(set) var session: Session?
    private(set) var lines: [Line] = []
    private(set) var copied = false
    private(set) var seconds = 0
    /// Absatz, dessen Sprecher gerade einen Namen bekommt.
    private(set) var renaming: Int?
    var newName = ""

    @ObservationIgnored var onStop: (Session) -> Void = { _ in }
    @ObservationIgnored var onCopy: (Session) -> Void = { _ in }
    @ObservationIgnored var onRename: (Session, Line, String) -> Void = { _, _, _ in }
    @ObservationIgnored var onOpen: () -> Void = {}
    @ObservationIgnored var onClosed: () -> Void = {}

    @ObservationIgnored private let settings: Settings
    @ObservationIgnored private let panel = QuietPanel([.titled, .closable, .resizable], title: "Speakling Mitschrift")
    @ObservationIgnored private let scroll = NSScrollView()
    @ObservationIgnored private var timer: Timer?
    @ObservationIgnored private var opened = 0.0

    init(_ settings: Settings) {
        self.settings = settings
        super.init()
        let rows = QuietHost(rootView: LiveRows(live: self)), foot = QuietHost(rootView: LiveFoot(live: self)), all = NSView()
        rows.sizingOptions = [] // die Höhe meldet LiveRows, sie hängt von der Breite ab
        rows.autoresizingMask = .width
        foot.sizingOptions = .intrinsicContentSize // der Inhalt bestimmt nie die Größe des Fensters
        foot.setContentHuggingPriority(.init(1), for: .horizontal)
        foot.setContentCompressionResistancePriority(.init(1), for: .horizontal)
        scroll.contentView = TopDown()
        scroll.documentView = rows
        scroll.hasVerticalScroller = true
        scroll.drawsBackground = false
        scroll.setAccessibilityLabel("Mitschrift")
        for v in [scroll, foot] { v.translatesAutoresizingMaskIntoConstraints = false }
        all.addSubview(scroll)
        all.addSubview(foot)
        NSLayoutConstraint.activate([
            scroll.topAnchor.constraint(equalTo: all.topAnchor), scroll.leadingAnchor.constraint(equalTo: all.leadingAnchor), scroll.trailingAnchor.constraint(equalTo: all.trailingAnchor),
            foot.topAnchor.constraint(equalTo: scroll.bottomAnchor), foot.leadingAnchor.constraint(equalTo: all.leadingAnchor), foot.trailingAnchor.constraint(equalTo: all.trailingAnchor), foot.bottomAnchor.constraint(equalTo: all.bottomAnchor),
        ])
        panel.contentView = all
        panel.contentMinSize = NSSize(width: 320, height: 180)
        panel.level = .floating
        panel.appearance = NSAppearance(named: .aqua)
        panel.backgroundColor = NSColor(Paper.panel)
        panel.titlebarAppearsTransparent = true
        panel.delegate = self
        timer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.count() } }
    }

    func show() {
        if let area = NSScreen.main?.visibleFrame { // der Bildschirm, an dem gerade gearbeitet wird
            let width = min(settings.liveWidth > 0 ? settings.liveWidth : min(max(area.width * 0.3, 420), 640), area.width)
            panel.setFrame(NSRect(x: area.maxX - width, y: area.minY, width: width, height: area.height), display: false)
        }
        opened = panel.frame.width
        panel.orderFrontRegardless()
    }

    func update(_ s: Session) {
        if s !== session { session?.watched = false; session = s; renaming = nil }
        s.watched = true
        count()
        if renaming != nil || lines == s.lines { return } // nicht unter den Fingern umbauen
        lines = s.lines
        copied = false
    }

    /// Die Absätze brauchen jetzt so viel Platz. Wer zurückgeblättert hat, bleibt dort, sonst geht es mit ans Ende.
    fileprivate func resize(_ height: Double) {
        let clip = scroll.contentView, rows = scroll.documentView!, follow = clip.bounds.maxY >= rows.frame.height - 30
        rows.setFrameSize(NSSize(width: clip.bounds.width, height: height))
        if follow { clip.scroll(to: NSPoint(x: 0, y: max(0, height - clip.bounds.height))) }
        scroll.reflectScrolledClipView(clip)
    }

    private func count() { if let session { seconds = Int(session.milliseconds / 1000) } }

    func copy() { if let session { onCopy(session); copied = true } }

    func rename(_ i: Int) {
        if lines[i].person < 0 || renaming != nil { return }
        newName = lines[i].who
        renaming = i
        panel.makeKey() // nur dieses Fenster, das aktive Programm bleibt es
    }

    func endRename(save: Bool) {
        guard let i = renaming, let session else { return }
        renaming = nil
        let name = newName.trimmingCharacters(in: .whitespaces)
        if save, !name.isEmpty, name != lines[i].who { onRename(session, lines[i], String(name.prefix(60))) } else { update(session) }
    }

    func windowWillClose(_ notification: Notification) {
        timer?.invalidate()
        session?.watched = false
        if abs(panel.frame.width - opened) >= 2 { settings.liveWidth = panel.frame.width }
        onClosed()
    }

    func close() { panel.close() }

    #if SELBSTTEST
    var view: NSView { panel.contentView! }
    var frame: NSRect { panel.frame }
    /// Füllt das Fenster mit einem langen Gespräch: Ist die Höhe richtig, steht die letzte Zeile am Ende, und wer blättert, bleibt dort.
    func fillForTest() async -> (height: Double, atEnd: Bool, stays: Bool) {
        let clip = scroll.contentView, rows = scroll.documentView!
        lines = (0..<60).map { Line(start: Double($0) * 20, who: "Person \($0 % 3 + 1)", text: String(repeating: "Ein Satz, der erst nach mehreren Zeilen endet. ", count: 5), person: $0 % 3) }
        try? await Task.sleep(for: .milliseconds(300))
        let atEnd = abs(clip.bounds.maxY - rows.frame.height) < 1
        clip.scroll(to: NSPoint(x: 0, y: 500))
        lines.append(lines[0])
        try? await Task.sleep(for: .milliseconds(300))
        let stays = clip.bounds.minY == 500
        clip.scroll(to: .zero)
        return (rows.frame.height, atEnd, stays)
    }
    #endif
}

/// Zählt von oben, sonst verrutscht kurzer Text, sobald ein Eingabefeld den Fokus bekommt.
private final class TopDown: NSClipView { override var isFlipped: Bool { true } }

private struct LiveRows: View {
    let live: LiveWindow

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            ForEach(live.lines.indices, id: \.self) { i in
                LiveRow(line: live.lines[i], live: live, index: i, renaming: live.renaming == i)
            }
            if let s = live.session, s.phase == .recording { Listening(ready: s.began != nil) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.horizontal, 18)
        .padding(.vertical, 14)
        .fixedSize(horizontal: false, vertical: true)
        .onGeometryChange(for: Double.self) { $0.size.height } action: { live.resize($0) }
        .frame(maxHeight: .infinity, alignment: .top)
    }
}

/// Drei Punkte, die nacheinander aufleuchten, solange zugehört wird.
private struct Listening: View {
    let ready: Bool
    @Environment(\.accessibilityReduceMotion) private var still

    var body: some View {
        HStack(spacing: 9) {
            Text(ready ? "Ich höre zu" : "Gleich geht es los").font(.system(size: 14)).foregroundStyle(Paper.soft)
            Image(systemName: "ellipsis").font(.system(size: 22, weight: .heavy)).foregroundStyle(Paper.red)
                .symbolEffect(.variableColor.iterative, options: .repeating, isActive: !still).accessibilityHidden(true)
        }
    }
}

/// Ein Absatz: darüber Name und Zeit, darunter der Text.
private struct LiveRow: View {
    let line: Line, live: LiveWindow, index: Int, renaming: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack(spacing: 9) {
                if renaming { NameField(live: live, old: line.who) } else if line.person < 0 { name } else {
                    Button { live.rename(index) } label: { name }.buttonStyle(.plain).help("Klicken und Namen eingeben").accessibilityHint("Namen eingeben")
                }
                Text(live.session?.began.map { line.time($0) } ?? line.clock).font(.system(size: 13)).foregroundStyle(Paper.soft).monospacedDigit()
            }
            (Text(line.text) + Text(line.text.isEmpty || line.draft.isEmpty ? line.draft : " " + line.draft).foregroundColor(Paper.soft))
                .font(.system(size: 16)).lineSpacing(4).foregroundStyle(Paper.ink).fixedSize(horizontal: false, vertical: true)
        }
    }

    private var name: some View {
        Text(line.who).font(.system(size: 14, weight: .semibold)).foregroundStyle(line.person < 0 ? Paper.voices[0] : Paper.voices[1 + line.person % (Paper.voices.count - 1)])
    }
}

private struct NameField: View {
    @Bindable var live: LiveWindow
    let old: String
    @FocusState private var focused: Bool

    var body: some View {
        TextField("Name", text: $live.newName).textFieldStyle(.roundedBorder).frame(width: 200).focused($focused).accessibilityLabel("Name für \(old)")
            .onAppear { focused = true }
            .onSubmit { live.endRename(save: true) }
            .onExitCommand { live.endRename(save: false) }
            .onChange(of: focused) { if !focused { live.endRename(save: true) } }
    }
}

private struct LiveFoot: View {
    let live: LiveWindow

    var body: some View {
        if let s = live.session {
            let recording = s.phase == .recording
            HStack(spacing: 8) {
                Text(status(s)).font(.system(size: 14, weight: .semibold)).monospacedDigit().foregroundStyle(recording && s.message.isEmpty ? Paper.red : Paper.ink)
                Spacer(minLength: 8)
                Button(live.copied ? "Kopiert" : "Kopieren") { live.copy() }.disabled(live.lines.isEmpty)
                if s.phase != .working { Button(recording ? "Beenden" : "Verlauf öffnen") { if recording { live.onStop(s) } else { live.onOpen() } } }
            }
            .controlSize(.large)
            .padding(.init(top: 10, leading: 18, bottom: 10, trailing: 12))
            .overlay(alignment: .top) { Paper.line.frame(height: 1) }
        }
    }

    private func status(_ s: Session) -> String {
        switch s.phase {
        case .recording where s.message.isEmpty: String(format: "●  %d:%02d", live.seconds / 60, live.seconds % 60)
        case .working where s.message.isEmpty: "Letzte Sätze kommen noch"
        case .done: "Im Verlauf gespeichert"
        default: s.message
        }
    }
}
