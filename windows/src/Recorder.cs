using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Speakling;

/// <summary>Nimmt Mikrofon und auf Wunsch den Ton des Computers auf, mischt beides und liefert Abschnitte.</summary>
sealed class Recorder : IDisposable
{
    // So viel darf eine Quelle hinterherhinken, bevor Stille eingesetzt wird. Beim Mikrofon nur im Notfall: Lücken würden Wörter zerschneiden
    const int Late = Chunker.Rate * 35 / 100, LateMicrophone = Chunker.Rate * 3 / 2;

    readonly object gate = new();
    readonly List<Track> tracks = new();
    readonly Stopwatch clock = new();
    readonly Chunker chunker;
    readonly Timer pump;
    bool closed;
    int beat;

    public double Level { get; private set; }
    public long Milliseconds => clock.ElapsedMilliseconds;
    public string Problem { get; private set; }

    public Recorder(bool mic, string micId, bool system, Action<float[]> chunk, bool raw = true, bool early = false)
    {
        chunker = new Chunker(chunk, early);
        if (mic) tracks.Add(new Track(this, false, micId, raw));
        if (system) tracks.Add(new Track(this, true, null, false));
        clock.Start();
        foreach (var t in tracks) t.Open();
        if (tracks.All(t => !t.Running)) Problem = mic ? "Kein Mikrofon gefunden" : "Kein Audiogerät gefunden";
        pump = new Timer(_ => Pump(false), null, 50, 50);
    }

    /// <summary>Was seit dem letzten Abschnitt dazukam, und wie viele Abschnitte es bis dahin gab.</summary>
    public (float[] Samples, int Cuts) Peek() { lock (gate) return (chunker.Peek(), chunker.Cuts); }

    void Pump(bool last)
    {
        List<Track> check = null;
        lock (gate)
        {
            if (closed) return;
            var due = clock.ElapsedMilliseconds * Chunker.Rate / 1000;
            // Der Computerton liefert bei Stille nichts: Lücken auffüllen, damit beide Spuren im Takt bleiben
            if (tracks.Count > 1) foreach (var t in tracks) t.PadTo(last ? tracks.Max(x => x.Written) : due - (t.Loopback ? Late : LateMicrophone));
            var ready = tracks.Min(t => t.Buffer.Count);
            if (ready > 0)
            {
                var mix = new float[ready];
                foreach (var t in tracks)
                {
                    for (var i = 0; i < ready; i++) mix[i] += t.Buffer[i];
                    t.Buffer.RemoveRange(0, ready);
                }
                double sum = 0;
                for (var i = 0; i < ready; i++) { mix[i] = Math.Max(-1, Math.Min(1, mix[i])); sum += mix[i] * mix[i]; }
                Level = Math.Sqrt(sum / ready);
                chunker.Add(mix, ready);
            }
            if (last) { chunker.Flush(); closed = true; }
            else if (++beat % 40 == 0) check = tracks.ToList(); // alle zwei Sekunden
        }
        if (check != null) foreach (var t in check) t.Follow();
    }

    /// <summary>Beendet mit kurzem Nachlauf, damit das letzte Wort nicht abreißt.</summary>
    public async Task StopAsync()
    {
        await Task.Delay(250);
        clock.Stop();
        foreach (var t in tracks) t.Close();
        Pump(true);
        pump.Dispose();
    }

    public void Dispose()
    {
        lock (gate) closed = true;
        pump.Dispose();
        foreach (var t in tracks) t.Close();
    }

