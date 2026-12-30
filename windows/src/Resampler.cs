using System;
using System.Collections.Generic;

namespace Speakling;

/// <summary>Rechnet laufenden Ton auf 16 kHz herunter. Gefiltertes Abtasten (Sinc mit Hann-Fenster), damit nichts pfeift.</summary>
public sealed class Resampler
{
    const int Zeros = 12, Steps = 256;

    readonly double ratio;    // Eingangswerte je Ausgangswert
    readonly int half;        // halbe Filterbreite in Eingangswerten
    readonly float[] kernel;  // Filter, fein abgetastet, eine Hälfte genügt
    readonly List<float> input = new();
    double position;

    public Resampler(int rate)
    {
        ratio = rate / (double)Chunker.Rate;
        var stretch = Math.Max(1, ratio) / .92; // etwas unter der Grenzfrequenz bleiben
        half = (int)Math.Ceiling(Zeros * stretch);
        kernel = new float[(half + 1) * Steps + 2];
        for (var i = 0; i < kernel.Length; i++)
        {
            var x = i / (double)Steps;
            if (x >= half) continue;
            var a = Math.PI * x / stretch;
            kernel[i] = (float)((a == 0 ? 1 : Math.Sin(a) / a) * (.5 + .5 * Math.Cos(Math.PI * x / half)) / stretch);
        }
        input.AddRange(new float[half]); // Vorlauf
        position = half;
    }

    public float[] Process(float[] samples)
    {
        input.AddRange(samples);
        var result = new List<float>((int)(samples.Length / ratio) + 2);
        for (; position + half + 1 < input.Count; position += ratio)
        {
            float sum = 0;
            int first = (int)Math.Ceiling(position - half), last = (int)Math.Floor(position + half);
            for (var i = first; i <= last; i++)
            {
                var at = Math.Abs(i - position) * Steps;
                var k = (int)at;
                sum += input[i] * (kernel[k] + (kernel[k + 1] - kernel[k]) * (float)(at - k));
            }
            result.Add(sum);
        }
        var done = (int)position - half;
        if (done > 0) { input.RemoveRange(0, done); position -= done; }
        return result.ToArray();
    }
}
