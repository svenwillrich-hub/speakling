using System;

namespace Speakling;

public enum Behavior { HoldAndDouble, HoldOnly, DoubleOnly, Toggle }

/// <summary>
/// Macht aus Drücken und Loslassen des Diktat-Kürzels: Start, Dauerbetrieb, Stopp oder Verwerfen.
/// Reine Logik ohne Uhr und Windows, damit sie sich testen lässt. Zeiten in Millisekunden.
/// </summary>
public sealed class Gesture
{
    public const int HoldMin = 300;   // kürzer gilt als Antippen
    public const int DoubleMax = 400; // so lange wartet ein Antippen auf das zweite
    const int OtherKeyMax = 800;      // danach stört eine weitere Taste die Aufnahme nicht mehr

    enum S { Idle, Held, TapWait, Continuous, Ignore }

    readonly Func<Behavior> behavior;
    S state;
    long since;
    bool recording;

    public event Action Start, Continuous, Stop, Discard;

    public Gesture(Func<Behavior> behavior) { this.behavior = behavior; }

    public bool Waiting => state == S.TapWait;
    /// <summary>Ein Diktat läuft, das Kürzel hat es begonnen oder kann es beenden.</summary>
    public bool Running => recording;

    public void Down(long t)
    {
        Tick(t);
        switch (state)
        {
            case S.Idle when behavior() == Behavior.Toggle:
                Begin();
                state = S.Continuous;
                Continuous?.Invoke();
                break;
            case S.Idle:
                if (behavior() != Behavior.DoubleOnly) Begin(); // sofort, damit das erste Wort nicht fehlt
                state = S.Held;
                since = t;
                break;
            case S.TapWait:
                if (!recording) Begin();
                state = S.Continuous;
                Continuous?.Invoke();
                break;
            case S.Continuous:
                state = S.Ignore;
                End(Stop);
                break;
        }
    }

    public void Up(long t)
    {
        if (state == S.Ignore) { state = S.Idle; return; }
        if (state != S.Held) return;
        var tap = t - since < HoldMin;
        if (!tap)
        {
            state = S.Idle;
            if (recording) End(Stop);
        }
        else if (behavior() == Behavior.HoldOnly)
        {
            state = S.Idle;
            End(Discard);
        }
        else
        {
            state = S.TapWait;
            since = t;
        }
    }

    /// <summary>Eine fremde Taste kam dazu, z. B. Strg+Windows+Pfeil: Es war gar kein Diktat gemeint.</summary>
    public void OtherKey(long t)
    {
        if (state != S.Held || t - since > OtherKeyMax) return;
        state = S.Ignore;
        if (recording) End(Discard);
    }

    /// <summary>Esc: Das Diktat verwerfen, egal wie lange es schon läuft.</summary>
    public void Cancel()
    {
        if (!recording) return;
        state = state == S.Held ? S.Ignore : S.Idle; // das Loslassen danach zählt nicht mehr
        End(Discard);
    }

    public void Tick(long t)
    {
        if (state != S.TapWait || t - since < DoubleMax) return;
        state = S.Idle;
        if (recording) End(Discard);
    }

    /// <summary>Von außen beendet, z. B. über die Anzeige.</summary>
    public void Reset() { state = S.Idle; recording = false; }

    /// <summary>Von außen gestartet: Das Kürzel beendet dann.</summary>
    public void StartedOutside() { state = S.Continuous; recording = true; }

    void Begin() { recording = true; Start?.Invoke(); }
    void End(Action what) { recording = false; what?.Invoke(); }
}
