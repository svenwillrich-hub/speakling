using System;
using System.Collections.Generic;

namespace Speakling;

/// <summary>Kurze Töne für Anfang und Ende eines Diktats und fürs Anmelden, selbst berechnet und auf beiden Systemen gleich.</summary>
public static class Tone
{
    const int Rate = 44100;
    const float Volume = .16f;

    public static readonly byte[] Start = Wav((660, .055), (990, .085)), Stop = Wav((990, .055), (660, .085)), Welcome = Wav((660, .08), (880, .08), (1320, .2));

    static byte[] Wav(params (double Hertz, double Seconds)[] notes)
    {
        var samples = new List<float>();
        foreach (var n in notes)
        {
            var count = (int)(n.Seconds * Rate);
            for (var i = 0; i < count; i++)
            {
                var edge = Math.Min(1, Math.Min(i, count - i) / (.012 * Rate)); // weich an- und ausklingen, sonst knackt es
                samples.Add((float)(Math.Sin(i / (double)Rate * n.Hertz * 2 * Math.PI) * edge) * Volume);
            }
        }
        return Chunker.Wav(samples.ToArray(), Rate);
    }
}
