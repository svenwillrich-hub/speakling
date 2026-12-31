using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Speakling;

/// <summary>Ein erkannter Satz mit Zeiten in Sekunden. Voice ist der Stimmabdruck vom Server, er bleibt im Speicher der App.</summary>
public sealed class Sentence
{
    public double Start, End;
    public string Text = "";
    public float[] Voice;
    public bool Other; // vom Computerton, sonst vom Mikrofon
    internal int Person = -1;

    public static float[] Direction(string base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        return Unit(Convert.FromBase64String(base64).Select(b => (float)(sbyte)b).ToArray());
    }

    internal static float[] Unit(float[] v)
    {
        var n = (float)Math.Sqrt(v.Sum(x => x * x));
        return n == 0 ? null : v.Select(x => x / n).ToArray();
    }
}

/// <summary>Ein Absatz: wer, ab wann, was. Draft ist der Teil, der sich noch ändern kann.</summary>
public sealed class Line
{
    public double Start;
    public string Who = "", Text = "", Draft = "";
    public int Person = -1;
    public string All => Join(Text, Draft);
    public string Clock => $"{(int)(Start / 60)}:{(int)Start % 60:00}";
    /// <summary>Uhrzeit des Absatzes, gerechnet ab dem Beginn der Aufnahme.</summary>
    public string Time(DateTime began) => began.AddSeconds(Start).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    internal double End;
    internal static string Join(string a, string b) => a == "" ? b : b == "" ? a : a + " " + b;
}

/// <summary>
/// Baut aus Sätzen vom Mikrofon und vom Computerton ein Gespräch in Absätzen. Das Mikrofon ist immer man selbst,
/// im Computerton werden die Stimmen unterschieden. Schwellen gemessen an nachgestellten Gesprächen mit 1 bis 6 Stimmen.
/// </summary>
public sealed class Conversation
{
    const double New = .4, Merge = .6, Long = 1.5; // Ähnlichkeit für neue Stimme und für doppelte; so lang muss ein Satz sein, um eine neue zu eröffnen
    const double Break = 2.5; // Sekunden Pause, dann neuer Absatz
    const int Words = 80;     // danach beim nächsten Satz ein neuer Absatz

    readonly string me;
    readonly List<Sentence> done = new(), drafts = new();
    readonly Dictionary<int, string> names = new();
    readonly SortedDictionary<int, float[]> voices = new();
    int next;

    public Conversation(string me) { this.me = string.IsNullOrWhiteSpace(me) ? "Ich" : me; }

    /// <summary>Fertiger Abschnitt. Vorläufiges davor ist damit überholt.</summary>
    public void Add(bool other, double until, IEnumerable<Sentence> sentences)
    {
        drafts.RemoveAll(s => s.Other == other && s.Start < until - .2);
        foreach (var s in sentences)
        {
            s.Other = other;
            if (other) s.Person = Recognize(s, true);
            done.Add(s);
        }
        if (other) Tidy(false);
    }

    public void Preview(bool other, IEnumerable<Sentence> sentences)
    {
        drafts.RemoveAll(s => s.Other == other);
        foreach (var s in sentences)
        {
            s.Other = other;
            if (other) s.Person = Recognize(s, false);
            drafts.Add(s);
        }
    }

    /// <summary>Zum Schluss: Splitter einer Stimme auflösen und fortlaufend nummerieren.</summary>
    public void Finish()
    {
        drafts.Clear();
        Tidy(true);
        var order = done.Where(s => s.Other).OrderBy(s => s.Start).Select(s => s.Person).Distinct().ToList();
        var old = new Dictionary<int, string>(names);
        names.Clear();
        foreach (var s in done.Where(s => s.Other)) s.Person = order.IndexOf(s.Person);
        for (var i = 0; i < order.Count; i++) if (old.TryGetValue(order[i], out var n)) names[i] = n;
        voices.Clear();
        next = order.Count;
    }

    public void Rename(int person, string name) { if (person >= 0 && !string.IsNullOrWhiteSpace(name)) names[person] = name.Trim(); }

    static double Alike(float[] a, float[] b) { double s = 0; for (var i = 0; i < a.Length; i++) s += a[i] * b[i]; return s; }

    int Nearest(float[] voice) => voices.Count == 0 ? -1 : voices.OrderByDescending(v => Alike(v.Value, voice)).First().Key;

