using System;
using System.Reflection;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace Speakling;

/// <summary>
/// Mikrofon ohne die Klangfilter von Windows. Die brauchen beim Öffnen bis zu einer Sekunde, in der alles Gesagte
/// verloren geht. Roh kommt der Ton nach weniger als einem Zehntel davon. NAudio 1.10 kennt die Einstellung nicht.
/// </summary>
static class RawMicrophone
{
    [StructLayout(LayoutKind.Sequential)] struct Properties { public uint Size; public int Offload, Category, Options; }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA")]
    interface IAudioClient2
    {
        void Initialize(); void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported(); void GetMixFormat();
        void GetDevicePeriod(); void Start(); void Stop(); void Reset(); void SetEventHandle(); void GetService(); // nur Platzhalter für die Reihenfolge
        void IsOffloadCapable();
        [PreserveSig] int SetClientProperties(ref Properties p);
    }

    /// <summary>Vor dem Start aufrufen. False: Das Gerät kann es nicht.</summary>
    public static bool Use(WasapiCapture capture)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var client = typeof(WasapiCapture).GetField("audioClient", Hidden)?.GetValue(capture);
        if (client?.GetType().GetField("audioClientInterface", Hidden)?.GetValue(client) is not IAudioClient2 two) return false;
        var p = new Properties { Size = (uint)Marshal.SizeOf(typeof(Properties)), Options = 1 };
        return two.SetClientProperties(ref p) == 0;
    }
}
