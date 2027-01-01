using System.Collections.Generic;
using System.Linq;

namespace Speakling;

/// <summary>
/// Merkt, wenn ein Mikrofon von Anfang an gar nichts liefert. Auch in einem stillen Raum rauscht es ein wenig,
/// genau null kommt nur von einem stummen Gerät, z. B. einem Headset mit Schalter.
/// </summary>
public sealed class Silence
{
    /// <summary>So viele Millisekunden darf ein Gerät zum Aufwachen brauchen, ein Headset mit Bluetooth etwa eine Sekunde.</summary>
    public const int Patience = 2000;

    bool heard;

    public void Hear(IEnumerable<float> samples) { if (!heard) heard = samples.Any(s => s != 0); }

    public bool Mute(long after) => !heard && after >= Patience;
}
