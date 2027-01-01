using System;
using System.Collections.Generic;
using System.Linq;

namespace Speakling;

/// <summary>Teilt laufenden Ton (16 kHz, Mono) in Abschnitte von höchstens 28 Sekunden, getrennt an der leisesten Stelle.
/// Bei Diktaten auf Wunsch schon in Sprechpausen: Dann ist nach dem Loslassen das meiste fertig.</summary>
public enum Cutting { Full, Pauses, /* Notizen: dazu lange Stille weglassen, denn daraus würde das Modell Wörter erfinden */ Talk }

public sealed class Chunker
{
    public const int Rate = 16000;
    const int Max = 28 * Rate, Search = 10 * Rate, Frame = Rate / 5;
    const int Early = 12 * Rate, Pause = Rate / 2, Short = Rate / 50; // gemessen: ab 12 s bleibt es so genau wie am Stück, ab 6 s nicht

    const int TalkPause = Rate * 5 / 2, Lead = Rate * 3 / 10, Settle = 2 * Rate;

    readonly Action<float[], double> emit; // Ton und Beginn in Sekunden
    readonly List<float> buffer = new(Max + Rate);

    readonly bool early, talk;
    readonly Queue<double> recent = new(); // Lautstärke der letzten 10 Sekunden, daran misst sich in Notizen, was Sprache ist
    double limit = double.MaxValue;
    long position; // so viele Werte liegen schon vor dem offenen Abschnitt
    int heard;     // bis hierhin ist der offene Abschnitt ausgewertet
    int spoken, lastSpoken; // laute Stücke darin, und wo das letzte endet
    double voice; // Lautstärke der Stimme, daran misst sich, was eine Pause ist

    public Chunker(Action<float[], double> emit, Cutting cutting = Cutting.Full) { this.emit = emit; early = cutting == Cutting.Pauses; talk = cutting == Cutting.Talk; }

    public void Add(float[] samples, int count)
    {
        for (var i = 0; i < count; i++) buffer.Add(samples[i]);
        if (talk) Listen();
        while (buffer.Count > Max) Cut(Quietest());
        if (talk) { Talk(); return; }
        if (!early || buffer.Count < Early) return;
        var loud = Loudness(0);
        loud.Sort();
        voice = Math.Max(voice, loud[loud.Count * 9 / 10]);
        if (Spoken(buffer.Count - Pause) == 0) Cut(buffer.Count - Pause / 2);
    }

    /// <summary>Laut ist, was sich klar vom Grundrauschen abhebt. Gleichmäßiges Rauschen ist nie Sprache.</summary>
    void Listen()
    {
        if (recent.Count == 0 && buffer.Count < Rate / 2) return; // erst zuhören, dann urteilen
        var fresh = Loudness(heard);
        if (fresh.Count == 0) return;
        foreach (var v in fresh) { recent.Enqueue(v); if (recent.Count > 500) recent.Dequeue(); }
        var sorted = recent.OrderBy(v => v).ToArray();
        double floor = sorted[sorted.Length / 10], top = sorted[sorted.Length * 97 / 100];
        limit = top < floor * 3 ? .02 : Math.Max(.0015, floor + (top - floor) * .12);
        foreach (var v in fresh)
        {
            heard += Short;
            if (v > limit) { spoken++; lastSpoken = heard; }
        }
    }

    void Talk()
    {
        var quiet = buffer.Count - lastSpoken;
        if (spoken < 8) { if (buffer.Count >= Settle && quiet >= Rate && Loudness(0).Count(v => v > limit) < 8) Drop(buffer.Count - Lead); }
        else if (quiet >= TalkPause || (quiet >= Pause && buffer.Count >= Early)) 
        {
            Trim();
            Cut(lastSpoken + Lead);
        }
    }

    /// <summary>Stille vor dem ersten Wort weglassen.</summary>
    void Trim()
    {
        var first = Loudness(0).FindIndex(v => v > limit) * Short;
        if (first > Lead) Drop(first - Lead);
    }

    void Drop(int count)
    {
        buffer.RemoveRange(0, count);
        position += count;
        heard = Math.Max(0, heard - count);
        lastSpoken = Math.Max(0, lastSpoken - count);
        spoken = lastSpoken == 0 ? 0 : Loudness(0).Take(heard / Short).Count(v => v > limit);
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
    public float[] Peek() => talk && spoken < 8 ? new float[0] : buffer.ToArray();
    public double Start => position / (double)Rate;

    public void Flush()
    {
        // Nach der letzten Pause kam nichts mehr: Aus Rauschen würde das Modell Wörter erfinden
        if (early && Cuts > 0 && Spoken(0) < 8 || talk && spoken < 8) buffer.Clear();
        if (talk && buffer.Count > 0) Trim();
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
        var start = Start;
        Drop(count);
        Cuts++;
        emit(part, start);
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

    public static byte[] Wav(float[] s, int rate = Rate)
    {
        var b = new byte[44 + s.Length * 2];
        void Text(int at, string t) { for (var i = 0; i < 4; i++) b[at + i] = (byte)t[i]; }
        void Int(int at, int v, int size) { for (var i = 0; i < size; i++) b[at + i] = (byte)(v >> (8 * i)); }
        Text(0, "RIFF"); Int(4, 36 + s.Length * 2, 4); Text(8, "WAVE"); Text(12, "fmt "); Int(16, 16, 4);
        Int(20, 1, 2); Int(22, 1, 2); Int(24, rate, 4); Int(28, rate * 2, 4); Int(32, 2, 2); Int(34, 16, 2);
        Text(36, "data"); Int(40, s.Length * 2, 4);
        for (var i = 0; i < s.Length; i++) Int(44 + i * 2, (int)(Math.Max(-1f, Math.Min(1f, s[i])) * 32767), 2);
        return b;
    }
}
