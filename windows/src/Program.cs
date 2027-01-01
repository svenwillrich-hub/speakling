using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using Application = System.Windows.Application;

namespace Speakling;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, a) =>
        {
            if (new AssemblyName(a.Name).Name != "NAudio") return null;
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("NAudio.dll");
            var bytes = new byte[s.Length];
            for (var n = 0; n < bytes.Length;) n += s.Read(bytes, n, bytes.Length - n);
            return Assembly.Load(bytes);
        };
#if SELBSTTEST
        Selftest.Run(args);
#else
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "Speakling-Beenden");
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Speakling-Zeigen");
        using var only = new Mutex(false, "Speakling-Laeuft");
        bool Mine(int ms) { try { return only.WaitOne(ms); } catch (AbandonedMutexException) { return true; } }
        if (args.Length > 0 && args[0] == "--beenden")
        {
            if (!Mine(0)) { quit.Set(); Mine(8000); }
            quit.Reset();
            return;
        }
        if (Install.Needed && Install.Run()) return;
        if (!Mine(0)) { show.Set(); return; } // läuft schon: dort die Einstellungen öffnen
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write("Unerwartet: " + e.Exception); e.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write("Unerwartet: " + e.Exception); e.SetObserved(); };
        var main = new Main(app);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(new Action(main.Quit)), null, -1, true);
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Dispatcher.BeginInvoke(new Action(main.ShowSettings)), null, -1, false);
        app.Run();
        main.Dispose();
        only.ReleaseMutex();
        Environment.Exit(0); // Aufnahme-Threads von NAudio halten den Prozess sonst am Leben
#endif
    }
}

/// <summary>Verbindet Kürzel, Aufnahme, Anzeige und Symbol im Infobereich.</summary>
sealed class Main : IDisposable
{
    readonly Application app;
    readonly Settings settings = Settings.Load();
    readonly Api api;
    readonly Keyboard keyboard;
    readonly NotifyIcon tray;
    readonly ToolStripMenuItem dictateItem, notesItem, liveItem, pasteItem, copyItem;
    readonly Pill lower, upper;
    readonly Notice notice = new();
    readonly CallWatch watch;
    readonly Icon idleIcon, busyIcon;
#if SELBSTTEST
    public Settings SettingsForTest => settings;
#endif
    SettingsWindow window;
    LiveWindow live;
    Session dictation, notes;
    Session welcomed; // dieses Diktat hat schon geklungen
    bool notesInCall; // die Notizen enden mit dem Anruf
    string lastText = "";

