using Speakling;

var failed = 0;
void Same(string name, object expected, object actual)
{
    if (Equals(expected, actual)) return;
    failed++;
    Console.WriteLine($"FEHLER {name}: erwartet {expected}, war {actual}");
}

// d = drücken, u = loslassen, x = fremde Taste, e = Esc, t = nur Zeit, jeweils mit Zeitpunkt
string Play(Behavior b, string script)
{
    var log = "";
    var g = new Gesture(() => b);
    g.Start += () => log += "Start ";
    g.Continuous += () => log += "Dauer ";
    g.Stop += () => log += "Stopp ";
    g.Discard += () => log += "Weg ";
    foreach (var step in script.Split(' '))
    {
        var at = long.Parse(step.Substring(1));
        if (step[0] == 'd') g.Down(at);
        if (step[0] == 'u') g.Up(at);
        if (step[0] == 'x') g.OtherKey(at);
        if (step[0] == 't') g.Tick(at);
        if (step[0] == 'e') g.Cancel();
    }
    return log.Trim();
}

const Behavior Both = Behavior.HoldAndDouble;
Same("halten", "Start Stopp", Play(Both, "d0 u2000"));
Same("doppelt, dann beenden", "Start Dauer Stopp", Play(Both, "d0 u100 d250 u350 t9000 d9000 u9100"));
Same("einmal antippen", "Start Weg", Play(Both, "d0 u100 t300 t600"));
Same("antippen, viel später halten", "Start Weg Start Stopp", Play(Both, "d0 u100 d5000 u7000"));
Same("nach dem Beenden geht es weiter", "Start Dauer Stopp Start Stopp", Play(Both, "d0 u100 d200 u300 d5000 u5100 d6000 u8000"));
Same("Strg+Windows+Pfeil", "Start Weg", Play(Both, "d0 x150 u400 t2000"));
Same("Taste während langem Diktat", "Start Stopp", Play(Both, "d0 x3000 u5000"));
Same("nur halten", "Start Weg Start Stopp", Play(Behavior.HoldOnly, "d0 u100 d200 u1500"));
Same("nur doppelt: einmal", "", Play(Behavior.DoubleOnly, "d0 u100 t900 d2000 u4000"));
Same("nur doppelt", "Start Dauer Stopp", Play(Behavior.DoubleOnly, "d0 u100 d200 u300 d4000 u4100"));
Same("umschalten", "Start Dauer Stopp", Play(Behavior.Toggle, "d0 u100 d4000 u4100"));
Same("Esc verwirft beim Halten", "Start Weg Start Stopp", Play(Both, "d0 e5000 u5100 d6000 u8000"));
Same("Esc verwirft im Dauerbetrieb", "Start Dauer Weg Start Stopp", Play(Both, "d0 u100 d200 u300 e9000 d9500 u11000"));
Same("Esc ohne Diktat", "", Play(Both, "e100"));

var silence = new Silence();
silence.Hear(new float[2]);
Same("stumm erst nach kurzem Warten", (false, true), (silence.Mute(1900), silence.Mute(2000)));
silence.Hear(new[] { 0, .0001f });
Same("Rauschen genügt", false, silence.Mute(9000));

var calls = new Calls();
var heard = new List<string>();
calls.Started += heard.Add;
calls.Ended += () => heard.Add("Ende");
void See(long t, params (string App, bool Hears, bool Speaks)[] apps) => calls.See(apps.ToDictionary(a => a.App, a => (a.Hears, a.Speaks)), t);
for (var t = 0; t < 20000; t += 2000) See(t, ("Film", false, true), ("Chat", true, false));
Same("weder Video noch Sprachnachricht", 0, heard.Count);
See(20000, ("Film", true, true)); See(22000); See(24000, ("Film", true, true));
Same("zu kurz für einen Anruf", 0, heard.Count);
for (var t = 26000; t <= 30000; t += 2000) See(t, ("Film", true, true), ("Anderes", false, true));
Same("Anruf beginnt", "Film", string.Join(",", heard));
See(90000, ("Film", false, true)); See(92000); See(95000, ("Film", true, false)); See(100000, ("Anderes", true, true));
Same("stumm geschaltet läuft er weiter", "Film", calls.Current);
See(101000);
Same("Anruf vorbei", "Film,Ende", string.Join(",", heard));

Same("Töne", true, new[] { Tone.Start, Tone.Stop }.All(t => Math.Abs(t.Length - 44 - 2 * (int)(.14 * 44100)) < 5) && !Tone.Start.SequenceEqual(Tone.Stop));

