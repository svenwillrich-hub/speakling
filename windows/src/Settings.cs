using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Speakling;

/// <summary>Einstellungen in %APPDATA%\Speakling. Das Passwort wird nie gespeichert, nur die verschlüsselte Anmeldung.</summary>
public sealed class Settings
{
    public string Server { get; set; } = "";
    public string Name { get; set; } = "";
    public string Login { get; set; } = "";
    public string DictationKeys { get; set; } = "Ctrl+Win";
    public string NotesKeys { get; set; } = "Win+Alt+M";
    public string PasteLastKeys { get; set; } = "Win+Alt+V";
    public string RememberKeys { get; set; } = "Win+Alt+W";
    public Behavior Behavior { get; set; } = Behavior.HoldAndDouble;
    public bool Paste { get; set; } = true;
    public bool Polish { get; set; } = true;
    /// <summary>Töne am Anfang und Ende, und anderen Ton solange stumm schalten.</summary>
    public bool Sounds { get; set; } = true;
    public bool Mute { get; set; } = true;
    /// <summary>Dauer je Schritt bleibt in der Anzeige offen. Ein Klick darauf schaltet es um, sonst bleibt sie schlank.</summary>
    public bool Details { get; set; }
    /// <summary>Dasselbe, solange die Maus darauf zeigt.</summary>
    public bool Hover { get; set; } = true;
    /// <summary>Verschobene Anzeigen, siehe Spot.cs. Leer: unten in der Mitte.</summary>
    public double[] DictationSpot { get; set; }
    public double[] NotesSpot { get; set; }
    /// <summary>Mitschrift während der Notizen zeigen, und wie breit das Fenster zuletzt war.</summary>
    public bool Live { get; set; } = true;
    public double LiveWidth { get; set; }
    public bool TrayHintShown { get; set; }
    public bool NotesMicrophone { get; set; } = true;
    public bool NotesSystemAudio { get; set; } = true;
    /// <summary>Bei Anrufen fragen, ob Notizen mitlaufen sollen.</summary>
    public bool Calls { get; set; } = true;
    public string Microphone { get; set; } = "";
    /// <summary>Noch mit dem gemeinsamen Passwort angemeldet.</summary>
    public bool Invited { get; set; }

    /// <summary>Was sich auf ein Tastenkürzel legen lässt, mit der Vorgabe.</summary>
    public static readonly (string Name, string Preset)[] Keys = { ("Dictation", "Ctrl+Win"), ("PasteLast", "Win+Alt+V"), ("Remember", "Win+Alt+W"), ("Notes", "Win+Alt+M") };

    public Shortcut KeysFor(string name) => Shortcut.Parse((string)GetType().GetProperty(name + "Keys").GetValue(this), Array.Find(Keys, k => k.Name == name).Preset);
    public void SetKeys(string name, Shortcut s) => GetType().GetProperty(name + "Keys").SetValue(this, s.ToString());

    public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Speakling");
    static string File => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try { return new JavaScriptSerializer().Deserialize<Settings>(System.IO.File.ReadAllText(File)) ?? new Settings(); }
        catch { return new Settings(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var temp = File + ".neu";
        System.IO.File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this));
        if (System.IO.File.Exists(File)) System.IO.File.Replace(temp, File, null); else System.IO.File.Move(temp, File);
    }

    /// <summary>Nur dieses Windows-Konto auf diesem PC kann die Anmeldung lesen.</summary>
    [ScriptIgnore]
    public string Cookie
    {
        get
        {
            try { return Login == "" ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Login), null, DataProtectionScope.CurrentUser)); }
            catch { return ""; }
        }
        set => Login = value == "" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [ScriptIgnore]
    public bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("Speakling") != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("Speakling", $"\"{System.Reflection.Assembly.GetExecutingAssembly().Location}\"");
            else k.DeleteValue("Speakling", false);
        }
    }
}

/// <summary>Kleines Fehlerprotokoll neben den Einstellungen. Enthält nie Gesprochenes.</summary>
static class Log
{
    static readonly object gate = new();

    public static void Write(string line)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Settings.Folder);
                var file = Path.Combine(Settings.Folder, "log.txt");
                if (System.IO.File.Exists(file) && new FileInfo(file).Length > 200_000) System.IO.File.Delete(file);
                System.IO.File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
        }
        catch { /* Protokoll darf nie stören */ }
    }
}
