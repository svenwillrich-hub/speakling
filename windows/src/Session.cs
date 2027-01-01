using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Speakling;

/// <summary>Dieselben sechs Schritte wie auf der Website.</summary>
static class Steps
{
    public const int Record = 0, Upload = 1, Decode = 2, Recognize = 3, Polish = 4, Output = 5, Count = 6;
    public static readonly string[] Names = { "Aufnehmen", "Übertragen", "Ton aufbereiten", "Sprache erkennen", "Text glätten", "Text ausgeben" };

    public static string Duration(double ms) =>
        ms < 1 ? "< 1 ms" : ms < 1000 ? $"{ms:0} ms" : ms < 60000 ? (ms / 1000).ToString("0.#", German) + " s" : $"{(int)(ms / 60000)}:{(int)(ms / 1000) % 60:00} min";

    static readonly System.Globalization.CultureInfo German = new("de-DE");
}

enum Phase { Recording, Working, Done, Failed, Gone }

/// <summary>Ein Diktat oder eine Notiz: aufnehmen, abschnittsweise umwandeln, am Ende abliefern.</summary>
sealed class Session
{
    readonly Api api;
    readonly Settings settings;
    readonly BlockingCollection<Piece> chunks = new();
    readonly CancellationTokenSource cancel = new();
    readonly Func<string, bool, Task> deliver; // Text, ins aktive Fenster einsetzen (sonst nur kopieren)
    readonly object gate = new();
    Recorder recorder;
    bool stopRequested;
    readonly Stopwatch waiting = new(); // läuft ab dem Stopp
    double audio;
    int parts;
    readonly int[] finished = new int[2]; // fertige Abschnitte: Mikrofon, Computerton
    Conversation talk;
    Line[] stored = new Line[0]; // so steht es im Verlauf
    long bytes;
    int? id;
    int? tokens, polishIn, polishOut;
    string raw; // Original, wenn geglättet wurde
    int current = Steps.Upload; // dort steckt der Abschnitt, der gerade umgewandelt wird, auch schon beim Sprechen

    public bool Notes { get; }
    public bool Continuous { get; private set; }
    public Phase Phase { get; private set; } = Phase.Recording;
    public string Message { get; private set; } = "";
    public string Text { get; private set; } = "";
    /// <summary>Notizen: das Gespräch in Absätzen, samt Vorschau.</summary>
    public Line[] Lines { get; private set; } = new Line[0];
    /// <summary>Liest jemand mit? Nur dann lohnt sich die Vorschau.</summary>
    public volatile bool Watched;
    /// <summary>Gemessene Dauer je Schritt, über alle Abschnitte summiert.</summary>
    public double[] Times { get; } = new double[Steps.Count];
    /// <summary>So viel davon lief schon beim Sprechen, darauf wartet niemand.</summary>
    public double Ahead { get; private set; }
    /// <summary>Lief das Glätten? Sonst steht dort „aus“.</summary>
    public bool Polished { get; private set; }
    public int Active { get; private set; }
    /// <summary>Warum der Server länger braucht, siehe Hint.cs. Null: kein Grund bekannt.</summary>
    public string Reason { get; private set; }
    public double Level => recorder?.Level ?? 0;
    public long Milliseconds => recorder?.Milliseconds ?? 0;
    /// <summary>Uhrzeit, zu der die Aufnahme begann. Leer, solange das Gerät noch öffnet.</summary>
    public DateTime? Began { get; private set; }
    public event Action<Session> Changed;
    public event Action LoggedOut;

    public Session(Api api, Settings settings, bool notes, Func<string, bool, Task> deliver)
    {
        this.api = api;
        this.settings = settings;
        this.deliver = deliver;
        Notes = Continuous = notes;
        talk = new Conversation(settings.Name);
    }