Same("Kürzel lesen", "Strg + Windows", Shortcut.Parse("Ctrl+Win", "").Display);
Same("Kürzel mit Taste", "Windows + Alt + M", Shortcut.Parse("Win+Alt+M", "").Display);
Same("Kürzel hin und zurück", "Ctrl+Shift+F9", Shortcut.Parse("Ctrl+Shift+F9", "").ToString());
Same("unbrauchbar nimmt Vorgabe", "Ctrl+Win", Shortcut.Parse("M", "Ctrl+Win").ToString());
Same("leer nimmt Vorgabe", "Ctrl+Win", Shortcut.Parse(null, "Ctrl+Win").ToString());
Same("Umschalt+A stört beim Tippen", false, new Shortcut(Mods.Shift, 0x41).Usable);

var random = new Random(1);
var tone = Enumerable.Range(0, 95 * Chunker.Rate).Select(_ => (float)(random.NextDouble() - .5)).ToArray();
Array.Clear(tone, 21 * Chunker.Rate, Chunker.Rate); // Pause bei Sekunde 21
var parts = new List<float[]>();
var chunker = new Chunker((p, _) => parts.Add(p));
for (var i = 0; i < tone.Length; i += 1600) chunker.Add(tone.Skip(i).Take(1600).ToArray(), Math.Min(1600, tone.Length - i));
chunker.Flush();
Same("nichts geht verloren", true, parts.SelectMany(p => p).SequenceEqual(tone));
Same("Abschnitte passen", true, parts.All(p => p.Length <= 28 * Chunker.Rate));
Same("getrennt in der Pause", true, parts[0].Length is > 21 * Chunker.Rate and < 22 * Chunker.Rate);
Same("Schnitte gezählt", parts.Count, chunker.Cuts);
var open = new Chunker((_, _) => { });
open.Add(new float[500], 500);
Same("Vorschau lässt den Ton liegen", (500, 500, 0), (open.Peek().Length, open.Peek().Length, open.Cuts));

// Diktat: in Sprechpausen abgeben, Rauschen nach der letzten Pause fällt weg
float[] Speech(double seconds, double loud) => Enumerable.Range(0, (int)(seconds * Chunker.Rate)).Select(_ => (float)((random.NextDouble() - .5) * 2 * loud)).ToArray();
List<int> Lengths(params (double Seconds, double Loud)[] what)
{
    var list = new List<int>();
    var c = new Chunker((p, _) => list.Add((int)Math.Round(p.Length / (double)Chunker.Rate)), Cutting.Pauses);
    foreach (var x in what.SelectMany(w => Speech(w.Seconds, w.Loud)).Select((v, i) => (v, i)).GroupBy(t => t.i / 800, t => t.v)) c.Add(x.ToArray(), x.Count());
    c.Flush();
    return list;
}
Same("Pause trennt", "13,3", string.Join(",", Lengths((13, .2), (.8, .005), (2.5, .2))));
Same("kurze Pause trennt nicht", "16", string.Join(",", Lengths((13, .2), (.3, .005), (2.5, .2))));
Same("vor 12 Sekunden wird nicht getrennt", "11", string.Join(",", Lengths((8, .2), (.8, .005), (2.1, .2))));
Same("nur Rauschen am Ende fällt weg", "13", string.Join(",", Lengths((13, .2), (3, .005))));
Same("letztes kurzes Wort bleibt", "13,1", string.Join(",", Lengths((13, .2), (.8, .005), (.3, .15), (.4, .005))));
Same("kurzes Diktat bleibt ganz", "2", string.Join(",", Lengths((1, .2), (1, .005))));
Same("lauter Raum trennt nicht", "18", string.Join(",", Lengths((13, .2), (1, .06), (4, .2))));

