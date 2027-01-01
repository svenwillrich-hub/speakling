using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Speakling;

/// <summary>
/// Hört systemweit auf die Kürzel. Läuft auf einem eigenen Thread, damit eine träge Oberfläche nie das Tippen bremst.
/// Es wird nichts aufgezeichnet, nur mit den eingestellten Kürzeln verglichen.
/// </summary>
sealed class Keyboard : IDisposable
{
    static readonly IntPtr Own = (IntPtr)0x53504B4C; // kennzeichnet eigene Tastendrücke

    readonly object gate = new();
    readonly HashSet<int> down = new(), swallowed = new();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Timer tick;
    readonly HookProc proc; // Feld, damit der Garbage Collector es nicht wegräumt
    readonly uint threadId;
    bool chordHeld;

    Action<Shortcut> capture;
    HashSet<int> captured;

    public Shortcut Dictation;
    /// <summary>Kürzel, die beim Drücken einmal etwas tun: Notizen, letzten Text einsetzen, Wort merken.</summary>
    public (Shortcut Shortcut, Action Run)[] Taps = new (Shortcut, Action)[0];
    public Gesture Gesture { get; }
    public bool Held { get { lock (gate) return chordHeld; } }

    public Keyboard(Func<Behavior> behavior)
    {
        Gesture = new Gesture(behavior);
        tick = new Timer(_ => { lock (gate) if (Gesture.Waiting) Gesture.Tick(clock.ElapsedMilliseconds); }, null, 50, 50);
        proc = Hook;
        uint id = 0;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            id = GetCurrentThreadId();
            var hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
            ready.Set();
            while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0) DispatchMessage(ref m);
            UnhookWindowsHookEx(hook);
        }) { IsBackground = true, Name = "Tastatur", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        ready.Wait();
        threadId = id;
    }

    public void Locked(Action<Gesture> action) { lock (gate) action(Gesture); }

    /// <summary>Nimmt das nächste gedrückte Kürzel auf, null bei Esc.</summary>
    public void Capture(Action<Shortcut> done) { lock (gate) { capture = done; captured = new HashSet<int>(); } }

    IntPtr Hook(int code, IntPtr msg, IntPtr data)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<KeyData>(data);
            if (k.Extra != Own && k.Vk != 0xE7)
            {
                var m = (int)msg;
                bool eat;
                lock (gate) eat = OnKey((int)k.Vk, m is 0x100 or 0x104);
                if (eat) return (IntPtr)1;
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, msg, data);
    }

    bool OnKey(int vk, bool isDown)
    {
        if (Dictation == null) return false; // jemand tippt, während die App noch startet
        // Verpasste Loslass-Ereignisse aufräumen, z. B. nach dem Sperrbildschirm
        down.RemoveWhere(k => k != vk && !swallowed.Contains(k) && (GetAsyncKeyState(k) & 0x8000) == 0);

        if (capture != null) return OnCapture(vk, isDown);
        var t = clock.ElapsedMilliseconds;
        if (!isDown)
        {
            down.Remove(vk);
            if (chordHeld && Belongs(Dictation, vk)) { chordHeld = false; Gesture.Up(t); }
            return swallowed.Remove(vk);
        }
        if (!down.Add(vk)) return swallowed.Contains(vk); // Tastenwiederholung

        if (vk == 0x1B && Gesture.Running) { swallowed.Add(vk); Gesture.Cancel(); return true; }
        foreach (var tap in Taps)
        {
            if (!Matches(tap.Shortcut)) continue;
            if (chordHeld) { chordHeld = false; Gesture.OtherKey(t); }
            return Accept(tap.Shortcut, vk, tap.Run);
        }
        if (Matches(Dictation)) return Accept(Dictation, vk, () => { chordHeld = true; Gesture.Down(t); });
        if (chordHeld) Gesture.OtherKey(t);
        return false;
    }

    bool Accept(Shortcut s, int vk, Action act)
    {
        // Ohne diesen wirkungslosen Tastendruck ginge beim Loslassen das Startmenü oder die Menüleiste auf
        if ((s.Mods & (Mods.Win | Mods.Alt)) != 0) Send((0xE8, false), (0xE8, true));
        act();
        if (Shortcut.ModOf(vk) != Mods.None) return false;
        swallowed.Add(vk);
        return true;
    }

    bool Matches(Shortcut s)
    {
        var mods = down.Aggregate(Mods.None, (m, k) => m | Shortcut.ModOf(k));
        var keys = down.Where(k => Shortcut.ModOf(k) == Mods.None).ToList();
        return mods == s.Mods && (s.Key == 0 ? keys.Count == 0 : keys.Count == 1 && keys[0] == s.Key);
    }

    static bool Belongs(Shortcut s, int vk) => vk == s.Key || (s.Mods & Shortcut.ModOf(vk)) != 0;

    bool OnCapture(int vk, bool isDown)
    {
        if (isDown)
        {
            if (vk == 0x1B) { Finish(null); swallowed.Add(vk); return true; }
            down.Add(vk);
            swallowed.Add(vk);
            captured.Add(vk);
            return true;
        }
        down.Remove(vk);
        var mine = swallowed.Remove(vk);
        if (mine && captured.Count > 0 && !captured.Any(down.Contains))
        {
            var mods = captured.Aggregate(Mods.None, (m, k) => m | Shortcut.ModOf(k));
            Finish(new Shortcut(mods, captured.FirstOrDefault(k => Shortcut.ModOf(k) == Mods.None)));
        }
        return mine;
    }

    void Finish(Shortcut s) { var done = capture; capture = null; done(s); }

    public void Dispose() { tick.Dispose(); PostThreadMessage(threadId, 0x12, IntPtr.Zero, IntPtr.Zero); }

    /* ---------- Tasten senden ---------- */

    static readonly int[] ModKeys = { 0xA2, 0xA3, 0x5B, 0x5C, 0xA4, 0xA5, 0xA0, 0xA1 };

    public static bool AnyModifierDown => ModKeys.Any(k => (GetAsyncKeyState(k) & 0x8000) != 0);
    public static void ReleaseModifiers() => Send(ModKeys.Where(k => (GetAsyncKeyState(k) & 0x8000) != 0).Select(k => (k, true)).ToArray());
    public static void SendPaste() => Send((0xA2, false), (0x56, false), (0x56, true), (0xA2, true));
    /// <summary>Strg+Einfügen kopiert überall. Strg+C bräche in einem Terminal das laufende Programm ab, wenn nichts markiert ist.</summary>
    public static void SendCopy() => Send((0xA2, false), (0x2D, false), (0x2D, true), (0xA2, true));

    static void Send(params (int vk, bool up)[] keys)
    {
        if (keys.Length == 0) return;
        var input = keys.Select(k => new Input
        {
            Type = 1,
            Vk = (ushort)k.vk,
            Scan = (ushort)MapVirtualKey((uint)k.vk, 0),
            Flags = (k.up ? 2u : 0) | (k.vk is 0x2D or 0x5B or 0x5C or 0xA3 or 0xA5 ? 1u : 0),
            Extra = Own,
        }).ToArray();
        SendInput((uint)input.Length, input, Marshal.SizeOf<Input>());
    }

#if SELBSTTEST
    public static void TestKey(int vk, bool up)
    {
        var input = new[] { new Input { Type = 1, Vk = (ushort)vk, Flags = up ? 2u : 0 } };
        SendInput(1, input, Marshal.SizeOf<Input>());
    }
#endif

    delegate IntPtr HookProc(int code, IntPtr msg, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    struct KeyData { public uint Vk, Scan, Flags, Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Explicit, Size = 40)] // 64 Bit
    struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(24)] public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public IntPtr Hwnd; public uint Id; public IntPtr W, L; public uint Time; public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr msg, IntPtr data);
    [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref Msg m);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint id, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input[] input, int size);
    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
}