    public Main(Application app)
    {
        this.app = app;
        api = new Api(settings);
        keyboard = new Keyboard(() => settings.Behavior);
        lower = new Pill(false, settings.DictationSpot, () => settings.Details, () => settings.Hover);
        lower.DetailsChanged += on => { settings.Details = on; settings.Save(); window?.ShowDetails(); };
        lower.SpotChanged += p => { settings.DictationSpot = p; settings.Save(); };
        upper = new Pill(true, settings.NotesSpot, () => false, () => false);
        upper.SpotChanged += p => { settings.NotesSpot = p; settings.Save(); };
        ApplyShortcuts();
        keyboard.Gesture.Start += () => OnUi(() => { Begin(false); WelcomeIfMeant(); });
        keyboard.Gesture.Continuous += () => OnUi(() => { dictation?.KeepGoing(); Welcome(); });
        keyboard.Gesture.Stop += () => OnUi(() => dictation?.Stop());
        keyboard.Gesture.Discard += () => OnUi(() => dictation?.Discard());
        watch = new CallWatch(() => settings.Calls);
        watch.Calls.Started += a => { var name = CallWatch.Name(a); OnUi(() => CallStarted(name)); };
        watch.Calls.Ended += () => OnUi(CallEnded);

        foreach (var p in new[] { lower, upper })
        {
            p.StopClicked += s => { if (s.Notes) s.Stop(); else StopDictation(); };
            p.DiscardClicked += s => { if (s == dictation) keyboard.Locked(g => g.Reset()); s.Discard(); };
            p.OpenClicked += _ => OpenHistory();
        }

        var menu = new ContextMenuStrip();
        dictateItem = new ToolStripMenuItem("", null, (_, _) => ToggleDictation());
        notesItem = new ToolStripMenuItem("", null, (_, _) => ToggleNotes());
        liveItem = new ToolStripMenuItem("Mitschrift zeigen", null, (_, _) => ShowLive());
        pasteItem = new ToolStripMenuItem("Letzten Text einsetzen", null, (_, _) => PasteLast());
        copyItem = new ToolStripMenuItem("Letzten Text kopieren", null, async (_, _) => await Paster.Copy(lastText));
        menu.Items.AddRange(new ToolStripItem[]
        {
            dictateItem, notesItem, liveItem, pasteItem, copyItem, new ToolStripSeparator(),
            new ToolStripMenuItem("Verlauf öffnen", null, (_, _) => OpenHistory()),
            new ToolStripMenuItem("Einstellungen", null, (_, _) => ShowSettings()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Beenden", null, (_, _) => Quit()),
        });
        menu.Opening += (_, _) =>
        {
            dictateItem.Text = Running(dictation) ? "Diktat beenden" : "Diktat starten";
            notesItem.Text = Running(notes) ? "Notizen beenden" : "Notizen starten";
            liveItem.Visible = Running(notes) && live == null;
            pasteItem.Enabled = copyItem.Enabled = lastText != "";
        };
        using var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("tray.ico");
        idleIcon = new Icon(icon, SystemInformation.SmallIconSize);
        busyIcon = WithDot(idleIcon);
        tray = new NotifyIcon { Icon = idleIcon, Text = "Speakling", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

        if (!api.SignedIn) ShowSettings();
        else Task.Run(async () =>
        {
            try { await api.Check(); }
            catch (ApiException e) when (e.LoggedOut) { OnUi(SignInAgain); }
            catch (ApiException e) { Log.Write("Beim Start: " + e.Message); }
        });
    }

    /// <summary>Roter Punkt: So ist auch bei ausgeblendeter Anzeige klar, dass aufgenommen wird.</summary>
    static Icon WithDot(Icon icon)
    {
        using var b = icon.ToBitmap();
        using (var g = Graphics.FromImage(b))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var d = b.Width * .6f;
            using var red = new SolidBrush(System.Drawing.Color.FromArgb(255, 70, 45));
            g.FillEllipse(red, b.Width - d, b.Height - d, d - 1, d - 1);
        }
        return Icon.FromHandle(b.GetHicon());
    }

    static bool Running(Session s) => s?.Phase == Phase.Recording;

    void ApplyShortcuts()
    {
        keyboard.Dictation = settings.KeysFor("Dictation");
        keyboard.Taps = new (Shortcut, Action)[]
        {
            (settings.KeysFor("Notes"), () => OnUi(ToggleNotes)), (settings.KeysFor("PasteLast"), () => OnUi(PasteLast)), (settings.KeysFor("Remember"), () => OnUi(RememberWord)),
        };
    }

    // Die Ereignisse kommen vom Tastatur-Thread und dürfen ihn nicht aufhalten
    void OnUi(Action a) => app.Dispatcher.BeginInvoke(a);

    Session Begin(bool asNotes)
    {
        if (!api.SignedIn) { keyboard.Locked(g => g.Reset()); ShowSettings(); return null; }
        var s = new Session(api, settings, asNotes, (text, paste) => app.Dispatcher.InvokeAsync(() =>
        {
            lastText = text;
            return paste ? Paster.Insert(text) : Paster.Copy(text);
        }).Task.Unwrap());
        s.Changed += x => app.Dispatcher.BeginInvoke(new Action(() => Show(x)));
        s.LoggedOut += () => app.Dispatcher.BeginInvoke(new Action(SignInAgain));
        if (asNotes) { notes = s; notesInCall = watch.Calls.Current != null; notice.Hide(); } else dictation = s;
        s.Start();
        if (asNotes && settings.Live) ShowLive();
        Show(s);
        return s;
    }

    void Show(Session s)
    {
        if (s != dictation && s != notes) return; // ein neueres Diktat hat die Anzeige übernommen
        if (s.Phase == Phase.Failed && s == dictation) keyboard.Locked(g => g.Reset());
        if (s == welcomed && s.Phase != Phase.Recording) Farewell(s);
        (s.Notes ? upper : lower).Update(s);
        if (s.Notes && s.Phase != Phase.Gone) live?.Update(s);
        var busy = Running(dictation) || Running(notes);
        tray.Icon = busy ? busyIcon : idleIcon;
        tray.Text = Running(notes) ? "Speakling nimmt Notizen auf" : busy ? "Speakling nimmt auf" : "Speakling";
    }

    /* ---------- Töne ---------- */

    /// <summary>Erst wenn klar ist, dass ein Diktat gemeint ist: Strg+Windows+Pfeil soll nicht klingeln.</summary>
    async void WelcomeIfMeant()
    {
        await Task.Delay(Gesture.HoldMin);
        if (keyboard.Held) Welcome();
    }

    async void Welcome()
    {
        var s = dictation;
        if (!Running(s) || s == welcomed) return;
        welcomed = s;
        if (settings.Sounds) Sound.Start();
        if (!settings.Mute || Running(notes)) return; // im Gespräch sollen die anderen zu hören bleiben
        if (settings.Sounds) await Task.Delay(250); // der eigene Ton soll noch zu hören sein
        if (Running(s)) Mute.On();
    }

    async void Farewell(Session s)
    {
        welcomed = null;
        _ = Mute.Off();
        if (s.Phase != Phase.Working || !settings.Sounds) return;
        await Task.Delay(300); // erst nach dem Nachlauf, sonst käme er mit in die Aufnahme
        Sound.Stop();
    }

    /* ---------- Anrufe ---------- */

    void CallStarted(string app)
    {
        if (Running(notes)) { notesInCall = notes.Milliseconds < 120_000; return; } // kurz vorher gestartet: gehören zu diesem Anruf
        if (!api.SignedIn) return;
        notice.Show(app == null ? "Anruf erkannt" : "Anruf in " + app, 20, "Notizen starten", () => { if (!Running(notes)) Begin(true); });
    }

    void CallEnded()
    {
        if (!Running(notes) || !notesInCall) { notice.Hide(); return; }
        notesInCall = false;
        var s = notes;
        notice.Show("Anruf beendet, Notizen enden gleich", 10, "Weiter aufnehmen", null, s.Stop);
    }

    /* ---------- Letzter Text und Wörterbuch ---------- */

    async void PasteLast()
    {
        if (lastText == "") { notice.Show("Es gibt noch keinen Text zum Einsetzen"); return; }
        try { await Paster.Insert(lastText); } catch (ExternalException) { notice.Show("Die Zwischenablage ist belegt, versuch es noch einmal"); }
    }

    async void RememberWord()
    {
        if (!api.SignedIn) { ShowSettings(); return; }
        var word = string.Join(" ", (await Paster.Selection()).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        if (word == "" || word.Length > 80) { notice.Show(word == "" ? "Markier zuerst ein Wort" : "Markier nur ein Wort oder einen Namen"); return; }
        try { notice.Show($"„{await api.Remember(word)}“ gemerkt"); }
        catch (ApiException e) { if (e.LoggedOut) SignInAgain(); else notice.Show(e.Message); }
        catch (OperationCanceledException) { notice.Show("Keine Verbindung zum Server."); }
    }

    void ShowLive()
    {
        if (live == null)
        {
            live = new LiveWindow(settings);
            live.StopClicked += s => s.Stop();
            live.CopyClicked += async s => await Paster.Copy(Conversation.Plain(s.Lines, s.Began));
            live.Renamed += async (s, line, name) => await s.Rename(line, name);
            live.OpenClicked += OpenHistory;
            live.Closed += (_, _) => live = null;
            live.Show();
        }
        live.Update(notes);
    }

    void ToggleNotes()
    {
        if (Running(notes)) notes.Stop(); else Begin(true);
    }

    void ToggleDictation()
    {
        if (Running(dictation)) { StopDictation(); return; }
        Begin(false)?.KeepGoing();
        if (Running(dictation)) keyboard.Locked(g => g.StartedOutside());
    }

    void StopDictation()
    {
        keyboard.Locked(g => g.Reset());
        dictation?.Stop();
    }

    void OpenHistory()
    {
        if (settings.Server.StartsWith("http")) Process.Start(new ProcessStartInfo(settings.Server) { UseShellExecute = true });
    }

    void SignInAgain() { api.Logout(); ShowSettings(); window.ShowAccount(); }

    public void ShowSettings()
    {
        if (window == null)
        {
            window = new SettingsWindow(settings, api, keyboard);
            window.ShortcutsChanged += ApplyShortcuts;
            window.OpenHistory += OpenHistory;
            window.Closed += (_, _) =>
            {
                window = null;
                if (settings.TrayHintShown || quitting) return;
                settings.TrayHintShown = true;
                settings.Save();
                tray.ShowBalloonTip(5000, "Speakling läuft weiter", "Du findest es hier neben der Uhr. Ganz beenden: Rechtsklick, Beenden.", ToolTipIcon.None);
            };
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    bool quitting;

    /// <summary>Laufende Aufnahmen werden noch zu Ende gebracht, höchstens 20 Sekunden lang.</summary>
    public async void Quit()
    {
        if (quitting) return;
        quitting = true;
        if (Running(notes)) notes.Stop();
        if (Running(dictation)) StopDictation();
        await Mute.Off();
        for (var i = 0; i < 100 && (notes?.Phase == Phase.Working || dictation?.Phase == Phase.Working); i++) await Task.Delay(200);
        app.Shutdown();
    }

    public void Dispose() { tray.Visible = false; tray.Dispose(); keyboard.Dispose(); watch.Dispose(); }
}
