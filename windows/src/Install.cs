using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Speakling;

/// <summary>
/// Die EXE richtet sich beim Start selbst ein: Sie kopiert sich an einen festen Platz im Benutzerkonto und läuft von dort.
/// So lässt sie sich aus jedem Ordner starten, und die Datei im Projekt bleibt frei für Git und OneDrive.
/// </summary>
static class Install
{
    static readonly string Here = Assembly.GetExecutingAssembly().Location;
    static readonly string Target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Speakling", "Speakling.exe");

    public static bool Needed => !string.Equals(Path.GetFullPath(Here), Target, StringComparison.OrdinalIgnoreCase);

    /// <summary>False: ging nicht, dann läuft die App eben von hier.</summary>
    public static bool Run()
    {
        try
        {
            if (!File.Exists(Target) || !File.ReadAllBytes(Here).SequenceEqual(File.ReadAllBytes(Target)))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Target));
                if (File.Exists(Target))
                    using (var old = Process.Start(new ProcessStartInfo(Target, "--beenden") { UseShellExecute = false })) old.WaitForExit(30000);
                for (var n = 0; ; n++)
                {
                    try { File.Copy(Here, Target, true); break; }
                    catch (IOException) when (n < 20) { Thread.Sleep(250); } // die alte Fassung schließt gerade
                }
            }
            Shortcut();
            Process.Start(new ProcessStartInfo(Target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Target) });
            return true;
        }
        catch (Exception e) { Log.Write("Einrichten: " + e.Message); return false; }
    }

    /// <summary>Eintrag im Startmenü, damit Windows-Taste und „Speakling“ genügt.</summary>
    static void Shortcut()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Speakling.lnk");
        if (File.Exists(file)) return;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, Activator.CreateInstance(type), new object[] { file });
            link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { Target });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
        catch (Exception e) { Log.Write("Startmenü: " + e.Message); }
    }
}
