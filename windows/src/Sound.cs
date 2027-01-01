using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Speakling;

/// <summary>Töne am Anfang und Ende eines Diktats und nach dem Anmelden.</summary>
static class Sound
{
    public static void Start() => Play(Tone.Start);
    public static void Stop() => Play(Tone.Stop);
    public static void Welcome() => Play(Tone.Welcome);

    static void Play(byte[] wav) => Task.Run(() =>
    {
        try { using var p = new SoundPlayer(new MemoryStream(wav)); p.PlaySync(); }
        catch (Exception e) { Log.Write("Ton: " + e.Message); }
    });
}

/// <summary>
/// Schaltet den Ton des Computers während eines Diktats stumm, sonst nimmt das Mikrofon die Musik aus dem Lautsprecher mit auf.
/// Was schon stumm war, bleibt es.
/// </summary>
static class Mute
{
    static readonly object gate = new();
    static MMDevice device;

    public static void On() => Task.Run(() =>
    {
        lock (gate)
        {
            if (device != null) return;
            try
            {
                using var e = new MMDeviceEnumerator();
                if (!e.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return;
                var d = e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (d.AudioEndpointVolume.Mute) return;
                d.AudioEndpointVolume.Mute = true;
                device = d;
            }
            catch (Exception e) { Log.Write("Stumm: " + e.Message); }
        }
    });

    /// <summary>Beim Beenden darauf warten, damit der Ton sicher wieder da ist.</summary>
    public static Task Off() => Task.Run(() =>
    {
        lock (gate)
        {
            if (device == null) return;
            try { device.AudioEndpointVolume.Mute = false; } catch (Exception e) { Log.Write("Stumm: " + e.Message); }
            device = null;
        }
    });
}

/// <summary>Fragt alle paar Sekunden, welche Apps gerade Ton nutzen, und erkennt daran Anrufe. Hört selbst nichts mit.</summary>
sealed class CallWatch : IDisposable
{
    public Calls Calls { get; } = new();
    readonly Func<bool> wanted;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Timer timer;
    int busy;

    public CallWatch(Func<bool> wanted) { this.wanted = wanted; timer = new Timer(_ => Look(), null, 2000, 2000); }

    void Look()
    {
        if (!wanted() || Interlocked.Exchange(ref busy, 1) == 1) return; // die vorige Abfrage läuft noch
        try
        {
            var apps = new Dictionary<string, (bool Hears, bool Speaks)>();
            Collect(DataFlow.Capture, apps);
            if (apps.Count > 0 || Calls.Current != null) Collect(DataFlow.Render, apps); // ohne Mikrofon kein Anruf
            Calls.See(apps, clock.ElapsedMilliseconds);
        }
        catch (Exception e) { Log.Write("Anrufe: " + e.Message); }
        finally { busy = 0; }
    }

    static void Collect(DataFlow flow, Dictionary<string, (bool Hears, bool Speaks)> apps)
    {
        using var e = new MMDeviceEnumerator();
        foreach (var d in e.EnumerateAudioEndPoints(flow, DeviceState.Active))
        {
            var all = d.AudioSessionManager.Sessions;
            for (var i = 0; i < all.Count; i++)
            {
                using var s = all[i];
                if (s.State != AudioSessionState.AudioSessionStateActive || s.IsSystemSoundsSession || s.GetProcessID == Process.GetCurrentProcess().Id) continue;
                string app;
                try { using var p = Process.GetProcessById((int)s.GetProcessID); app = p.ProcessName; } catch (ArgumentException) { continue; } // schon beendet
                apps.TryGetValue(app, out var use);
                apps[app] = flow == DataFlow.Capture ? (true, use.Speaks) : (use.Hears, true);
            }
        }
    }

    /// <summary>So heißt die App für Menschen. Null: ein Dienst, mit dem niemand etwas anfangen kann.</summary>
    public static string Name(string process)
    {
        if (process.IndexOf("webview", StringComparison.OrdinalIgnoreCase) >= 0) return null;
        try { foreach (var p in Process.GetProcessesByName(process)) if (p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 and < 40 } name) return name; }
        catch { /* darf nicht jeder lesen */ }
        return null;
    }

    public void Dispose() => timer.Dispose();
}
