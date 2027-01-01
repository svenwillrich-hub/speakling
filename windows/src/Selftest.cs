#if SELBSTTEST
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Speakling;

/// <summary>
/// Echter Durchlauf auf einem PC gegen einen lokalen Server: Tasten, Mikrofon, Computerton, Einsetzen, Verlauf.
/// Nur in Test-Builds (-p:Selbsttest=true). Aufruf: Speakling.exe Ausgabeordner Server WAV-Datei
/// </summary>
static class Selftest
{
    static string folder;
    static void Say(string line) => File.AppendAllText(Path.Combine(folder, "ergebnis.txt"), line + Environment.NewLine);

    public static void Run(string[] args)
    {
        folder = args[0];
        if (args.Length == 1) { Probe(); return; }
        Settings.Folder = Path.Combine(folder, "daten");
        if (!new Uri(args[1]).IsLoopback) { Say("Nur gegen einen lokalen Server."); return; }
        var settings = new Settings { DictationKeys = "F13", NotesKeys = "F14", NotesMicrophone = false, TrayHintShown = true };
        var api = new Api(settings);
        Task.Run(() => SignIn(api, settings, args[1])).Wait();
        Say("Angemeldet als " + settings.Name);
        if (args.Length == 4) { Task.Run(() => Compare(args[2], api)).Wait(); return; }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Say("FEHLER " + e.Exception); e.Handled = true; };
        var main = new Main(app);
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await Steps(args[2], settings, main); }
            catch (Exception e) { Say("FEHLER " + e); }
            main.Dispose();
            Say("ENDE");
            app.Shutdown();
        }));
        app.Run();
        Environment.Exit(0);
    }

    /// <summary>Auf einem leeren lokalen Server: die erste Anmeldung mit „lokal“ legt das Konto an, dann bekommt es sein eigenes Passwort.</summary>
    static async Task SignIn(Api api, Settings settings, string server)
    {
        const string own = "selbsttest am pc";
        try { await api.Login(server, "Selbsttest", own); return; } catch (ApiException e) when (e.LoggedOut) { /* noch keins */ }
        await api.Login(server, "Selbsttest", "lokal");
        using var http = new HttpClient(new HttpClientHandler { UseCookies = false });
        var r = new HttpRequestMessage(HttpMethod.Post, settings.Server + "/api/password") { Content = new StringContent("{\"old\":\"lokal\",\"new\":\"" + own + "\"}", System.Text.Encoding.UTF8, "application/json") };
        r.Headers.Add("Cookie", settings.Cookie);
        (await http.SendAsync(r)).EnsureSuccessStatusCode();
        await api.Login(server, "Selbsttest", own);
    }

    /// <summary>Mikrofon roh und mit den Filtern von Windows gleichzeitig: Was versteht das Modell besser? Speichert keinen Ton.</summary>
    static async Task Compare(string wav, Api api)
    {
        var kinds = new[] { true, false };
        var parts = kinds.Select(_ => new System.Collections.Generic.List<float[]>()).ToArray();
        var recorders = kinds.Select((raw, i) => new Recorder(true, "", false, p => parts[i].Add(p.Samples), raw)).ToArray();
        await Task.Delay(1500);
        using (var sound = Play(wav)) while (sound.PlaybackState == PlaybackState.Playing) await Task.Delay(100);
        foreach (var r in recorders) await r.StopAsync();
        for (var i = 0; i < 2; i++)
        {
            var text = "";
            foreach (var p in parts[i]) text += (await api.Transcribe(p, (_, _) => { }, default)).Text + " ";
            var s = parts[i].SelectMany(x => x).ToArray();
            var frames = Enumerable.Range(0, s.Length / 320).Select(k => { double e = 0; for (var n = 0; n < 320; n++) e += s[k * 320 + n] * s[k * 320 + n]; return Math.Sqrt(e / 320); }).OrderBy(v => v).ToArray();
            Say($"{(kinds[i] ? "Roh" : "Mit Filtern")}: {s.Length / 16000.0:F1} s, davon am Anfang ohne Ton {s.TakeWhile(v => Math.Abs(v) < 1e-7).Count() / 16} ms, Rauschen {frames[frames.Length / 10]:F5}, Sprache {frames[frames.Length * 9 / 10]:F5}, Mittelwert {s.Average():F5}");
            Say("  " + text);
        }
        Say("ENDE");
    }

    /// <summary>Misst nur Pegel, speichert keinen Ton.</summary>
    static void Probe() => Task.Run(async () =>
    {
        using var e = new MMDeviceEnumerator();
        foreach (var role in new[] { Role.Multimedia, Role.Communications, Role.Console })
            Say($"Standard {role}: {e.GetDefaultAudioEndpoint(DataFlow.Capture, role).FriendlyName}");
        var d = e.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
        foreach (var events in new[] { false, true })
        {
            var raw = new System.Collections.Generic.List<float>();
            var c = new WasapiCapture(d, events, 60);
            var ch = c.WaveFormat.Channels;
            Say($"Ereignisse {events}: {c.WaveFormat.Encoding} {c.WaveFormat.SampleRate} Hz, {ch} Kanäle, {c.WaveFormat.BitsPerSample} Bit");
            c.DataAvailable += (_, a) => { for (var i = 0; i + 4 <= a.BytesRecorded; i += 4) raw.Add(BitConverter.ToSingle(a.Buffer, i)); };
            c.StartRecording();
            await Task.Delay(4000);
            c.StopRecording();
            await Task.Delay(300);
            var n = raw.Count / ch;
            Say($"  {n} Werte je Kanal in 4 s");
            for (var part = 0; part < 8; part++)
            {
                var from = n * part / 8; var to = n * (part + 1) / 8;
                var line = $"  {part * .5:F1} s:";
                for (var k = 0; k < ch; k++)
                {
                    double sum = 0, peak = 0;
                    for (var i = from; i < to; i++) { var v = raw[i * ch + k]; sum += v * v; peak = Math.Max(peak, Math.Abs(v)); }
                    line += $"  Kanal {k + 1} mittel {Math.Sqrt(sum / Math.Max(1, to - from)):F6} spitze {peak:F5}";
                }
                if (ch > 1)
                {
                    double mix = 0;
                    for (var i = from; i < to; i++) { double v = 0; for (var k = 0; k < ch; k++) v += raw[i * ch + k]; v /= ch; mix += v * v; }
                    line += $"  gemischt {Math.Sqrt(mix / Math.Max(1, to - from)):F6}";
                }
                Say(line);
            }
            c.Dispose();
        }
        float[] heard = null;
        var r = new Recorder(true, "", false, x => heard = x.Samples);
        for (var i = 0; i < 8; i++) { await Task.Delay(500); Say($"  Recorder {r.Milliseconds} ms: Pegel {r.Level:F6}"); }
        await r.StopAsync();
        Say($"  Recorder gesamt: {heard?.Length ?? 0} Werte, davon genau 0: {heard?.Count(v => v == 0) ?? 0}");
        Say("ENDE");
    }).Wait();

    static async Task Tap(int key, int ms) { Keyboard.TestKey(key, false); await Task.Delay(ms); Keyboard.TestKey(key, true); }

    static WaveOutEvent Play(string wav)
    {
        var o = new WaveOutEvent();
        o.Init(new WaveChannel32(new WaveFileReader(wav)) { PadWithZeroes = false, Volume = .5f });
        o.Play();
        return o;
    }

    static async Task<bool> Until(Func<bool> done, int seconds)
    {
        for (var i = 0; i < seconds * 20 && !done(); i++) await Task.Delay(50);
        return done();
    }

    static async Task<double> Seconds(Func<bool> done, int most)
    {
        var c = System.Diagnostics.Stopwatch.StartNew();
        await Until(done, most);
        return c.Elapsed.TotalSeconds;
    }

    static void Picture(FrameworkElement e, string name)
    {
        var dpi = 1.5;
        var b = new RenderTargetBitmap((int)(e.ActualWidth * dpi), (int)(e.ActualHeight * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
        b.Render(e);
        var p = new PngBitmapEncoder();
        p.Frames.Add(BitmapFrame.Create(b));
        using var f = File.Create(Path.Combine(folder, name + ".png"));
        p.Save(f);
    }

    static Pill Shown() => Application.Current.Windows.OfType<Pill>().FirstOrDefault(p => p.IsVisible);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput i);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    /// <summary>Wartet, bis am PC gerade niemand arbeitet, und holt sich dann den Fokus.</summary>
    static async Task Quiet(Window w, TextBox box)
    {
        var mine = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        for (var n = 0; n < 600; n++)
        {
            var i = new LastInput { Size = 8 };
            GetLastInputInfo(ref i);
            if ((uint)Environment.TickCount - i.Time > 6000)
            {
                w.Activate(); box.Focus();
                await Task.Delay(300);
                if (GetForegroundWindow() == mine) return;
            }
            await Task.Delay(500);
        }
        throw new Exception("Am PC wird gearbeitet, Test abgebrochen."); // nie in fremde Fenster schreiben
    }

    static async Task Steps(string wav, Settings settings, Main main)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 18 };
        var w = new Window { Title = "Speakling Selbsttest", Width = 700, Height = 260, Content = box, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        await Task.Delay(100);
        w.ShowActivated = false;
        w.Show();
        await Quiet(w, box);
        await Task.Delay(500);
        var before = Clipboard.ContainsText() ? Clipboard.GetText().GetHashCode() : 0;
        const int F13 = 0x7C, F14 = 0x7D;

        await Task.Run(() =>
        {
            using var e = new MMDeviceEnumerator();
            foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
                foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active))
                    Say($"{flow}: {d.FriendlyName}, Standard {d.ID == e.GetDefaultAudioEndpoint(flow, Role.Multimedia).ID}, Regler {d.AudioEndpointVolume.MasterVolumeLevelScalar:P0}, stumm {d.AudioEndpointVolume.Mute}, Format {d.AudioClient.MixFormat}");
        });
        float[] heard = null;
        var probe = await Task.Run(() => new Recorder(true, "", false, c => heard = c.Samples));
        var noise = Play(wav);
        await Task.Delay(3000);
        await probe.StopAsync();
        noise.Dispose();
        Say($"Mikrofon-Probe: {heard?.Length ?? 0} Werte, Spitze {(heard == null ? 0 : heard.Max(v => Math.Abs(v))):F5}");
        // Beide Quellen getrennt: nur Zeiten und Längen, kein Text
        var pieces = new System.Collections.Generic.List<Piece>();
        var both = await Task.Run(() => new Recorder(true, "", true, pieces.Add, false, Cutting.Talk));
        await Task.Delay(1500);
        noise = Play(wav);
        await Until(() => noise.PlaybackState != PlaybackState.Playing, 20);
        await both.StopAsync();
        noise.Dispose();
        Say("Getrennt: " + string.Join(", ", pieces.Select(p => $"{(p.Other ? "Computer" : "Mikrofon")} ab {p.Start:F1} s, {p.Samples.Length / 16000.0:F1} s")));
        settings = main.SettingsForTest;
        settings.Microphone = "computerton"; // ab hier unabhängig von Raum und Lautstärke

        await Quiet(w, box);
        // 1 Halten
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sound = Play(wav);
        Keyboard.TestKey(F13, false);
        await Task.Delay(3000);
        if (Shown() is { } p1) Picture(p1, "halten");
        Say($"Halten: Anzeige {(Shown() != null ? "da" : "FEHLT")}, Fokus blieb im Feld: {box.IsKeyboardFocused}");
        await Task.Delay(4000);
        Keyboard.TestKey(F13, true);
        clock.Restart();
        Say($"Halten eingesetzt: {await Until(() => box.Text != "", 25)} nach {clock.ElapsedMilliseconds} ms: {box.Text}");
        if (Shown() is { } ps) Picture(ps, "schlank");
        await Task.Delay(700);
        Say($"Zwischenablage wie vorher: {before == (Clipboard.ContainsText() ? Clipboard.GetText().GetHashCode() : 0)}");
        sound.Dispose();

        // 2 Doppelt drücken, mit ausführlicher Anzeige
        settings.Details = true;
        box.Clear();
        await Quiet(w, box);
        var lang = Path.Combine(Path.GetDirectoryName(wav), "deutsch_test.wav"); // länger als ein Abschnitt
        sound = Play(File.Exists(lang) ? lang : wav);
        await Tap(F13, 80); await Task.Delay(120); await Tap(F13, 80);
        await Task.Delay(3500);
        if (Shown() is { } p2) Picture(p2, "dauer");
        await Task.Delay(1800);
        if (Shown() is { } pm)
        {
            Picture(pm, "klein");
            pm.MoveForTest(300, -200);
            await Task.Delay(200);
            Say($"Verschoben: {string.Join(" / ", settings.DictationSpot ?? new double[0])}, Fokus blieb im Feld: {box.IsKeyboardFocused}");
        }
        await Until(() => sound.PlaybackState != PlaybackState.Playing, 40);
        await Tap(F13, 80);
        clock.Restart();
        Say($"Dauer eingesetzt: {await Until(() => box.Text != "", 25)} nach {clock.ElapsedMilliseconds} ms: {box.Text}");
        await Task.Delay(300);
        if (Shown() is { } pd) Picture(pd, "schritte");
        sound.Dispose();

        // 3 Kurz antippen darf nichts einsetzen
        box.Clear();
        await Task.Delay(1500);
        await Tap(F13, 80);
        await Task.Delay(2500);
        Say($"Antippen ohne Folgen: {box.Text == "" && Shown() == null}");

        await Quiet(w, box);
        // 4 Notizen nur mit dem Ton des Computers, erst Stille, dann Sprache
        await Tap(F14, 80);
        await Task.Delay(2000);
        var talk = Path.Combine(Path.GetDirectoryName(wav), "gespraech.wav"); // zwei Stimmen
        sound = Play(File.Exists(talk) ? talk : lang);
        await Task.Delay(3000);
        if (Shown() is { } p3) Picture(p3, "notizen");
        var live = Application.Current.Windows.OfType<LiveWindow>().FirstOrDefault();
        Say($"Live nach {await Seconds(() => live?.Open.Length > 10, 8):F1} s: {live?.Open}, Fokus blieb im Feld: {box.IsKeyboardFocused}");
        await Task.Delay(3000);
        if (live != null) Picture((FrameworkElement)live.Content, "live");
        Say("Mitschrift: " + live?.Where());
        for (var n = 0; n < 30 && sound.PlaybackState == PlaybackState.Playing; n++)
        {
            Say($"  fest {live?.Fixed.Length} Zeichen, offen: …{live?.Open.Substring(Math.Max(0, live.Open.Length - 60))}");
            await Task.Delay(2500);
        }
        live?.RenameForTest("Lars");
        await Task.Delay(300);
        await Tap(F14, 80);
        var done = await Until(() => Shown() is { } p && Texts(p).Contains("gespeichert"), 25);
        if (Shown() is { } p4) Picture(p4, "notizen-fertig");
        Say($"Live am Ende fest: {live?.Fixed} | offen: {live?.Open}");
        if (live != null) Picture((FrameworkElement)live.Content, "live-fertig");
        Say($"Notizen gespeichert: {done}, nichts eingesetzt: {box.Text == ""}");
        sound.Dispose();

        using var http = new HttpClient(new HttpClientHandler { UseCookies = false });
        var ask = new HttpRequestMessage(HttpMethod.Get, settings.Server + "/api/recordings");
        ask.Headers.Add("Cookie", settings.Cookie);
        var history = await (await http.SendAsync(ask)).Content.ReadAsStringAsync();
        File.WriteAllText(Path.Combine(folder, "verlauf.json"), history);
        var clear = new HttpRequestMessage(HttpMethod.Delete, settings.Server + "/api/recordings"); // nur eigene Einträge
        clear.Headers.Add("Cookie", settings.Cookie);
        await http.SendAsync(clear);
        w.Close();

        // 5 Einstellungen
        main.ShowSettings();
        await Task.Delay(1500);
        var s = Application.Current.Windows.OfType<SettingsWindow>().First();
        s.Height = 1000;
        await Task.Delay(300);
        Picture((FrameworkElement)s.Content, "einstellungen");
        new Api(settings).Logout();
        s.ShowAccount();
        s.SignIn.Visibility = Visibility.Visible;
        s.SignedIn.Visibility = Visibility.Collapsed;
        await Task.Delay(200);
        Picture((FrameworkElement)s.Content, "anmelden");
        s.Close();
    }

    static string Texts(DependencyObject o)
    {
        var text = o is TextBlock t ? t.Text + " " : "";
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) text += Texts(VisualTreeHelper.GetChild(o, i));
        return text;
    }
}
#endif
