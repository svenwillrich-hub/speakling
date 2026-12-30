using System;
using System.Collections.Generic;
using System.Linq;

namespace Speakling;

/// <summary>Teilt laufenden Ton (16 kHz, Mono) in Abschnitte von höchstens 28 Sekunden, getrennt an der leisesten Stelle.
/// Bei Diktaten auf Wunsch schon in Sprechpausen: Dann ist nach dem Loslassen das meiste fertig.</summary>
public sealed class Chunker
{
    public const int Rate = 16000;
    const int Max = 28 * Rate, Search = 10 * Rate, Frame = Rate / 5;
    const int Early = 12 * Rate, Pause = Rate / 2, Short = Rate / 50; // gemessen: ab 12 s bleibt es so genau wie am Stück, ab 6 s nicht

    readonly Action<float[]> emit;
    readonly List<float> buffer = new(Max + Rate);

    readonly bool early;
    double voice; // Lautstärke der Stimme, daran misst sich, was eine Pause ist

    public Chunker(Action<float[]> emit, bool early = false) { this.emit = emit; this.early = early; }

    public void Add(float[] samples, int count)
    {
        for (var i = 0; i < count; i++) buffer.Add(samples[i]);
        while (buffer.Count > Max) Cut(Quietest());
        if (!early || buffer.Count < Early) return;
        var loud = Loudness(0);
        loud.Sort();
        voice = Math.Max(voice, loud[loud.Count * 9 / 10]);
        if (Spoken(buffer.Count - Pause) == 0) Cut(buffer.Count - Pause / 2);
    }

    /// <summary>Lautstärke in Stücken von 20 ms.</summary>
    List<double> Loudness(int from)
    {
        var result = new List<double>();
        for (var start = from; start + Short <= buffer.Count; start += Short)
        {
            double e = 0;
            for (var i = start; i < start + Short; i++) e += buffer[i] * buffer[i];
            result.Add(Math.Sqrt(e / Short));
        }
        return result;
    }

    int Spoken(int from) => Loudness(from).Count(v => v > Math.Max(voice * .15, .0015));

    /// <summary>Zahl der abgegebenen Abschnitte.</summary>
    public int Cuts { get; private set; }

    /// <summary>Kopie des noch offenen Abschnitts, für die Vorschau.</summary>
    public float[] Peek() => buffer.ToArray();

    public void Flush()
    {
        // Nach der letzten Pause kam nichts mehr: Aus Rauschen würde das Modell Wörter erfinden
        if (early && Cuts > 0 && Spoken(0) < 8) buffer.Clear();
        if (buffer.Count > 0) Cut(buffer.Count);
    }

    int Quietest()
    {
        int best = 0, from = Max - Search;
        var least = double.MaxValue;
        for (var start = from; start + Frame <= Max; start += Frame)
        {
            double energy = 0;
            for (var i = start; i < start + Frame; i++) energy += buffer[i] * buffer[i];
            if (energy < least) { least = energy; best = start; }
        }
        return best + Frame / 2;
    }

    void Cut(int count)
    {
        var part = buffer.GetRange(0, count).ToArray();
        buffer.RemoveRange(0, count);
        Cuts++;
        emit(part);
    }

    public static bool Silent(float[] s)
    {
        if (s.Length < Rate / 4) return true;
        foreach (var v in s) if (Math.Abs(v) >= 0.0015f) return false;
        return true;
    }

    /// <summary>Hebt leise Aufnahmen an, höchstens auf das Zwanzigfache. Lautes bleibt, wie es ist.</summary>
    public static float[] Boost(float[] s)
    {
        var peak = 0f;
        foreach (var v in s) peak = Math.Max(peak, Math.Abs(v));
        if (peak is 0 or > .5f) return s;
        var gain = Math.Min(20, .7f / peak);
        var result = new float[s.Length];
        for (var i = 0; i < s.Length; i++) result[i] = s[i] * gain;
        return result;
    }

    public static byte[] Wav(float[] s)
    {
        var b = new byte[44 + s.Length * 2];
        void Text(int at, string t) { for (var i = 0; i < 4; i++) b[at + i] = (byte)t[i]; }
        void Int(int at, int v, int size) { for (var i = 0; i < size; i++) b[at + i] = (byte)(v >> (8 * i)); }
        Text(0, "RIFF"); Int(4, 36 + s.Length * 2, 4); Text(8, "WAVE"); Text(12, "fmt "); Int(16, 16, 4);
        Int(20, 1, 2); Int(22, 1, 2); Int(24, Rate, 4); Int(28, Rate * 2, 4); Int(32, 2, 2); Int(34, 16, 2);
        Text(36, "data"); Int(40, s.Length * 2, 4);
        for (var i = 0; i < s.Length; i++) Int(44 + i * 2, (int)(Math.Max(-1f, Math.Min(1f, s[i])) * 32767), 2);
        return b;
    }
}
