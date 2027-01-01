using System;

namespace Speakling;

/// <summary>
/// Ablauf der Begrüßung nach dem Anmelden, als reine Rechnung aus der Zeit in Sekunden: Die drei Balken aus dem Zeichen schwingen,
/// werden zum Häkchen, und davon gehen Wellen und Funken aus. Auf beiden Systemen gleich.
/// </summary>
public static class Greeting
{
    public const double Length = 3, Longer = 6, Hit = .9; // Dauer; mit Hinweis zum Lesen; in diesem Augenblick sitzt das Häkchen und klingt es
    public const int Waves = 3, Sparks = 14;

    static double Part(double t, double from, double seconds) => Math.Max(0, Math.Min(1, (t - from) / seconds));
    static double Ease(double x) => 1 - Math.Pow(1 - x, 3);

    /// <summary>Deckkraft des Ganzen, blendet ein und aus.</summary>
    public static double Cover(double t, double length) => Part(t, 0, .2) * (1 - Part(t, length - .4, .4));

    /// <summary>Größe der Scheibe: federt kurz über das Ziel hinaus, beim Häkchen noch einmal leicht.</summary>
    public static double Disc(double t)
    {
        var x = Part(t, .05, .5) - 1;
        return Math.Max(0, 1 + 2.7 * x * x * x + 1.7 * x * x) + .08 * Math.Sin(Math.PI * Part(t, Hit, .3));
    }

    /// <summary>Höhe eines der drei Balken, 0 bis 1. Zum Schluss ziehen sie sich zusammen.</summary>
    public static double Bar(double t, int i) => (.35 + .65 * Math.Abs(Math.Sin(t * 7 + i * 1.1))) * (1 - Ease(Part(t, Hit - .2, .2)));

    /// <summary>So weit ist das Häkchen gezeichnet.</summary>
    public static double Tick(double t) => Ease(Part(t, Hit, .35));

    /// <summary>So weit ist eine Welle gelaufen. Erst nacheinander, dann gemeinsam weg.</summary>
    public static double Wave(double t, int i) => Ease(Part(t, Hit + i * .16, 1.1));

    public static double Spark(double t) => Ease(Part(t, Hit, .8));

    /// <summary>Zeile 0 ist der Name, Zeile 1 der Hinweis darunter.</summary>
    public static double Text(double t, int line) => Ease(Part(t, .35 + line * .2, .45));
}