    // Eigener Thread-Pool-Thread: Die Audio-Schnittstelle von Windows verträgt den Oberflächen-Thread nicht.
    public void Start() => Task.Run(async () =>
    {
        _ = api.Warm(settings.Polish);
        try
        {
            var r = Notes
                ? new Recorder(settings.NotesMicrophone || !settings.NotesSystemAudio, settings.Microphone, settings.NotesSystemAudio, chunks.Add, false, Cutting.Talk) // mit Filtern: sonst käme der Computerton übers Mikrofon doppelt
#if SELBSTTEST
                : settings.Microphone == "computerton" ? new Recorder(false, null, true, chunks.Add, true, settings.Polish ? Cutting.Pauses : Cutting.Full)
#endif
                // In Sprechpausen vorab erkennen. An den Nahtstellen setzt das Modell gern falsche Punkte, die räumt erst das Glätten auf
                : new Recorder(true, settings.Microphone, false, chunks.Add, true, settings.Polish ? Cutting.Pauses : Cutting.Full);
            bool late;
            lock (gate) { recorder = r; Began = DateTime.Now.AddMilliseconds(-r.Milliseconds); late = stopRequested; }
            if (cancel.IsCancellationRequested) { r.Dispose(); return; }
            if (r.Problem != null) { r.Dispose(); Fail(r.Problem); return; }
            if (late) await Finish();
            if (Notes) _ = Task.Run(Preview);
            _ = Task.Run(() => Warn(r));
            await Work();
        }
        catch (OperationCanceledException) { /* verworfen */ }
        catch (Exception e) { Log.Write("Aufnahme: " + e); Fail("Das hat nicht geklappt"); }
    });

    public void KeepGoing() { Continuous = true; Raise(); }

    public void Stop()
    {
        lock (gate)
        {
            if (stopRequested) return;
            stopRequested = true;
            waiting.Start();
            Active = current;
            Times[Steps.Record] = Milliseconds;
            Set(Phase.Working, "");
            if (recorder == null) return; // Gerät öffnet noch, Start() holt das Beenden nach
        }
        Task.Run(Finish);
    }

    async Task Finish()
    {
        Times[Steps.Record] = recorder.Milliseconds;
        await recorder.StopAsync();
        chunks.CompleteAdding();
    }

    public void Discard()
    {
        cancel.Cancel();
        Recorder r;
        lock (gate) { stopRequested = true; r = recorder; Set(Phase.Gone, ""); }
        if (r != null) Task.Run(r.Dispose);
    }

    const string Muted = "Mikrofon ist stumm, in den Einstellungen wechseln";

    /// <summary>Ein stummes Mikrofon soll sofort auffallen, nicht erst nach dem Diktat.</summary>
    async Task Warn(Recorder r)
    {
        while (true)
        {
            lock (gate) // sonst käme ein Stopp dazwischen und die Meldung machte ihn rückgängig
            {
                if (Phase != Phase.Recording) return;
                if (r.Mute && Message == "") Set(Phase.Recording, Muted);
                else if (!r.Mute && Message == Muted) Set(Phase.Recording, "");
            }
            await Task.Delay(250);
        }
    }

