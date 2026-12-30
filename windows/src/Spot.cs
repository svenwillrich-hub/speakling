using System;

namespace Speakling;

/// <summary>
/// Platz der Anzeige auf dem Bildschirm. Gemerkt wird die Mitte als Anteil der Arbeitsfläche:
/// So passt sie auf jeden Bildschirm und bleibt stehen, wenn die Anzeige wächst oder schrumpft.
/// </summary>
static class Spot
{
    public static (int X, int Y) Place(int left, int top, int width, int height, int w, int h, double[] spot, bool upper)
    {
        double x = left + (width - w) / 2.0, y = top + height - h * (upper ? 1.75 : 1);
        if (spot is { Length: 2 })
        {
            x = left + spot[0] * width - w / 2.0;
            y = top + spot[1] * height - h / 2.0;
        }
        return ((int)Math.Round(Clamp(x, left, left + width - w)), (int)Math.Round(Clamp(y, top, top + height - h)));
    }

    public static double[] From(int left, int top, int width, int height, int x, int y, int w, int h) =>
        new[] { Math.Round((x + w / 2.0 - left) / width, 6), Math.Round((y + h / 2.0 - top) / height, 6) };

    static double Clamp(double v, double min, double max) => Math.Max(min, Math.Min(max, v));
}
