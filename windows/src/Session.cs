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
    readonly BlockingCollection<float[]> chunks = new();
    readonly CancellationTokenSource cancel = new();
    readonly Func<string, bool, Task> deliver; // Text, ins aktive Fenster einsetzen (sonst nur kopieren)
    readonly object gate = new();
    Recorder recorder;
    bool stopRequested;
    readonly Stopwatch waiting = new(); // läuft ab dem Stopp
    double audio;
    int parts, finished;
    long bytes;
    int? id;
    int? tokens, polishIn, polishOut;
    string raw; // Original, wenn geglättet wurde

    public bool Notes { get; }
    public bool Continuous { get; private set; }
    public Phase Phase { get; private set; } = Phase.Recording;
    public string Message { get; private set; } = "";
    public string Text { get; private set; } = "";
    /// <summary>Vorschau auf den Satz, der gerade gesprochen wird. Der fertige Abschnitt ersetzt sie.</summary>
    public string Draft { get; private set; } = "";
    /// <summary>Liest jemand mit? Nur dann lohnt sich die Vorschau.</summary>
    public volatile bool Watched;
    /// <summary>Gemessene Dauer je Schritt, über alle Abschnitte summiert.</summary>
    public double[] Times { get; } = new double[Steps.Count];
    /// <summary>So viel davon lief schon beim Sprechen, darauf wartet niemand.</summary>
    public double Ahead { get; private set; }
    /// <summary>Lief das Glätten? Sonst steht dort „aus“.</summary>
    public bool Polished { get; private set; }
    public int Active { get; private set; }
    public double Level => recorder?.Level ?? 0;
    public long Milliseconds => recorder?.Milliseconds ?? 0;
    public event Action<Session> Changed;
    public event Action LoggedOut;

    public Session(Api api, Settings settings, bool notes, Func<string, bool, Task> deliver)
    {
        this.api = api;
        this.settings = settings;
        this.deliver = deliver;
        Notes = Continuous = notes;
    }

    // Eigener Thread-Pool-Thread: Die Audio-Schnittstelle von Windows verträgt den Oberflächen-Thread nicht.
    public void Start() => Task.Run(async () =>
    {
        try
        {
            var r = Notes
                ? new Recorder(settings.NotesMicrophone || !settings.NotesSystemAudio, settings.Microphone, settings.NotesSystemAudio, chunks.Add, false) // mit Filtern: sonst käme der Computerton übers Mikrofon doppelt
#if SELBSTTEST
                : settings.Microphone == "computerton" ? new Recorder(false, null, true, chunks.Add, true, settings.Polish)
#endif
                // In Sprechpausen vorab erkennen. An den Nahtstellen setzt das Modell gern falsche Punkte, die räumt erst das Glätten auf
                : new Recorder(true, settings.Microphone, false, chunks.Add, true, settings.Polish);
            bool late;
            lock (gate) { recorder = r; late = stopRequested; }
            if (cancel.IsCancellationRequested) { r.Dispose(); return; }
            if (r.Problem != null) { r.Dispose(); Fail(r.Problem); return; }
            if (late) await Finish();
            if (Notes) _ = Task.Run(Preview);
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
            Active = Steps.Upload;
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
        lock (gate) { stopRequested = true; r = recorder; }
        if (r != null) Task.Run(r.Dispose);
        Set(Phase.Gone, "");
    }

    async Task Work()
    {
        foreach (var chunk in chunks.GetConsumingEnumerable(cancel.Token))
        {
            var t = await Retry(() => api.Transcribe(chunk, Measured, cancel.Token));
            lock (gate) finished++;
            if (t == null) continue;
            parts++;
            bytes += chunk.Length * 2;
            audio += t.Audio;
            if (t.Tokens != null) tokens = (tokens ?? 0) + t.Tokens;
            lock (gate)
            {
                if (t.Text != "") Text = Text == "" ? t.Text : Text + " " + t.Text;
                Draft = Rest(Draft, t.Text);
            }
            if (Notes) Raise();
            // Notizen wachsen im Verlauf mit: Dort lässt sich mitlesen, und bei einem Absturz fehlt höchstens der letzte Abschnitt
            if (Notes && Text != "" && !chunks.IsCompleted) await Save(1, false);
        }
        Draft = "";
        cancel.Token.ThrowIfCancellationRequested();
        if (Text == "") { Fail(Notes ? "Es war nichts zu hören" : "Nichts verstanden"); return; }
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
            await deliver(Text, false);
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
        var (seen, wait) = (0, 1500.0);
        var last = -1;
        while (Phase == Phase.Recording && !cancel.IsCancellationRequested)
        {
            await Task.Delay((int)wait);
            wait = 700;
            if (!Watched || Phase != Phase.Recording) continue;
            var (samples, cuts) = recorder.Peek();
            lock (gate) if (cuts != finished) continue; // der fertige Abschnitt geht vor
            if (cuts != last) (last, seen) = (cuts, 0);
            if (samples.Length - seen < Chunker.Rate || Chunker.Silent(samples.Skip(seen).ToArray())) continue; // nichts Neues gesagt
            seen = samples.Length;
            var clock = Stopwatch.StartNew();
            try
            {
                var t = await api.Transcribe(samples, (_, _) => { }, cancel.Token);
                lock (gate) if (cuts == finished) Draft = t.Text;
                Raise();
            }
            catch (ApiException) { wait = 5000; continue; } // Meldungen zeigt der eigentliche Abschnitt
            catch (OperationCanceledException) { return; }
            wait = Math.Max(1500, clock.ElapsedMilliseconds * 2);
        }
    }

    /// <summary>Der fertige Abschnitt deckt den Anfang der Vorschau ab. Der Rest bleibt stehen, bis die nächste kommt.</summary>
    public static string Rest(string draft, string done)
    {
        static string[] Words(string s) => s.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", Words(draft).Skip(Words(done).Length));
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
        if (Phase != Phase.Working) return; // Abschnitte, die schon während des Sprechens fertig werden
        Active = step + 1;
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
        for (var n = 1; ; n++)
        {
            try
            {
                id = await api.Store(id, new
                {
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