    async Task Work()
    {
        foreach (var chunk in chunks.GetConsumingEnumerable(cancel.Token))
        {
            var t = await Retry(() =>
            {
                Reached(Steps.Upload);
                return api.Transcribe(chunk.Samples, Measured, cancel.Token, Notes, reason => Reason ??= reason);
            });
            current = Steps.Upload;
            lock (gate)
            {
                finished[chunk.Other ? 1 : 0]++;
                if (Notes) talk.Add(chunk.Other, chunk.Start + chunk.Samples.Length / (double)Chunker.Rate, At(t, chunk.Start));
                if (Notes) Refresh();
            }
            if (t == null) continue;
            parts++;
            bytes += chunk.Samples.Length * 2;
            audio += t.Audio;
            if (t.Tokens != null) tokens = (tokens ?? 0) + t.Tokens;
            if (!Notes && t.Text != "") Text = Text == "" ? t.Text : Text + " " + t.Text;
            if (Notes) Raise();
            // Notizen wachsen im Verlauf mit: Dort lässt sich mitlesen, und bei einem Absturz fehlt höchstens der letzte Abschnitt
            if (Notes && Text != "" && !chunks.IsCompleted) await Save(1, false);
        }
        if (Notes) lock (gate) { talk.Finish(); Refresh(); }
        cancel.Token.ThrowIfCancellationRequested();
        // Genau null kommt nur von einem stummen Gerät. Kurze Diktate enden, bevor Mute sicher ist
        if (Text == "") { Fail(Notes ? "Es war nichts zu hören" : recorder.Mute || Level == 0 ? Muted : "Nichts verstanden"); return; }
        if (!Notes)
        {
            if (settings.Polish) await Polish();
            Active = Steps.Output;
            Raise();
            var clock = Stopwatch.StartNew();
            await deliver(Text, settings.Paste);
            Times[Steps.Output] = clock.Elapsed.TotalMilliseconds;
            Active = Steps.Output + 1;
            var n = Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Length;
            Set(Phase.Done, $"{n} {(n == 1 ? "Wort" : "Wörter")} {(settings.Paste ? "eingefügt" : "kopiert")}");
        }
        if (await Save(4, true))
        {
            if (Notes) Set(Phase.Done, "Notizen gespeichert, hier öffnen");
        }
        else if (Notes)
        {
            await deliver(Conversation.Plain(Lines, Began), false);
            Set(Phase.Failed, "Nicht gespeichert, Text ist in der Zwischenablage");
        }
        else Set(Phase.Failed, "Text ist da, fehlt aber im Verlauf");
    }

    /// <summary>
    /// Wandelt den offenen Abschnitt alle paar Sekunden vorläufig um. Wartet danach doppelt so lange, wie es gedauert hat:
    /// So bleibt der Server auch bei langen Besprechungen für anderes frei.
    /// </summary>
    async Task Preview()
    {
        var seen = new double[2]; // bis zu dieser Sekunde schon angesehen: Mikrofon, Computerton
        var wait = 1500.0;
        var turn = false;
        while (Phase == Phase.Recording && !cancel.IsCancellationRequested)
        {
            await Task.Delay((int)wait);
            wait = 700;
            if (!Watched || Phase != Phase.Recording) continue;
            turn = !turn; // abwechselnd, damit beide Seiten drankommen
            foreach (var (piece, cuts) in recorder.Peek().OrderBy(p => p.Open.Other != turn))
            {
                var side = piece.Other ? 1 : 0;
                lock (gate) if (cuts != finished[side]) continue; // der fertige Abschnitt geht vor
                var known = Math.Max(0, (int)((seen[side] - piece.Start) * Chunker.Rate));
                if (piece.Samples.Length - known < Chunker.Rate || Chunker.Silent(piece.Samples.Skip(known).ToArray())) continue; // nichts Neues gesagt
                seen[side] = piece.Start + piece.Samples.Length / (double)Chunker.Rate;
                var clock = Stopwatch.StartNew();
                try
                {
                    var t = await api.Transcribe(piece.Samples, (_, _) => { }, cancel.Token, true);
                    lock (gate) if (cuts == finished[side]) { talk.Preview(piece.Other, At(t, piece.Start)); Refresh(); }
                    Raise();
                }
                catch (ApiException) { wait = 5000; break; } // Meldungen zeigt der eigentliche Abschnitt
                catch (OperationCanceledException) { return; }
                wait = Math.Max(1500, clock.ElapsedMilliseconds * 2);
                break;
            }
        }
    }

    /// <summary>Sätze eines Abschnitts mit Zeiten seit dem Start der Aufnahme.</summary>
    static Sentence[] At(Transcript t, double start)
    {
        if (t == null || t.Text == "") return new Sentence[0];
        var all = t.Lines ?? new[] { new Sentence { End = t.Audio, Text = t.Text } }; // älterer Server: ohne Sätze
        foreach (var s in all) { s.Start += start; s.End += start; }
        return all;
    }

    void Refresh()
    {
        Lines = talk.Lines().ToArray();
        Text = string.Join("\n", Lines.Where(l => l.Text != "").Select(l => l.Text));
    }

