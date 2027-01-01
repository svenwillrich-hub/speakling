import Foundation

/// Kurze Töne für Anfang und Ende eines Diktats und fürs Anmelden, selbst berechnet und auf beiden Systemen gleich.
public enum Tone {
    public static let start = wav([(660, 0.055), (990, 0.085)]), stop = wav([(990, 0.055), (660, 0.085)]), welcome = wav([(660, 0.08), (880, 0.08), (1320, 0.2)])
    static let rate = 44100, volume: Float = 0.16

    static func wav(_ notes: [(hertz: Double, seconds: Double)]) -> Data {
        var samples: [Float] = []
        for n in notes {
            let count = Int(n.seconds * Double(rate))
            for i in 0..<count {
                let edge = min(1, Double(min(i, count - i)) / (0.012 * Double(rate))) // weich an- und ausklingen, sonst knackt es
                samples.append(Float(sin(Double(i) / Double(rate) * n.hertz * 2 * .pi) * edge) * volume)
            }
        }
        return Chunker.wav(samples, rate)
    }
}
