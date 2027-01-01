namespace Speakling;

/// <summary>Sagt in einem Satz, warum ein Schritt ungewöhnlich lange dauert. Leer, solange alles normal läuft.</summary>
public static class Hint
{
    const double Slow = 2000, SlowPolish = 3000; // Millisekunden
    const double PerSpoken = .15; // gemessen: Erkennen braucht rund ein Zehntel der gesprochenen Zeit

    /// <param name="step">Nummer des Schritts, 1 Übertragen bis 4 Glätten</param>
    /// <param name="reason">Auskunft des Servers: cold, busy oder null</param>
    public static string For(int step, double ms, double spoken, string reason) => step switch
    {
        1 when ms > Slow + spoken * PerSpoken => "Die Verbindung zum Server ist langsam.",
        2 when ms > Slow => "Der Server ist ausgelastet.",
        3 when ms > Slow && reason == "cold" => "Der Server war länger unbenutzt und läuft erst an.",
        3 when ms > Slow && reason == "busy" => "Der Server hat noch eine andere Aufnahme erkannt.",
        3 when ms > Slow + spoken * PerSpoken => "Der Server ist ausgelastet.",
        4 when ms > SlowPolish => "Claude antwortet langsam. Klappt es nicht, bleibt der Originaltext.",
        _ => "",
    };
}