    int Recognize(Sentence s, bool open)
    {
        var last = done.LastOrDefault(x => x.Other)?.Person ?? 0;
        if (s.Voice == null) { if (open) next = Math.Max(next, 1); return last; } // zu kurz: gehört wohl zum Vorigen
        var k = Nearest(s.Voice);
        if (k >= 0 && (Alike(voices[k], s.Voice) >= New || s.End - s.Start < Long || !open)) return k;
        if (!open) return last;
        // Ohne bekannte Stimme gehört Vorheriges ohne Abdruck zur ersten
        var id = voices.Count == 0 ? 0 : next;
        next = Math.Max(next, id + 1);
        voices[id] = s.Voice;
        return id;
    }

    static double Weight(Sentence s) => Math.Min(8, s.End - s.Start);

    void Centers()
    {
        voices.Clear();
        foreach (var g in done.Where(s => s.Other && s.Voice != null).GroupBy(s => s.Person))
        {
            var clear = g.Where(s => s.End - s.Start >= 1).ToList();
            if (clear.Count == 0) clear = g.ToList();
            var sum = new float[clear[0].Voice.Length];
            foreach (var s in clear) for (var i = 0; i < sum.Length; i++) sum[i] += s.Voice[i] * (float)Weight(s);
            if (Sentence.Unit(sum) is { } v) voices[g.Key] = v;
        }
    }

    void Tidy(bool last)
    {
        Centers();
        var ids = voices.Keys.ToList();
        foreach (var a in ids)
            foreach (var b in ids.Where(b => b > a))
            {
                if (!voices.ContainsKey(a) || !voices.ContainsKey(b) || Alike(voices[a], voices[b]) < Merge) continue;
                if (names.TryGetValue(a, out var x) & names.TryGetValue(b, out var y) && x != y) continue; // von Hand getrennt benannt
                foreach (var s in done.Where(s => s.Person == b)) s.Person = a;
                if (x == null && y != null) names[a] = y;
                names.Remove(b);
                voices.Remove(b);
            }
        Centers();
        if (last)
        {
            var spoken = done.Where(s => s.Other).GroupBy(s => s.Person).ToDictionary(g => g.Key, g => g.Sum(Weight));
            if (spoken.Values.Any(v => v >= 3)) foreach (var id in voices.Keys.ToList()) if (spoken[id] < 3 && !names.ContainsKey(id)) voices.Remove(id);
        }
        foreach (var s in done) if (s.Other && s.Voice != null) s.Person = Nearest(s.Voice);
        Centers();
    }

    static string[] Bare(string text) => new string(text.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray()).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Kommt der Computerton über Lautsprecher und Mikrofon noch einmal, zählt er nur einmal.</summary>
    static bool Echo(Sentence s, List<Sentence> others)
    {
        var words = Bare(s.Text);
        if (words.Length < 3) return false;
        var heard = new HashSet<string>(others.Where(o => o.Start < s.End + 1.5 && o.End > s.Start - 1.5).SelectMany(o => Bare(o.Text)));
        return words.Count(heard.Contains) >= words.Length * .75;
    }

    public List<Line> Lines()
    {
        var others = done.Concat(drafts).Where(s => s.Other).ToList();
        var result = new List<Line>();
        Line open = null;
        var draft = new HashSet<Sentence>(drafts);
        foreach (var s in done.Concat(drafts).Where(s => s.Other || !Echo(s, others)).OrderBy(s => s.Start))
        {
            var who = !s.Other ? me : names.TryGetValue(s.Person, out var n) ? n : $"Person {s.Person + 1}";
            if (open == null || open.Who != who || s.Start - open.End > Break || open.All.Split(' ').Length > Words)
                result.Add(open = new Line { Start = s.Start, Who = who, Person = s.Other ? s.Person : -1 });
            if (draft.Contains(s) || open.Draft != "") open.Draft = Line.Join(open.Draft, s.Text); else open.Text = Line.Join(open.Text, s.Text);
            open.End = Math.Max(open.End, s.End);
        }
        return result;
    }

    /// <summary>Als Text. Mit Beginn der Aufnahme steht die Uhrzeit vor jedem Absatz, sonst die Zeit seit dem Start.</summary>
    public static string Plain(IEnumerable<Line> lines, DateTime? began = null)
    {
        var b = new StringBuilder();
        foreach (var l in lines) b.Append(b.Length > 0 ? "\r\n\r\n" : "").Append($"{(began is { } at ? l.Time(at) : l.Clock)} {l.Who}: {l.All}");
        return b.ToString();
    }
}
