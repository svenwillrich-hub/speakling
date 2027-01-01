using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Speakling;

/// <summary>Kurze Meldung unten am Bildschirm für alles, was zu keiner Aufnahme gehört: ein Anruf beginnt, ein Wort ist gemerkt.</summary>
sealed class Notice : Window
{
    readonly TextBlock label = new() { Foreground = Pill.Ink, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }, word = new() { Foreground = Pill.Panel, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    readonly Border button;
    readonly DispatcherTimer away = new();
    Action run, late;

    public Notice()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = ShowActivated = Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Speakling Meldung";
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 12;
        button = new Border { Height = 24, CornerRadius = new CornerRadius(12), Background = Pill.Mint, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(10, 0, 0, 0), Child = word, Cursor = Cursors.Hand };
        button.MouseLeftButtonUp += (_, _) => { Hide(); run?.Invoke(); };
        var close = Pill.Button("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", false, "Schließen", Hide);
        close.Margin = new Thickness(6, 0, 0, 0);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in new UIElement[] { label, button, close }) row.Children.Add(e);
        Content = new Border
        {
            Background = Pill.Panel, BorderBrush = Pill.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 5, 6, 5), Margin = new Thickness(10), Child = row,
            HorizontalAlignment = HorizontalAlignment.Center, Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = .3, Direction = 270 },
        };
        away.Tick += (_, _) => { Hide(); late?.Invoke(); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) away.Stop(); };
        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); // nie aktivieren, nicht in Alt+Tab
        };
    }

    /// <summary>late läuft, wenn die Zeit ohne Klick vergeht.</summary>
    public void Show(string text, double seconds = 3, string button = "", Action run = null, Action late = null)
    {
        label.Text = text;
        word.Text = button;
        this.button.Visibility = button == "" ? Visibility.Collapsed : Visibility.Visible;
        (this.run, this.late) = (run, late);
        away.Stop();
        away.Interval = TimeSpan.FromSeconds(seconds);
        if (!IsVisible) Show();
        Place();
        away.Start();
    }

    /// <summary>Über den Anzeigen für Diktat und Notizen.</summary>
    void Place()
    {
        if (!IsVisible) return;
        var h = new WindowInteropHelper(this).Handle;
        GetWindowRect(h, out var me);
        var a = System.Windows.Forms.Screen.FromHandle(GetForegroundWindow()).WorkingArea;
        int w = me.Right - me.Left, height = me.Bottom - me.Top;
        var (x, y) = Spot.Place(a.Left, a.Top, a.Width, a.Height, w, height, null, true);
        SetWindowPos(h, (IntPtr)(-1), x, y - height * 3 / 4, 0, 0, 0x0001 | 0x0010);
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
}
