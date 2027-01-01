import Core
import SwiftUI

/// Kurze Meldung unten am Bildschirm für alles, was zu keiner Aufnahme gehört: ein Anruf beginnt, ein Wort ist gemerkt.
@MainActor @Observable final class Notice {
    private(set) var text = ""
    private(set) var button = ""

    @ObservationIgnored private var run: () -> Void = {}
    @ObservationIgnored private let panel = QuietPanel(.borderless, title: "Speakling Meldung")
    @ObservationIgnored private var host: QuietHost<NoticeView>!
    @ObservationIgnored private var away: Task<Void, Never>?

    init() {
        host = QuietHost(rootView: NoticeView(notice: self))
        panel.contentView = host
        panel.level = .statusBar
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
    }

    var visible: Bool { panel.isVisible }

    /// late läuft, wenn die Zeit ohne Klick vergeht.
    func show(_ text: String, seconds: Double = 3, button: String = "", run: @escaping () -> Void = {}, late: @escaping () -> Void = {}) {
        (self.text, self.button, self.run) = (text, button, run)
        away?.cancel()
        away = Task { [weak self] in
            try? await Task.sleep(for: .seconds(seconds))
            if !Task.isCancelled { self?.hide(); late() }
        }
        guard let area = NSScreen.main?.visibleFrame else { return }
        host.rootView = NoticeView(notice: self) // sonst kommt die Größe noch vom vorigen Text
        let size = host.fittingSize, place = Spot.place(area, size, nil, upper: true)
        panel.setFrame(NSRect(origin: NSPoint(x: place.x, y: place.y + 40), size: size), display: true) // über den Anzeigen für Diktat und Notizen
        panel.orderFrontRegardless()
    }

    func hide() { away?.cancel(); panel.orderOut(nil) }

    func press() { hide(); run() }

    #if SELBSTTEST
    var view: NSView { host }
    #endif
}

private struct NoticeView: View {
    let notice: Notice

    var body: some View {
        let shape = RoundedRectangle(cornerRadius: 14)
        HStack(spacing: 10) {
            Text(notice.text).fontWeight(.semibold)
            if !notice.button.isEmpty {
                Button(action: notice.press) { Text(notice.button).fontWeight(.semibold).foregroundStyle(Look.panel).padding(.horizontal, 10).frame(height: 24).background(Look.mint, in: Capsule()) }.buttonStyle(.plain)
            }
            Button(action: notice.hide) { Image(systemName: "xmark").font(.system(size: 10, weight: .bold)).frame(width: 24, height: 24).contentShape(Circle()) }.buttonStyle(.plain).accessibilityLabel("Schließen")
        }
        .font(.system(size: 12))
        .foregroundStyle(Look.ink)
        .padding(.init(top: 5, leading: 14, bottom: 5, trailing: 6))
        .background(Look.panel, in: shape)
        .overlay(shape.strokeBorder(Look.line))
        .shadow(color: .black.opacity(0.3), radius: 4, y: 1)
        .padding(10)
        .fixedSize()
    }
}