    /// <summary>Gibt einer Stimme einen Namen, in allen ihren Absätzen. Nach dem Ende auch im Verlauf.</summary>
    public async Task Rename(Line line, string name)
    {
        var n = Array.FindIndex(stored, l => l.Start == line.Start && l.Person == line.Person);
        lock (gate) { talk.Rename(line.Person, name); Refresh(); }
        Raise();
        if (Phase != Phase.Done || id == null || n < 0) return; // sonst geht es mit dem nächsten Speichern mit
        try { await api.Rename(id.Value, n, name); }
        catch (ApiException e) { Log.Write("Umbenennen: " + e.Message); }
    }

    async Task Polish()
    {
        Polished = true;
        Active = Steps.Polish;
        Raise();
        var clock = Stopwatch.StartNew();
        try
        {
            var better = await api.Polish(Text, cancel.Token);
            if (better.Text != null) { raw = Text; (Text, polishIn, polishOut) = better; }
        }
        catch (ApiException) { Polished = false; return; } // auf dem Server nicht eingerichtet
        Times[Steps.Polish] = clock.Elapsed.TotalMilliseconds;
        cancel.Token.ThrowIfCancellationRequested();
    }

    void Measured(int step, double ms)
    {
        Times[step] += ms;
        Ahead += Math.Max(0, ms - waiting.Elapsed.TotalMilliseconds);
        Reached(step + 1);
    }

    void Reached(int step)
    {
        current = step;
        if (Phase != Phase.Working) return; // Abschnitte, die schon während des Sprechens fertig werden
        Active = step;
        Raise();
    }

    /// <summary>Versucht es bei Netzproblemen weiter, bis es klappt oder verworfen wird. So geht nichts Gesprochenes verloren.</summary>
    async Task<Transcript> Retry(Func<Task<Transcript>> what)
    {
        for (var n = 0; ; n++)
        {
            try
            {
                var t = await what();
                if (n > 0) Set(Phase, "");
                return t;
            }
            catch (ApiException e) when (e.Temporary)
            {
                if (e.LoggedOut && n == 0) LoggedOut?.Invoke();
                Set(Phase, e.LoggedOut ? "Bitte neu anmelden" : e.Status == 0 ? "Keine Verbindung, ich versuche es weiter" : e.Message);
                await Task.Delay(Math.Min(2000 + n * 1000, 10000), cancel.Token);
            }
            catch (ApiException e)
            {
                Log.Write("Abschnitt übersprungen: " + e.Message);
                return null;
            }
        }
    }

    async Task<bool> Save(int tries, bool last)
    {
        lock (gate) stored = Lines.Where(l => l.Text != "").ToArray();
        for (var n = 1; ; n++)
        {
            try
            {
                id = await api.Store(id, new
                {
                    lines = Notes ? stored.Select(l => new { at = Math.Round(l.Start, 1), who = l.Who, text = l.Text }).ToArray() : null,
                    text = Text, raw, audio = Math.Round(audio, 1), parts, bytes, kind = Notes ? "notes" : null, client = "windows",
                    name = last && Notes && settings.Polish, // Diktate bekommen ihren kurzen Namen beim Glätten von selbst
                    tokens = new { recognize = tokens, polish_in = polishIn, polish_out = polishOut },
                    times = new
                    {
                        record = Phase == Phase.Recording ? Milliseconds : Times[Steps.Record],
                        upload = Times[Steps.Upload], decode = Times[Steps.Decode], recognize = Times[Steps.Recognize],
                        polish = Polished ? Times[Steps.Polish] : (double?)null, output = Times[Steps.Output],
                        ahead = Ahead,
                    },
                });
                return true;
            }
            catch (ApiException e)
            {
                Log.Write("Verlauf: " + e.Message);
                if (e.Status == 404) id = null; // auf der Website gelöscht: neu anlegen
                if (n >= tries) return false;
                await Task.Delay(1500 * n);
            }
        }
    }

    void Fail(string message) => Set(Phase.Failed, message);

    void Set(Phase phase, string message)
    {
        if (Phase == Phase.Gone) return;
        Phase = phase;
        Message = message;
        Raise();
    }

    void Raise() => Changed?.Invoke(this);
}
