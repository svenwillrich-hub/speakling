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
    const int Bars = 12;

    static Brush Color(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
    internal static readonly Brush Panel = Color("#0C2723"), Line = Color("#2C5049"), Ink = Color("#E9F7F2"), Soft = Color("#9FBFB6"),
        Mint = Color("#8CF0D3"), Red = Color("#FF6B52"), Hover = Color("#1D443D");

    readonly bool upper;
    readonly Ellipse dot = new() { Width = 8, Height = 8, Fill = Red, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock label = new() { Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.SemiBold };
    readonly TextBlock time = new() { Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 2, 0) };
    readonly StackPanel wave = new() { Orientation = Orientation.Horizontal, Height = 16, Margin = new Thickness(8, 0, 0, 0) };
    readonly Border stop, discard, hide, body;
    readonly StackPanel card = new() { Margin = new Thickness(0, 6, 2, 4), Visibility = Visibility.Collapsed };
    readonly Ellipse[] marks = new Ellipse[Steps.Count];
    readonly TextBlock[] names = new TextBlock[Steps.Count], values = new TextBlock[Steps.Count];
    readonly TextBlock total = new() { Foreground = Ink, FontSize = 12, FontWeight = FontWeights.SemiBold };
    readonly TextBlock why = new() { Foreground = Mint, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 230, Margin = new Thickness(0, 6, 0, 0) };
    readonly TextBlock click = new() { Foreground = Soft, FontSize = 11, Margin = new Thickness(0, 6, 0, 0) };
    readonly Func<bool> details, hover;
    bool closed, toggled; // eben zugeklickt: erst beim nächsten Hinzeigen wieder öffnen; letzter Klick hat umgeschaltet
    readonly System.Diagnostics.Stopwatch stepClock = new();
    int activeStep = -1;
    Session dismissed;
    readonly double[] levels = new double[Bars];
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer away = new();
    readonly System.Diagnostics.Stopwatch shown = new();
    Session session;
    int frame;
    bool small, pressed, moving;
    double[] spot; // null: unten in der Mitte
    System.Windows.Forms.Screen screen; // bleibt während einer Aufnahme derselbe
    Point grip;
    Rect gripWindow;

    /// <summary>Verschoben, null heißt zurückgesetzt.</summary>
    public event Action<double[]> SpotChanged;
    /// <summary>Dauer je Schritt offen lassen oder nicht.</summary>
    public event Action<bool> DetailsChanged;
    public event Action<Session> StopClicked, DiscardClicked, OpenClicked;

    public Pill(bool upper, double[] spot, Func<bool> details, Func<bool> hover)
    {
        this.upper = upper;
        this.spot = spot;
        this.details = details;
        this.hover = hover;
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
        FontSize = 12;

        for (var i = 0; i < Bars; i++)
            wave.Children.Add(new Border { Width = 2, Height = 2, CornerRadius = new CornerRadius(1), Background = Mint, Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
        stop = Button("M4,4 H14 V14 H4 Z", true, "Beenden", () => StopClicked?.Invoke(session));
        discard = Button("M4.5,4.5 L13.5,13.5 M13.5,4.5 L4.5,13.5", false, "Verwerfen", () => DiscardClicked?.Invoke(session));
        hide = Button("M4.5,9 H13.5", false, "Ausblenden, läuft weiter", () => { dismissed = session; Hide(); });
        stop.Margin = new Thickness(6, 0, 0, 0);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 24 }; // feste Höhe: nur die Breite ändert sich
        foreach (var e in new UIElement[] { dot, label, wave, time, stop, discard, hide }) row.Children.Add(e);
        for (var i = 0; i < Steps.Count; i++) card.Children.Add(StepRow(i));
        var sum = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(total, Dock.Right);
        sum.Children.Add(total);
        sum.Children.Add(new TextBlock { Text = "Nach dem Stopp", Foreground = Ink, FontSize = 12, FontWeight = FontWeights.SemiBold });
        card.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 6, 0, 0) });
        card.Children.Add(sum);
        card.Children.Add(why);
        card.Children.Add(click);
        var all = new StackPanel();
        all.Children.Add(card); // oben: so bleibt die Zeile am unteren Rand unter der Maus
        all.Children.Add(row);
        body = new Border
        {
            Background = Panel, BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(15), Opacity = .94, HorizontalAlignment = HorizontalAlignment.Center, // Windows öffnet Fenster nie schmaler als 136 Pixel
            Padding = new Thickness(11, 2, 9, 2), Margin = new Thickness(10), Child = all,
            Effect = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = .3, Direction = 270 },
        };
        body.MouseLeftButtonDown += Press;
        body.MouseMove += Move;
        body.MouseLeftButtonUp += (_, _) => Release();
        body.LostMouseCapture += (_, _) => { if (!pressed) return; pressed = false; if (moving) Dropped(); };
        body.MouseEnter += (_, _) => { if (session != null) Arrange(); };
        body.MouseLeave += (_, _) => { closed = false; if (session != null && !pressed) Arrange(); };
        Content = body;

        timer.Tick += (_, _) => Draw();
        away.Tick += (_, _) => { if (IsMouseOver) return; away.Stop(); Hide(); }; // wer hinzeigt, liest noch
        SizeChanged += (_, _) => Place();
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); // nie aktivieren, nicht in Alt+Tab
        };
        IsVisibleChanged += (_, _) => { if (IsVisible) timer.Start(); else timer.Stop(); };
    }

    UIElement StepRow(int i)
    {
        marks[i] = new Ellipse { Width = 9, Height = 9, StrokeThickness = 1.5, Margin = new Thickness(1, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        names[i] = new TextBlock { Text = Steps.Names[i], FontSize = 12 };
        values[i] = new TextBlock { FontSize = 12, Margin = new Thickness(28, 0, 0, 0) };
        var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
        DockPanel.SetDock(values[i], Dock.Right);
        foreach (var e in new UIElement[] { values[i], marks[i], names[i] }) line.Children.Add(e);
        return line;
    }

    void DrawSteps()
    {
        double after = 0;
        var slowest = session.Phase == Phase.Done ? Enumerable.Range(1, Steps.Count - 1).OrderByDescending(i => session.Times[i]).First() : -1;
        for (var i = 0; i < Steps.Count; i++)
        {
            bool done = i < session.Active, now = i == session.Active && session.Phase == Phase.Working;
            marks[i].Fill = done ? Mint : null;
            marks[i].Stroke = done || now ? Mint : Line;
            marks[i].Opacity = now ? dot.Opacity : 1;
            names[i].Foreground = values[i].Foreground = done || now ? Ink : Soft;
            var ms = session.Times[i] + (now ? stepClock.Elapsed.TotalMilliseconds : 0);
            values[i].Text = done && i == Steps.Polish && !session.Polished ? "aus" : done || now || ms > 0 ? Steps.Duration(ms) : "–"; // mehrere Abschnitte: Gemessenes bleibt stehen
            if (i > 0) after += ms;
            // Der längste Schritt fällt auf: dort lohnt sich Optimieren
            names[i].FontWeight = values[i].FontWeight = i == slowest ? FontWeights.Bold : FontWeights.Normal;
            if (i == slowest) names[i].Foreground = values[i].Foreground = Mint;
        }
        total.Text = Steps.Duration(Math.Max(0, after - session.Ahead));
        var look = slowest > 0 ? slowest : session.Active;
        var spent = look < Steps.Count ? session.Times[look] + (slowest > 0 ? 0 : stepClock.Elapsed.TotalMilliseconds) : 0;
        why.Text = Hint.For(look, spent, session.Times[Steps.Record], session.Reason);
        why.Visibility = If(why.Text != "");
        click.Text = details() ? "Klicken schließt das wieder" : "Klicken lässt das offen";
        click.Visibility = If(body.IsMouseOver);
    }

    internal static Border Button(string path, bool filled, string tip, Action click)
    {
        var shape = new Path { Data = Geometry.Parse(path), Width = 18, Height = 18, LayoutTransform = new ScaleTransform(.72, .72), Stroke = Ink, StrokeThickness = 1.8, Fill = filled ? Ink : null, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        var b = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = Brushes.Transparent, Child = shape, ToolTip = tip, Cursor = Cursors.Hand };
        shape.HorizontalAlignment = HorizontalAlignment.Center;
        shape.VerticalAlignment = VerticalAlignment.Center;
        b.MouseEnter += (_, _) => b.Background = Hover;
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonDown += (_, e) => e.Handled = true; // Knöpfe verschieben nichts
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        return b;
    }

    static Visibility If(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    public void Update(Session s)
    {
        if (s != session)
        {
            Array.Clear(levels, 0, Bars);
            screen = System.Windows.Forms.Screen.FromHandle(GetForegroundWindow());
            shown.Restart();
            activeStep = -1;
        }
        session = s;
        if (s.Active != activeStep) { activeStep = s.Active; stepClock.Restart(); }
        away.Stop();
        if (s == dismissed && s.Phase is (Phase.Recording or Phase.Working)) return; // ausgeblendet, meldet sich erst zum Schluss
        if (s == dismissed && !s.Notes && s.Phase == Phase.Done) return;
        if (s.Phase == Phase.Gone) { Hide(); return; }
        Arrange();
        if (s.Phase is Phase.Done or Phase.Failed)
        {
            away.Interval = TimeSpan.FromSeconds(s.Phase == Phase.Failed ? 5 : s.Notes ? 8 : card.Visibility == Visibility.Visible ? 4 : 1.2);
            away.Start();
        }
        if (!IsVisible) Show();
        Place();
        Draw();
    }

    /// <summary>Lange Aufnahmen: Nach ein paar Sekunden bleiben nur Punkt und Zeit. Wer hinzeigt, sieht wieder alles.</summary>
    bool Small => session.Phase == Phase.Recording && session.Continuous && !body.IsMouseOver && !moving && shown.Elapsed.TotalSeconds > 4;

    /// <summary>Gibt es Schritte zu zeigen?</summary>
    bool Steppable => !session.Notes && session.Phase is (Phase.Working or Phase.Done);

    void Arrange()
    {
        var s = session;
        bool recording = s.Phase == Phase.Recording, working = s.Phase == Phase.Working, over = body.IsMouseOver;
        var trouble = (recording || working) && s.Message != "";
        small = Small;
        dot.Fill = recording || s.Phase == Phase.Failed ? Red : Mint;
        dot.Opacity = 1;
        wave.Visibility = If((recording || working) && !small && !trouble);
        time.Visibility = If(recording && s.Continuous);
        label.Text = s.Message != "" ? s.Message : "Notizen";
        label.Visibility = If(s.Message != "" || recording && s.Notes && !small);
        stop.Visibility = If(recording && s.Continuous && !small);
        // Notizen lassen sich hier nicht verwerfen: ein Fehlklick würde ein ganzes Gespräch kosten
        discard.Visibility = If(!s.Notes && (working && trouble || recording && s.Continuous && !small) || s.Notes && working && trouble);
        // Schließen: Notizen laufen dabei weiter, fertige Diktate verschwinden sofort
        hide.Visibility = If(over && (s.Notes && recording || s.Phase is Phase.Done or Phase.Failed || working && !trouble));
        // Bei Notizen sagen die Zeiten wenig, sie laufen nebenher
        var steps = Steppable && !closed && (details() || over && hover());
        card.Visibility = If(steps);
        body.CornerRadius = new CornerRadius(steps ? 14 : 15);
        if (steps) DrawSteps();
        body.Cursor = s.Notes && s.Phase == Phase.Done || Steppable ? Cursors.Hand : Cursors.SizeAll;
    }

    void Draw()
    {
        frame++;
        if (session == null) return;
        if (small != Small) Arrange();
        if (session.Phase == Phase.Working)
        {
            dot.Opacity = .35 + .65 * Math.Abs(Math.Sin(frame * .1));
            for (var i = 0; i < Bars; i++) ((Border)wave.Children[i]).Height = 2 + 5 * Math.Max(0, Math.Sin(frame * .25 - i * .55));
            if (card.IsVisible) DrawSteps();
        }
        if (session.Phase != Phase.Recording) return;
        Array.Copy(levels, 1, levels, 0, Bars - 1);
        levels[Bars - 1] = Math.Min(1, Math.Sqrt(session.Level) * 1.9);
        for (var i = 0; i < Bars; i++) ((Border)wave.Children[i]).Height = 2 + levels[i] * 13;
        if (small) dot.Opacity = .45 + .55 * levels[Bars - 1]; // auch klein ist zu sehen, dass der Ton ankommt
        var t = TimeSpan.FromMilliseconds(session.Milliseconds);
        time.Text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    void Place()
    {
        if (!IsVisible || moving || screen == null) return;
        var h = new WindowInteropHelper(this).Handle;
        GetWindowRect(h, out var me);
        var a = screen.WorkingArea;
        var (x, y) = Spot.Place(a.Left, a.Top, a.Width, a.Height, me.Right - me.Left, me.Bottom - me.Top, spot, upper);
        SetWindowPos(h, (IntPtr)(-1), x, y, 0, 0, 0x0001 | 0x0010);
    }

    /* Verschieben von Hand: DragMove von WPF würde dem aktiven Fenster den Fokus nehmen */

    void Press(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { if (toggled) Toggle(); SpotChanged?.Invoke(spot = null); Place(); return; }
        toggled = false;
        GetCursorPos(out grip);
        GetWindowRect(new WindowInteropHelper(this).Handle, out gripWindow);
        pressed = body.CaptureMouse();
    }

    void Move(object sender, MouseEventArgs e)
    {
        if (!pressed) return;
        GetCursorPos(out var now);
        int dx = now.X - grip.X, dy = now.Y - grip.Y;
        if (!moving && Math.Abs(dx) + Math.Abs(dy) < 5) return;
        MoveBy(dx, dy);
    }

    void MoveBy(int dx, int dy)
    {
        moving = true;
        SetWindowPos(new WindowInteropHelper(this).Handle, (IntPtr)(-1), gripWindow.Left + dx, gripWindow.Top + dy, 0, 0, 0x0001 | 0x0010);
    }

    void Release()
    {
        if (!pressed) return;
        pressed = false;
        body.ReleaseMouseCapture();
        if (moving) Dropped();
        else if (session is { Notes: true, Phase: Phase.Done }) { OpenClicked?.Invoke(session); Hide(); }
        else if (session != null && Steppable) Toggle();
    }

    void Toggle()
    {
        toggled = true;
        closed = details();
        DetailsChanged?.Invoke(!closed);
        Arrange();
    }

    /// <summary>Der neue Platz gilt ab jetzt auch für die nächsten Aufnahmen.</summary>
    void Dropped()
    {
        moving = false;
        GetWindowRect(new WindowInteropHelper(this).Handle, out var me);
        int w = me.Right - me.Left, h = me.Bottom - me.Top;
        screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(me.Left + w / 2, me.Top + h / 2));
        var a = screen.WorkingArea;
        SpotChanged?.Invoke(spot = Spot.From(a.Left, a.Top, a.Width, a.Height, me.Left, me.Top, w, h));
        Place();
    }

#if SELBSTTEST
    public void MoveForTest(int dx, int dy)
    {
        GetWindowRect(new WindowInteropHelper(this).Handle, out gripWindow);
        MoveBy(dx, dy);
        Dropped();
    }
#endif

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int index, int value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
}
