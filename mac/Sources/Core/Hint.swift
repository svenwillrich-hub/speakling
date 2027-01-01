/// Sagt in einem Satz, warum ein Schritt ungewöhnlich lange dauert. Leer, solange alles normal läuft.
public enum Hint {
    static let slow = 2000.0, slowPolish = 3000.0 // Millisekunden
    static let perSpoken = 0.15 // gemessen: Erkennen braucht rund ein Zehntel der gesprochenen Zeit

    /// step: Nummer des Schritts, 1 Übertragen bis 4 Glätten. reason: Auskunft des Servers, cold, busy oder nil.
    public static func text(_ step: Int, ms: Double, spoken: Double, reason: String?) -> String {
        switch step {
        case 1 where ms > slow + spoken * perSpoken: "Die Verbindung zum Server ist langsam."
        case 2 where ms > slow: "Der Server ist ausgelastet."
        case 3 where ms > slow && reason == "cold": "Der Server war länger unbenutzt und läuft erst an."
        case 3 where ms > slow && reason == "busy": "Der Server hat noch eine andere Aufnahme erkannt."
        case 3 where ms > slow + spoken * perSpoken: "Der Server ist ausgelastet."
        case 4 where ms > slowPolish: "Claude antwortet langsam. Klappt es nicht, bleibt der Originaltext."
        default: ""
        }
    }
}
