using Speakling;

var failed = 0;
void Same(string name, object expected, object actual)
{
    if (Equals(expected, actual)) return;
    failed++;
    Console.WriteLine($"FEHLER {name}: erwartet {expected}, war {actual}");
}

// d = drücken, u = loslassen, x = fremde Taste, t = nur Zeit, jeweils mit Zeitpunkt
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
var chunker = new Chunker(parts.Add);
for (var i = 0; i < tone.Length; i += 1600) chunker.Add(tone.Skip(i).Take(1600).ToArray(), Math.Min(1600, tone.Length - i));
chunker.Flush();
Same("nichts geht verloren", true, parts.SelectMany(p => p).SequenceEqual(tone));
Same("Abschnitte passen", true, parts.All(p => p.Length <= 28 * Chunker.Rate));
Same("getrennt in der Pause", true, parts[0].Length is > 21 * Chunker.Rate and < 22 * Chunker.Rate);
Same("Schnitte gezählt", parts.Count, chunker.Cuts);
var open = new Chunker(_ => { });
open.Add(new float[500], 500);
Same("Vorschau lässt den Ton liegen", (500, 500, 0), (open.Peek().Length, open.Peek().Length, open.Cuts));

// Diktat: in Sprechpausen abgeben, Rauschen nach der letzten Pause fällt weg
float[] Speech(double seconds, double loud) => Enumerable.Range(0, (int)(seconds * Chunker.Rate)).Select(_ => (float)((random.NextDouble() - .5) * 2 * loud)).ToArray();
List<int> Lengths(params (double Seconds, double Loud)[] what)
{
    var list = new List<int>();
    var c = new Chunker(p => list.Add((int)Math.Round(p.Length / (double)Chunker.Rate)), true);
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

Console.WriteLine(failed == 0 ? "Alle Tests bestanden." : $"{failed} Fehler.");
return failed == 0 ? 0 : 1;