// Notizen: Stille fällt weg, jeder Beitrag behält seinen Zeitpunkt
string Talk(params (double Seconds, double Loud)[] what)
{
    var list = new List<string>();
    var c = new Chunker((p, at) => list.Add($"{Math.Round(at)}+{Math.Round(p.Length / (double)Chunker.Rate)}"), Cutting.Talk);
    foreach (var x in what.SelectMany(w => Speech(w.Seconds, w.Loud)).Select((v, i) => (v, i)).GroupBy(t => t.i / 800, t => t.v)) c.Add(x.ToArray(), x.Count());
    c.Flush();
    return string.Join(" ", list);
}
Same("Notizen: nur Rauschen", "", Talk((40, .005)));
Same("Notizen: nur Stille", "", Talk((40, 0)));
Same("Notizen: Beiträge", "10+4 33+5", Talk((10, .002), (3, .2), (20, .002), (4, .2), (6, .002)));
Same("Notizen: Beiträge aus der Stille", "10+4 33+5", Talk((10, 0), (3, .2), (20, 0), (4, .2), (.4, 0)));
Same("Notizen: sofort gesprochen", "0+3", Talk((3, .2), (3, .004)));
Same("Notizen: Pause nach 12 Sekunden", "0+13 14+3", Talk((13, .2), (.8, .003), (2.5, .2)));

float[] Voice(int who, double noise = .2)
{
    var v = Enumerable.Range(0, 32).Select(i => (float)((i == who ? 1 : 0) + (random.NextDouble() - .5) * noise)).ToArray();
    var n = (float)Math.Sqrt(v.Sum(x => x * x));
    return v.Select(x => x / n).ToArray();
}
Sentence Say(double at, string text, float[] voice = null, double seconds = 2) => new() { Start = at, End = at + seconds, Text = text, Voice = voice };
string Show(Conversation c) => string.Join(" / ", c.Lines().Select(l => $"{l.Clock} {l.Who}: {l.Text}{(l.Draft == "" ? "" : "~" + l.Draft)}"));

var talk = new Conversation("Sven");
talk.Add(true, 10, new[] { Say(0, "Guten Morgen.", Voice(1)), Say(2.2, "Fangen wir an?", Voice(1)), Say(4.5, "Ja gern.", Voice(2)) });
talk.Preview(false, new[] { Say(7, "Ich auch") });
Same("Gespräch mit Vorschau", "0:00 Person 1: Guten Morgen. Fangen wir an? / 0:04 Person 2: Ja gern. / 0:07 Sven: ~Ich auch", Show(talk));
talk.Add(false, 9, new[] { Say(7, "Ich auch.") });
talk.Add(true, 80, new[] { Say(65, "Dann los.", Voice(1)), Say(67.1, "Hm.", null, .3), Say(75, "Erstens, ja genau.", Voice(1)) });
talk.Rename(0, "Lars");
Same("Name gilt überall, Pause trennt", "0:00 Lars: Guten Morgen. Fangen wir an? / 0:04 Person 2: Ja gern. / 0:07 Sven: Ich auch. / 1:05 Lars: Dann los. Hm. / 1:15 Lars: Erstens, ja genau.", Show(talk));
talk.Add(false, 90, new[] { Say(75.3, "erstens ja genau"), Say(80, "Nein, zweitens bitte.") });
Same("Echo zählt nicht doppelt", "1:20 Sven: Nein, zweitens bitte.", Show(talk).Split(new[] { " / " }, 0).Last());
Same("Echo weg", 6, talk.Lines().Count);
Same("als Text", "0:00 Lars: Guten Morgen. Fangen wir an?", Conversation.Plain(talk.Lines()).Split('\r')[0]);
Same("Uhrzeit statt Laufzeit", "00:00 Lars: Dann los. Hm.", Conversation.Plain(talk.Lines().Skip(3).Take(1), new DateTime(2026, 1, 1, 23, 58, 55)));
var many = new Conversation("");
for (var i = 0; i < 60; i++) many.Add(true, i * 4 + 4, new[] { Say(i * 4, "Satz.", i == 20 ? Voice(9) : Voice(i % 3), i == 20 ? 1.6 : 3) });
many.Finish();
Same("drei Stimmen, Splitter aufgelöst", "Person 1,Person 2,Person 3", string.Join(",", many.Lines().Select(l => l.Who).Distinct().OrderBy(w => w)));
Same("Abdruck lesen", 1f, Sentence.Direction(Convert.ToBase64String(new byte[] { 0, 0x81 }))[1] * -1);

Same("WAV-Länge", 44 + 2 * 100, Chunker.Wav(new float[100]).Length);
Same("leise wird lauter", .7f, Chunker.Boost(new[] { .1f, -.05f })[0]);
Same("sehr leise höchstens zwanzigfach", .3125f, Chunker.Boost(new[] { .015625f })[0]);
Same("laut bleibt", .9f, Chunker.Boost(new[] { .9f })[0]);
Same("Stille", true, Chunker.Silent(new float[Chunker.Rate]));

