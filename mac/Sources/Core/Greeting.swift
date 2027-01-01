import Foundation

/// Ablauf der Begrüßung nach dem Anmelden, als reine Rechnung aus der Zeit in Sekunden: Die drei Balken aus dem Zeichen schwingen,
/// werden zum Häkchen, und davon gehen Wellen und Funken aus. Auf beiden Systemen gleich.
public enum Greeting {
    public static let length = 3.0, longer = 6.0, hit = 0.9 // Dauer; mit Hinweis zum Lesen; in diesem Augenblick sitzt das Häkchen und klingt es
    public static let waves = 3, sparks = 14

    static func part(_ t: Double, _ from: Double, _ seconds: Double) -> Double { max(0, min(1, (t - from) / seconds)) }
    static func ease(_ x: Double) -> Double { 1 - pow(1 - x, 3) }

    /// Deckkraft des Ganzen, blendet ein und aus.
    public static func cover(_ t: Double, _ length: Double) -> Double { part(t, 0, 0.2) * (1 - part(t, length - 0.4, 0.4)) }

    /// Größe der Scheibe: federt kurz über das Ziel hinaus, beim Häkchen noch einmal leicht.
    public static func disc(_ t: Double) -> Double {
        let x = part(t, 0.05, 0.5) - 1
        return max(0, 1 + 2.7 * x * x * x + 1.7 * x * x) + 0.08 * sin(.pi * part(t, hit, 0.3))
    }

    /// Höhe eines der drei Balken, 0 bis 1. Zum Schluss ziehen sie sich zusammen.
    public static func bar(_ t: Double, _ i: Int) -> Double {
        let swing = abs(sin(t * 7 + Double(i) * 1.1))
        return (0.35 + 0.65 * swing) * (1 - ease(part(t, hit - 0.2, 0.2)))
    }

    /// So weit ist das Häkchen gezeichnet.
    public static func tick(_ t: Double) -> Double { ease(part(t, hit, 0.35)) }

    /// So weit ist eine Welle gelaufen. Erst nacheinander, dann gemeinsam weg.
    public static func wave(_ t: Double, _ i: Int) -> Double { ease(part(t, hit + Double(i) * 0.16, 1.1)) }

    public static func spark(_ t: Double) -> Double { ease(part(t, hit, 0.8)) }

    /// Zeile 0 ist der Name, Zeile 1 der Hinweis darunter.
    public static func text(_ t: Double, _ line: Int) -> Double { ease(part(t, 0.35 + Double(line) * 0.2, 0.45)) }
}
