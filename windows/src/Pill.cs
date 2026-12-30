using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Speakling;

/// <summary>Kleine Anzeige am unteren Bildschirmrand. Nimmt dem aktiven Fenster nie den Fokus.</summary>
sealed class Pill : Window
{
    const int Bars = 18;

    static Brush Color(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
    static readonly Brush Panel = Color("#0C2723"), Line = Color("#2C5049"), Ink = Color("#E9F7F2"), Soft = Color("#9FBFB6"),
        Mint = Color("#8CF0D3"), Red = Color("#FF6B52"), Hover = Color("#1D443D");

    readonly bool upper;
    readonly Ellipse dot = new() { Width = 10, Height = 10, Fill = Red, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock label = new() { Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontWeight = FontWeights.SemiBold };
    readonly TextBlock time = new() { Foreground = Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    readonly StackPanel wave = new() { Orientation = Orientation.Horizontal, Height = 24, Margin = new Thickness(12, 0, 0, 0) };
    readonly Border stop, discard;
    readonly double[] levels = new double[Bars];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer away = new();
    Session session;
    int frame;

    public event Action<Session> StopClicked, DiscardClicked, OpenClicked;

    public Pill(bool upper)
    {
        this.upper = upper;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Title = "Speakling Anzeige";
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;

        for (var i = 0; i < Bars; i++)
            wave.Children.Add(new Border { Width = 3, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Mint, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
        stop = Button("M4,4 H14 V14 H4 Z", true, "Beenden", () => StopClicked?.Invoke(session));
        discard = Button("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", false, "Verwerfen", () => DiscardClicked?.Invoke(session));
        stop.Margin = new Thickness(12, 0, 0, 0);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var e in new UIElement[] { dot, label, wave, time, stop, discard }) row.Children.Add(e);
        var body = new Border
        {
            Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(23), MinHeight = 46,
            Padding = new Thickness(18, 6, 10, 6), Margin = new Thickness(16), Child = row,
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = .35, Direction = 270 },
        };
        body.MouseLeftButtonUp += (_, _) => { if (session is { Notes: true, Phase: Phase.Done }) { OpenClicked?.Invoke(session); Hide(); } };
        Content = body;

        timer.Tick += (_, _) => Draw();
        away.Tick += (_, _) => { away.Stop(); Hide(); };
        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); // nie aktivieren, nicht in Alt+Tab
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) timer.Start(); else timer.Stop(); };
    }

    static Border Button(string path, bool filled, string tip, Action click)
    {
        var shape = new Path { Data = Geometry.Parse(path), Width = 18, Height = 18, Stroke = Ink, StrokeThickness = 1.8, Fill = filled ? Ink : null, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        var b = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Brushes.Transparent, Child = shape, ToolTip = tip, Cursor = Cursors.Hand };
        shape.HorizontalAlignment = HorizontalAlignment.Center;
        shape.VerticalAlignment = VerticalAlignment.Center;
        b.MouseEnter += (_, _) => b.Background = Hover;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    static Visibility If(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    public void Update(Session s)
    {
        if (s != session) Array.Clear(levels, 0, Bars);
        session = s;
        away.Stop();
        var recording = s.Phase == Phase.Recording;
        var trouble = s.Phase is Phase.Recording or Phase.Working && s.Message != "";
        dot.Fill = recording || s.Phase == Phase.Failed ? Red : Mint;
        dot.Opacity = 1;
        wave.Visibility = time.Visibility = If(recording);
        stop.Visibility = If(recording && s.Continuous);
        // Notizen lassen sich hier nicht verwerfen: ein Fehlklick würde ein ganzes Gespräch kosten
        discard.Visibility = If(!s.Notes && (s.Phase == Phase.Working && trouble || recording && s.Continuous) || s.Notes && s.Phase == Phase.Working && trouble);
        label.Text = s.Message != "" ? s.Message : recording ? (s.Notes ? "Notizen" : "Diktat") : "Wird umgewandelt";
        Cursor = s.Notes && s.Phase == Phase.Done ? Cursors.Hand : Cursors.Arrow;
        if (s.Phase == Phase.Gone) { Hide(); return; }
        if (s.Phase is Phase.Done or Phase.Failed)
        {
            away.Interval = TimeSpan.FromSeconds(s.Phase == Phase.Failed ? 5 : s.Notes ? 8 : 1.6);
            away.Start();
        }
        if (!IsVisible) Show();
        Place();
        Draw();
    }

    void Draw()
    {
        frame++;
        if (session?.Phase == Phase.Working) dot.Opacity = .35 + .65 * Math.Abs(Math.Sin(frame * .1));
        if (session?.Phase != Phase.Recording) return;
        Array.Copy(levels, 1, levels, 0, Bars - 1);
        levels[Bars - 1] = Math.Min(1, Math.Sqrt(session.Level) * 1.9);
        for (var i = 0; i < Bars; i++) ((Border)wave.Children[i]).Height = 3 + levels[i] * 21;
        var t = TimeSpan.FromMilliseconds(session.Milliseconds);
        time.Text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    void Place()
    {
        if (!IsVisible) return;
        var h = new WindowInteropHelper(this).Handle;
        var area = System.Windows.Forms.Screen.FromHandle(GetForegroundWindow()).WorkingArea;
        GetWindowRect(h, out var me);
        int w = me.Right - me.Left, height = me.Bottom - me.Top;
        SetWindowPos(h, (IntPtr)(-1), area.Left + (area.Width - w) / 2, area.Bottom - height * (upper ? 2 : 1) + (upper ? height / 4 : 0), 0, 0, 0x0001 | 0x0010);
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
}