    public static List<(string Id, string Name)> Microphones()
    {
        using var e = new MMDeviceEnumerator();
        return e.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => (d.ID, d.FriendlyName)).ToList();
    }

    /// <summary>Eine Tonquelle. Wechselt mit, wenn Windows ein anderes Standardgerät wählt, z. B. ein Headset.</summary>
    sealed class Track
    {
        readonly Recorder owner;
        readonly bool loopback;
        bool raw;
        readonly string wanted;
        Resampler resampler;
        WasapiCapture capture;
        string deviceId;

        public readonly List<float> Buffer = new();
        public long Written;
        public bool Running => capture != null;

        public bool Loopback => loopback;

        public Track(Recorder owner, bool loopback, string wanted, bool raw) { this.owner = owner; this.loopback = loopback; this.wanted = wanted; this.raw = raw; }

        MMDevice Find()
        {
            using var e = new MMDeviceEnumerator();
            if (!loopback && !string.IsNullOrEmpty(wanted))
                try { var d = e.GetDevice(wanted); if (d.State == DeviceState.Active) return d; } catch { /* abgezogen: Standardgerät */ }
            var flow = loopback ? DataFlow.Render : DataFlow.Capture;
            return e.HasDefaultAudioEndpoint(flow, Role.Multimedia) ? e.GetDefaultAudioEndpoint(flow, Role.Multimedia) : null;
        }

        public void Open()
        {
            try
            {
                var device = Find();
                if (device == null) return;
                var c = loopback ? new WasapiLoopbackCapture(device) : new WasapiCapture(device, false, 60);
                if (raw) raw = RawMicrophone.Use((WasapiCapture)c);
                resampler = new Resampler(c.WaveFormat.SampleRate);
                c.DataAvailable += (_, a) => { if (ReferenceEquals(c, capture)) Take(a.Buffer, a.BytesRecorded, c.WaveFormat); };
                c.RecordingStopped += (_, e) => { if (e.Exception != null) raw = false; if (ReferenceEquals(c, capture)) capture = null; };
                capture = c;
                deviceId = device.ID;
                c.StartRecording();
            }
            catch (Exception e)
            {
                Log.Write("Tonquelle: " + e.Message);
                capture = null;
                if (!raw) return;
                raw = false; // Treiber lehnt den Rohmodus erst beim Öffnen ab: wie gewohnt
                Open();
            }
        }

        /// <summary>Gerät weg oder Standard gewechselt: neu öffnen.</summary>
        public void Follow()
        {
            try
            {
                var id = Find()?.ID;
                if (id == null || (capture != null && id == deviceId)) return;
                Close();
                Open();
            }
            catch (Exception e) { Log.Write("Gerätewechsel: " + e.Message); }
        }

        public void Close()
        {
            var c = capture;
            capture = null;
            if (c == null) return;
            try { c.StopRecording(); } catch { /* Gerät schon weg */ }
            Task.Delay(500).ContinueWith(_ => { try { c.Dispose(); } catch { /* egal */ } });
        }

        public void PadTo(long samples)
        {
            for (; Written < samples; Written++) Buffer.Add(0);
        }

        void Take(byte[] data, int bytes, WaveFormat f)
        {
            int size = f.BitsPerSample / 8, step = size * f.Channels, frames = bytes / step;
            if (frames == 0) return;
            var input = new float[frames];
            for (var i = 0; i < frames; i++)
            {
                float sum = 0;
                for (var ch = 0; ch < f.Channels; ch++) sum += Sample(data, i * step + ch * size, size, f.Encoding);
                input[i] = sum / f.Channels;
            }
            var result = resampler.Process(input);
            lock (owner.gate)
            {
                if (owner.closed) return;
                Buffer.AddRange(result);
                Written += result.Length;
            }
        }

        static float Sample(byte[] d, int at, int size, WaveFormatEncoding e) => size switch
        {
            4 when e == WaveFormatEncoding.IeeeFloat => BitConverter.ToSingle(d, at),
            4 => BitConverter.ToInt32(d, at) / 2147483648f,
            3 => ((d[at] << 8 | d[at + 1] << 16 | d[at + 2] << 24) >> 8) / 8388608f,
            _ => BitConverter.ToInt16(d, at) / 32768f,
        };
    }
}
