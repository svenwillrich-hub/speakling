import Foundation

/// Rechnet laufenden Ton auf 16 kHz herunter. Gefiltertes Abtasten (Sinc mit Hann-Fenster), damit nichts pfeift.
public struct Resampler {
    static let zeros = 12.0, steps = 256.0

    let ratio: Double    // Eingangswerte je Ausgangswert
    let half: Int        // halbe Filterbreite in Eingangswerten
    let kernel: [Float]  // Filter, fein abgetastet, eine Hälfte genügt
    var input: [Float]
    var position: Double

    public init(_ rate: Double) {
        ratio = rate / Double(Chunker.rate)
        let stretch = max(1, ratio) / 0.92 // etwas unter der Grenzfrequenz bleiben
        let half = Int((Self.zeros * stretch).rounded(.up))
        kernel = (0..<(half + 1) * Int(Self.steps) + 2).map { i in
            let x = Double(i) / Self.steps
            if x >= Double(half) { return 0 }
            let a = Double.pi * x / stretch
            return Float((a == 0 ? 1 : sin(a) / a) * (0.5 + 0.5 * cos(Double.pi * x / Double(half))) / stretch)
        }
        self.half = half
        input = Array(repeating: 0, count: half) // Vorlauf
        position = Double(half)
    }

    public mutating func process(_ samples: [Float]) -> [Float] {
        input += samples
        var result: [Float] = []
        result.reserveCapacity(Int(Double(samples.count) / ratio) + 2)
        while position + Double(half) + 1 < Double(input.count) {
            var sum: Float = 0
            let first = Int((position - Double(half)).rounded(.up)), last = Int(position + Double(half))
            for i in first...last {
                let at = abs(Double(i) - position) * Self.steps, k = Int(at)
                sum += input[i] * (kernel[k] + (kernel[k + 1] - kernel[k]) * Float(at - Double(k)))
            }
            result.append(sum)
            position += ratio
        }
        let done = Int(position) - half
        if done > 0 { input.removeFirst(done); position -= Double(done) }
        return result
    }
}
