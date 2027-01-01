using System;
using System.Collections.Generic;
using System.Linq;

namespace Speakling;

/// <summary>
/// Erkennt Anrufe daran, dass eine andere App zugleich das Mikrofon nutzt und Ton ausgibt. Eine Sprachnachricht
/// nutzt nur das Mikrofon, ein Video gibt nur Ton aus. Reine Logik ohne Uhr und System, Zeiten in Millisekunden.
/// </summary>
public sealed class Calls
{
    public const int StartAfter = 4000; // ein kurzer Mikrofontest zählt nicht
    public const int EndAfter = 6000;   // so lange darf alles still sein, z. B. beim Wechsel des Headsets

    public event Action<string> Started;
    public event Action Ended;

    /// <summary>Die App, mit der gerade telefoniert wird.</summary>
    public string Current { get; private set; }

    string candidate;
    long since, seen;

    /// <summary>Regelmäßig aufrufen, mit allen Apps, die gerade Ton nutzen.</summary>
    public void See(IReadOnlyDictionary<string, (bool Hears, bool Speaks)> apps, long t)
    {
        if (Current != null)
        {
            // Wer sich stumm schaltet, gibt das Mikrofon manchmal frei: Solange noch Ton kommt, läuft der Anruf
            if (apps.TryGetValue(Current, out var use) && (use.Hears || use.Speaks)) seen = t;
            else if (t - seen >= EndAfter) { Current = candidate = null; Ended?.Invoke(); }
            return;
        }
        var talking = apps.Where(a => a.Value.Hears && a.Value.Speaks).Select(a => a.Key).OrderBy(a => a, StringComparer.Ordinal).ToList();
        if (talking.Count == 0) { candidate = null; return; }
        if (!talking.Contains(candidate)) { candidate = talking[0]; since = t; }
        if (t - since < StartAfter) return;
        Current = candidate;
        seen = t;
        Started?.Invoke(Current);
    }
}
