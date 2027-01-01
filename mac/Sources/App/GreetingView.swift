import Core
import SwiftUI

/// Zeichnet die Begrüßung über die Einstellungen. Ein Klick überspringt sie. Den Ablauf rechnet Greeting.swift.
struct GreetingView: View {
    let title: String, hint: String, start: Date, length: Double, leave: () -> Void
    @Environment(\.accessibilityReduceMotion) private var still

    var body: some View {
        TimelineView(.animation) { now in
            let real = now.date.timeIntervalSince(start), t = still ? 100 : real // Bewegung abgeschaltet: gleich das fertige Bild
            VStack(spacing: 10) {
                Canvas { c, size in Self.draw(c, size, t) }.frame(height: 260)
                line(title, 30, .semibold, Look.ink, Greeting.text(t, 0))
                line(hint, 16, .regular, Look.soft, Greeting.text(t, 1))
            }
            .padding(.init(top: 0, leading: 30, bottom: 30, trailing: 30))
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background(Look.panel)
            .opacity(Greeting.cover(real, length))
        }
        .contentShape(Rectangle())
        .onTapGesture { leave() }
        .accessibilityElement(children: .combine)
    }

    private func line(_ text: String, _ size: Double, _ weight: Font.Weight, _ color: Color, _ shown: Double) -> some View {
        Text(text).font(.system(size: size, weight: weight)).foregroundStyle(color).multilineTextAlignment(.center).frame(maxWidth: 440).opacity(shown).offset(y: 14 * (1 - shown))
    }

    /// Scheibe mit Balken oder Häkchen, Wellen und Funken.
    private nonisolated static func draw(_ context: GraphicsContext, _ size: CGSize, _ t: Double) {
        let radius = 46.0, c = CGPoint(x: size.width / 2, y: size.height / 2)
        let colors = [Look.mint, Look.voices[2], Look.voices[1], Look.voices[3]]
        func circle(_ r: Double) -> Path { Path(ellipseIn: CGRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r)) }
        func stroke(_ context: GraphicsContext, _ a: CGPoint, _ b: CGPoint, _ color: Color, _ width: Double) {
            var p = Path()
            p.move(to: a)
            p.addLine(to: b)
            context.stroke(p, with: .color(color), style: StrokeStyle(lineWidth: width, lineCap: .round))
        }
        func between(_ a: CGPoint, _ b: CGPoint, _ k: Double) -> CGPoint { CGPoint(x: a.x + (b.x - a.x) * k, y: a.y + (b.y - a.y) * k) }

        for i in 0..<Greeting.waves {
            let w = Greeting.wave(t, i)
            if w > 0, w < 1 { context.stroke(circle(radius + 80 * w), with: .color(Look.mint.opacity(0.55 * (1 - w))), lineWidth: 2.5) }
        }
        let s = Greeting.spark(t)
        if s > 0, s < 1 {
            for i in 0..<Greeting.sparks {
                let a = (Double(i) + 0.5) * 2 * .pi / Double(Greeting.sparks), from = radius + 10 + 58 * s, to = from + 14 * (1 - s)
                stroke(context, CGPoint(x: c.x + cos(a) * from, y: c.y + sin(a) * from), CGPoint(x: c.x + cos(a) * to, y: c.y + sin(a) * to), colors[i % colors.count].opacity(1 - s * s), 4)
            }
        }
        var front = context
        let scale = Greeting.disc(t)
        front.translateBy(x: c.x, y: c.y)
        front.scaleBy(x: scale, y: scale)
        front.translateBy(x: -c.x, y: -c.y)
        front.fill(circle(radius), with: .color(Look.mint))
        for i in 0..<3 {
            let h = Greeting.bar(t, i) * (i == 1 ? 21 : 14), x = c.x + Double(i - 1) * 17
            if h > 0.5 { stroke(front, CGPoint(x: x, y: c.y - h), CGPoint(x: x, y: c.y + h), Look.panel, 8) }
        }
        // Häkchen: erst der kurze Strich, dann der lange
        let k = Greeting.tick(t)
        if k > 0 {
            let p1 = CGPoint(x: c.x - 19, y: c.y + 1), p2 = CGPoint(x: c.x - 6, y: c.y + 14), p3 = CGPoint(x: c.x + 20, y: c.y - 13)
            stroke(front, p1, between(p1, p2, min(1, k * 3)), Look.panel, 8)
            if k > 1.0 / 3 { stroke(front, p2, between(p2, p3, (k * 3 - 1) / 2), Look.panel, 8) }
        }
    }
}
