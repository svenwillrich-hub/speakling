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
        Settings.Folder = Path.Combine(folder, "daten");
        if (!new Uri(args[1]).IsLoopback) { Say("Nur gegen einen lokalen Server."); return; }
        var settings = new Settings { DictationKeys = "F13", NotesKeys = "F14", NotesMicrophone = false };
        var api = new Api(settings);
        Task.Run(() => api.Login(args[1], "Selbsttest", "lokal")).Wait();
        Say("Angemeldet als " + settings.Name);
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
    }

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

    static async Task Steps(string wav, Settings settings, Main main)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 18 };
        var w = new Window { Title = "Speakling Selbsttest", Width = 700, Height = 260, Content = box, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        w.Show(); w.Activate(); box.Focus();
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
        var probe = await Task.Run(() => new Recorder(true, "", false, c => heard = c));
        var noise = Play(wav);
        await Task.Delay(3000);
        await probe.StopAsync();
        noise.Dispose();
        Say($"Mikrofon-Probe: {heard?.Length ?? 0} Werte, Spitze {(heard == null ? 0 : heard.Max(v => Math.Abs(v))):F5}");
        settings = main.SettingsForTest;
        settings.Microphone = "computerton"; // ab hier unabhängig von Raum und Lautstärke

        // 1 Halten
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var sound = Play(wav);
        Keyboard.TestKey(F13, false);
        await Task.Delay(3000);
        if (Shown() is { } p1) Picture((FrameworkElement)p1.Content, "halten");
        Say($"Halten: Anzeige {(Shown() != null ? "da" : "FEHLT")}, Fokus blieb im Feld: {box.IsKeyboardFocused}");
        await Task.Delay(4000);
        Keyboard.TestKey(F13, true);
        clock.Restart();
        Say($"Halten eingesetzt: {await Until(() => box.Text != "", 25)} nach {clock.ElapsedMilliseconds} ms: {box.Text}");
        await Task.Delay(700);
        Say($"Zwischenablage wie vorher: {before == (Clipboard.ContainsText() ? Clipboard.GetText().GetHashCode() : 0)}");
        sound.Dispose();

        // 2 Doppelt drücken
        box.Clear();
        await Task.Delay(1500);
        sound = Play(wav);
        await Tap(F13, 80); await Task.Delay(120); await Tap(F13, 80);
        await Task.Delay(3500);
        if (Shown() is { } p2) Picture((FrameworkElement)p2.Content, "dauer");
        await Task.Delay(3500);
        await Tap(F13, 80);
        Say($"Dauer eingesetzt: {await Until(() => box.Text != "", 25)}: {box.Text}");
        sound.Dispose();

        // 3 Kurz antippen darf nichts einsetzen
        box.Clear();
        await Task.Delay(1500);
        await Tap(F13, 80);
        await Task.Delay(2500);
        Say($"Antippen ohne Folgen: {box.Text == "" && Shown() == null}");

        // 4 Notizen nur mit dem Ton des Computers, erst Stille, dann Sprache
        await Tap(F14, 80);
        await Task.Delay(2000);
        sound = Play(wav);
        await Task.Delay(3000);
        if (Shown() is { } p3) Picture((FrameworkElement)p3.Content, "notizen");
        await Task.Delay(4500);
        await Tap(F14, 80);
        var done = await Until(() => Shown() is { } p && Texts(p).Contains("gespeichert"), 25);
        if (Shown() is { } p4) Picture((FrameworkElement)p4.Content, "notizen-fertig");
        Say($"Notizen gespeichert: {done}, nichts eingesetzt: {box.Text == ""}");
        sound.Dispose();

        using var http = new HttpClient(new HttpClientHandler { UseCookies = false });
        var ask = new HttpRequestMessage(HttpMethod.Get, settings.Server + "/api/recordings?person=Selbsttest");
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
