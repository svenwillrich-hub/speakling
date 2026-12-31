import CoreGraphics

/// Platz der Anzeige auf dem Bildschirm. Gemerkt wird die Mitte als Anteil der Arbeitsfläche:
/// So passt sie auf jeden Bildschirm und bleibt stehen, wenn die Anzeige wächst oder schrumpft. Der Ursprung ist unten links.
public enum Spot {
    public static func place(_ area: CGRect, _ size: CGSize, _ spot: [Double]?, upper: Bool) -> CGPoint {
        var x = area.midX - size.width / 2, y = area.minY + size.height * (upper ? 0.75 : 0)
        if let spot, spot.count == 2 {
            x = area.minX + spot[0] * area.width - size.width / 2
            y = area.minY + spot[1] * area.height - size.height / 2
        }
        return CGPoint(x: clamp(x, area.minX, area.maxX - size.width).rounded(), y: clamp(y, area.minY, area.maxY - size.height).rounded())
    }

    public static func from(_ area: CGRect, _ window: CGRect) -> [Double] {
        [(window.midX - area.minX) / area.width, (window.midY - area.minY) / area.height]
    }

    static func clamp(_ v: CGFloat, _ low: CGFloat, _ high: CGFloat) -> CGFloat { max(low, min(high, v)) }
}
