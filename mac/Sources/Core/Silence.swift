/// Merkt, wenn ein Mikrofon von Anfang an gar nichts liefert. Auch in einem stillen Raum rauscht es ein wenig, genau null kommt nur
/// von einem stummen Gerät, z. B. dem eingebauten Mikrofon bei zugeklapptem MacBook.
public struct Silence: Sendable {
    /// So viele Millisekunden darf ein Gerät zum Aufwachen brauchen, ein Headset mit Bluetooth etwa eine Sekunde.
    public static let patience = 2000.0

    var heard = false

    public init() {}

    public mutating func hear(_ samples: [Float]) { if !heard { heard = samples.contains { $0 != 0 } } }

    public func mute(after ms: Double) -> Bool { !heard && ms >= Self.patience }
}
