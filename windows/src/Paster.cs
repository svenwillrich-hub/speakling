using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;

namespace Speakling;

/// <summary>Setzt Text ins aktive Fenster ein und stellt danach die Zwischenablage wieder her. Nur vom Oberflächen-Thread aufrufen.</summary>
static class Paster
{
    static readonly string[] Keep = { DataFormats.UnicodeText, DataFormats.Html, DataFormats.Rtf, DataFormats.FileDrop, DataFormats.Bitmap, "PNG" };

    static Task restoring = Task.CompletedTask;

    /// <summary>Kehrt zurück, sobald der Text eingesetzt ist. Die Zwischenablage folgt kurz danach.</summary>
    public static async Task Insert(string text)
    {
        await restoring;
        // Solange Strg oder Windows noch gedrückt sind, würde aus Strg+V etwas anderes
        for (var i = 0; i < 60 && Keyboard.AnyModifierDown; i++) await Task.Delay(25);
        Keyboard.ReleaseModifiers();

        var before = Snapshot();
        var mine = new DataObject();
        mine.SetData(DataFormats.UnicodeText, text + " ");
        // Nicht in den Zwischenablageverlauf und nicht auf andere Geräte
        mine.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[4]));
        mine.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[4]));
        mine.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[4]));
        await Put(mine);
        var number = GetClipboardSequenceNumber();
        Keyboard.SendPaste();
        restoring = Restore(before, number);
    }

    static async Task Restore(DataObject before, uint number)
    {
        await Task.Delay(400); // so lange darf die andere App zum Lesen brauchen
        if (GetClipboardSequenceNumber() != number) return; // inzwischen hat jemand etwas anderes kopiert
        if (before == null) try { Clipboard.Clear(); } catch { /* belegt */ }
        else try { await Put(before); } catch (ExternalException e) { Log.Write("Zwischenablage: " + e.Message); }
    }

    /// <summary>Was in der aktiven App markiert ist, leer für nichts. Die Zwischenablage ist danach wieder wie vorher.</summary>
    public static async Task<string> Selection()
    {
        await restoring;
        for (var i = 0; i < 60 && Keyboard.AnyModifierDown; i++) await Task.Delay(25);
        Keyboard.ReleaseModifiers();
        var before = Snapshot();
        var number = GetClipboardSequenceNumber();
        Keyboard.SendCopy();
        for (var i = 0; i < 24 && GetClipboardSequenceNumber() == number; i++) await Task.Delay(25);
        if (GetClipboardSequenceNumber() == number) return "";
        await Task.Delay(50); // manche Apps legen die Formate nacheinander ab
        var text = "";
        for (var i = 0; i < 8; i++)
            try { text = Clipboard.GetText(); break; } catch (ExternalException) { await Task.Delay(40); }
        if (before == null) try { Clipboard.Clear(); } catch { /* belegt */ }
        else try { await Put(before); } catch (ExternalException e) { Log.Write("Zwischenablage: " + e.Message); }
        return text;
    }

    public static Task Copy(string text) => Put(new DataObject(DataFormats.UnicodeText, text));

    static async Task Put(DataObject data)
    {
        for (var i = 0; ; i++)
        {
            try { Clipboard.SetDataObject(data, true); return; }
            catch (ExternalException) when (i < 8) { await Task.Delay(40); } // andere App hält die Zwischenablage kurz fest
        }
    }

    static DataObject Snapshot()
    {
        try
        {
            var now = Clipboard.GetDataObject();
            if (now == null) return null;
            var copy = new DataObject();
            var any = false;
            foreach (var format in Keep)
            {
                try
                {
                    if (!now.GetDataPresent(format, false) || now.GetData(format, false) is not { } value) continue;
                    copy.SetData(format, value);
                    any = true;
                }
                catch (Exception) { /* dieses Format lässt sich nicht lesen */ }
            }
            return any ? copy : null;
        }
        catch (ExternalException) { return null; }
    }

    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
}