foreach (var rate in new[] { 48000, 44100, 96000, 16000, 8000 })
{
    // Ein Ton von 1 kHz muss gleich laut bleiben, einer von 11 kHz darf nicht als falscher Ton auftauchen
    double Loud(double hz)
    {
        var r = new Resampler(rate);
        var o = new List<float>();
        for (var b = 0; b < 100; b++) o.AddRange(r.Process(Enumerable.Range(b * rate / 100, rate / 100).Select(i => (float)Math.Sin(2 * Math.PI * hz * i / rate)).ToArray()));
        if (hz == 1000) Same($"Länge bei {rate}", true, Math.Abs(o.Count - Chunker.Rate) < 60);
        return Math.Sqrt(o.Skip(500).Take(14000).Average(v => v * v)) * Math.Sqrt(2);
    }
    Same($"1 kHz bei {rate}", true, Math.Abs(Loud(1000) - 1) < .02);
    if (rate > 22000) Same($"11 kHz bei {rate}", true, Loud(11000) < .01);
}

// Platz der Anzeige: unten Mitte, verschoben, und nie außerhalb des Bildschirms
Same("Platz am Anfang", (900, 960), Spot.Place(0, 0, 1920, 1000, 120, 40, null, false));
Same("Notizen darüber", (900, 930), Spot.Place(0, 0, 1920, 1000, 120, 40, null, true));
var spot = Spot.From(1920, 0, 2560, 1400, 3000, 200, 120, 40);
Same("bleibt, wo sie hingezogen wurde", (3000, 200), Spot.Place(1920, 0, 2560, 1400, 120, 40, spot, false));
Same("wächst um die Mitte", (2960, 200), Spot.Place(1920, 0, 2560, 1400, 200, 40, spot, false));
Same("bleibt auf dem Schirm", (1800, 960), Spot.Place(0, 0, 1920, 1000, 120, 40, new[] { 1.2, 1.5 }, false));

// Warum dauert es? Nur, wenn es wirklich länger dauert als üblich
Same("normal: kein Hinweis", "", Hint.For(3, 900, 8000, null));
Same("langes Diktat ist kein Problem", "", Hint.For(3, 7757, 74000, null));
Same("nach langer Pause", "Der Server war länger unbenutzt und läuft erst an.", Hint.For(3, 20447, 11000, "cold"));
Same("kalt, aber trotzdem schnell", "", Hint.For(3, 900, 8000, "cold"));
Same("jemand ist vorher dran", "Der Server hat noch eine andere Aufnahme erkannt.", Hint.For(3, 5000, 8000, "busy"));
Same("ausgelastet", "Der Server ist ausgelastet.", Hint.For(3, 5000, 8000, null));
Same("Netz", "Die Verbindung zum Server ist langsam.", Hint.For(1, 5000, 8000, "cold"));
Same("Glätten normal", "", Hint.For(4, 1700, 74000, "cold"));
Same("Glätten hängt", "Claude antwortet langsam. Klappt es nicht, bleibt der Originaltext.", Hint.For(4, 5000, 8000, null));
Same("Einsetzen und fertig", "", Hint.For(5, 9000, 0, null) + Hint.For(6, 9000, 0, null));

// Begrüßung: beginnt und endet unsichtbar, dazwischen sitzt alles an seinem Platz
Same("Begrüßung blendet ein und aus", (0.0, 1.0, 0.0), (Greeting.Cover(0, 3), Greeting.Cover(1.5, 3), Math.Round(Greeting.Cover(3, 3), 9)));
Same("Scheibe federt und steht", true, Greeting.Disc(0) == 0 && Greeting.Disc(.4) > 1.05 && Math.Abs(Greeting.Disc(2) - 1) < 1e-9);
Same("aus Balken wird Häkchen", true, Greeting.Bar(.3, 1) > .3 && Greeting.Tick(.3) == 0 && Greeting.Bar(2, 1) == 0 && Greeting.Tick(2) == 1);
Same("Wellen nacheinander", true, Greeting.Wave(1.1, 0) > Greeting.Wave(1.1, 1) && Greeting.Wave(1.1, 2) == 0 && Greeting.Wave(3, 2) == 1);
Same("Text bleibt stehen", (1.0, 1.0, 1.0), (Greeting.Text(2, 0), Greeting.Text(2, 1), Greeting.Spark(2)));

Console.WriteLine(failed == 0 ? "Alle Tests bestanden." : $"{failed} Fehler.");
return failed == 0 ? 0 : 1;
