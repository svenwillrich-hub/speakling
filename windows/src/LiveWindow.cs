using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Speakling;

/// <summary>Mitschrift während der Notizen. Hell wie die Website. Fester Text ist dunkel, was sich noch ändern kann, blasser.</summary>
sealed class LiveWindow : Window
{
    static Brush Color(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
    static readonly Brush Panel = Color("#F3F6F5"), Card = Color("#FFFFFF"), Line = Color("#CFDAD6"), Ink = Color("#10211E"), Soft = Color("#586B67"), Red = Color("#B3301B");

    // Schmale Bildlaufleiste ohne Pfeile
    const string SlimBar = @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
        <Setter Property='Width' Value='12'/><Setter Property='MinWidth' Value='12'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
        <Border Background='#A9BBB6' CornerRadius='3' Margin='3,2'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";

    readonly Settings settings;
    readonly StackPanel rows = new() { Margin = new Thickness(18, 14, 18, 14) };
    readonly StackPanel listening = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 0, 18, 18), Visibility = Visibility.Collapsed };
    readonly TextBlock hint = new() { FontSize = 15, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center };
    TextBox field; // offen, solange gerade ein Name eingegeben wird
    readonly ScrollViewer scroll;
    readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
    readonly Button copy, main;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly IntPtr front = GetForegroundWindow();
    double opened, border;
    Session session;

    public event Action<Session> StopClicked, CopyClicked;
    public event Action OpenClicked;
    public event Action<Session, Line, string> Renamed;

    public LiveWindow(Settings settings)
    {
        this.settings = settings;
        Title = "Speakling Mitschrift";
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Speakling;component/speakling.ico"));
        Background = Panel;
        Foreground = Ink;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 17;
        MinWidth = 320;
        MinHeight = 180;
        Topmost = true;
        ShowActivated = false; // die Besprechung behält den Fokus
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) => Snap();
        Loaded += (_, _) => { Snap(); opened = ActualWidth; }; // jetzt ist auch der unsichtbare Rand bekannt

        listening.Children.Add(hint);
        for (var i = 0; i < 3; i++) listening.Children.Add(Dot(i));
        var page = new StackPanel();
        page.Children.Add(rows);
        page.Children.Add(listening);
        scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true };
        AutomationProperties.SetName(scroll, "Mitschrift");
        scroll.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), System.Windows.Markup.XamlReader.Parse(SlimBar));
        copy = Button("Kopieren", () => { CopyClicked?.Invoke(session); copy.Content = "Kopiert"; });
        main = Button("Beenden", () => { if (session.Phase == Phase.Recording) StopClicked?.Invoke(session); else OpenClicked?.Invoke(); });
        var bar = new DockPanel { Margin = new Thickness(18, 10, 12, 10) };
        foreach (var b in new[] { main, copy }) { DockPanel.SetDock(b, Dock.Right); bar.Children.Add(b); }
        bar.Children.Add(status);
        var foot = new Border { Child = bar, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(foot, Dock.Bottom);
        var all = new DockPanel();
        all.Children.Add(foot);
        all.Children.Add(scroll);
        Content = all;

        timer.Tick += (_, _) => Status();
        timer.Start();
        Closing += (_, _) =>
        {
            timer.Stop();
            if (session != null) session.Watched = false;
            if (WindowState != WindowState.Normal || Math.Abs(ActualWidth - opened) < 2) return;
            settings.LiveWidth = ActualWidth - border; // ohne den unsichtbaren Rand
            settings.Save();
        };
    }

    /// <summary>Rechts über die volle Höhe, auf dem Bildschirm, an dem gerade gearbeitet wird.</summary>
    void Snap()
    {
        var h = new WindowInteropHelper(this).Handle;
        var a = System.Windows.Forms.Screen.FromHandle(front).WorkingArea;
        SetWindowPos(h, IntPtr.Zero, a.Left, a.Top, 0, 0, 0x0015); // erst auf den Bildschirm, damit dessen Vergrößerung gilt
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var width = settings.LiveWidth > 0 ? settings.LiveWidth * scale : Math.Min(Math.Max(a.Width * .3, 420 * scale), 640 * scale);
        var w = (int)Math.Min(width, a.Width);
        // Windows rechnet einen unsichtbaren Rand mit, ohne Ausgleich bliebe eine Lücke
        int left = 0, right = 0, bottom = 0;
        if (GetWindowRect(h, out var all) && DwmGetWindowAttribute(h, 9, out var seen, 16) == 0 && seen.Right > seen.Left)
            (left, right, bottom) = (seen.Left - all.Left, all.Right - seen.Right, all.Bottom - seen.Bottom);
        border = (left + right) / scale;
        SetWindowPos(h, IntPtr.Zero, a.Right - w - left, a.Top, w + left + right, a.Height + bottom, 0x0014);
    }

    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Box r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out Box r, int size);

    /// <summary>Einer von drei Punkten, die nacheinander aufleuchten, solange zugehört wird.</summary>
    static FrameworkElement Dot(int i)
    {
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Red, Margin = new Thickness(i == 0 ? 9 : 5, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (SystemParameters.ClientAreaAnimation) // in Windows abgeschaltet: Punkte stehen still
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(.2, 1, TimeSpan.FromMilliseconds(500)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(i * 220) });
        return dot;
    }

    static Button Button(string label, Action click)
    {
        var b = new Button { Content = label, Foreground = Ink, Background = Card, BorderBrush = Line, FontSize = 15, Padding = new Thickness(14, 5, 14, 6), Margin = new Thickness(8, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand };
        var shape = new FrameworkElementFactory(typeof(Border), "B");
        foreach (var (p, from) in new[] { (Border.BackgroundProperty, BackgroundProperty), (Border.PaddingProperty, PaddingProperty), (Border.BorderBrushProperty, BorderBrushProperty) })
            shape.SetValue(p, new TemplateBindingExtension(from));
        shape.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        shape.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        shape.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var template = new ControlTemplate(typeof(Button)) { VisualTree = shape };
        foreach (var p in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var t = new Trigger { Property = p, Value = true };
            t.Setters.Add(new Setter(Border.BorderBrushProperty, Ink, "B"));
            template.Triggers.Add(t);
        }
        b.Template = template;
        b.Click += (_, _) => click();
        return b;
    }

    public void Update(Session s)
    {
        if (s != session)
        {
            if (session != null) session.Watched = false;
            session = s;
        }
        s.Watched = true;
        var follow = scroll.VerticalOffset >= scroll.ScrollableHeight - 30; // wer zurückgeblättert hat, bleibt dort
        if (Refill())
        {
            copy.Content = "Kopieren";
            if (follow) scroll.ScrollToEnd();
        }
        Status();
    }

    /// <summary>Ein Absatz: darüber Name und Zeit, darunter der Text.</summary>
    sealed class Row : StackPanel
    {
        public Line Line = new();
        public readonly DockPanel Head = new() { LastChildFill = false, Margin = new Thickness(0, 0, 0, 1) };
        public readonly TextBlock Who = new() { FontSize = 14.5, FontWeight = FontWeights.SemiBold };
        readonly TextBlock time = new() { FontSize = 14, Foreground = Soft, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        readonly Run text = new(), draft = new() { Foreground = Soft };

        public Row()
        {
            Margin = new Thickness(0, 0, 0, 14);
            Head.Children.Add(Who);
            Head.Children.Add(time);
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 25 };
            block.Inlines.Add(text);
            block.Inlines.Add(draft);
            Children.Add(Head);
            Children.Add(block);
        }

        public bool Show(Line l, string at)
        {
            var same = l.Who == Line.Who && at == time.Text && l.Text == Line.Text && l.Draft == Line.Draft && l.Person == Line.Person;
            Line = l;
            if (same) return false;
            Who.Text = l.Who;
            Who.Foreground = l.Person < 0 ? Voices[0] : Voices[1 + l.Person % (Voices.Length - 1)];
            Who.Cursor = l.Person < 0 ? null : System.Windows.Input.Cursors.Hand;
            Who.ToolTip = l.Person < 0 ? null : "Klicken und Namen eingeben";
            time.Text = at;
            text.Text = l.Text;
            draft.Text = l.Text != "" && l.Draft != "" ? " " + l.Draft : l.Draft;
            return true;
        }
    }

    static readonly Brush[] Voices = new[] { "#0B6E5F", "#2F5FA8", "#A34A12", "#7A4BB0", "#A8326B", "#5D6612" }.Select(Color).ToArray();

    bool Refill()
    {
        var lines = session.Lines;
        if (field != null) return false; // nicht unter den Fingern umbauen
        var changed = rows.Children.Count != lines.Length;
        if (rows.Children.Count > lines.Length) rows.Children.RemoveRange(lines.Length, rows.Children.Count - lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (i == rows.Children.Count)
            {
                var row = new Row();
                row.Who.MouseLeftButtonUp += (_, _) => Rename(row);
                rows.Children.Add(row);
            }
            changed |= ((Row)rows.Children[i]).Show(lines[i], session.Began is { } b ? lines[i].Time(b) : lines[i].Clock);
        }
        return changed;
    }

    void Rename(Row row)
    {
        if (row.Line.Person < 0 || field != null) return;
        var (line, old) = (row.Line, row.Line.Who);
        var box = field = new TextBox
        {
            Text = old, FontSize = 14.5, MinWidth = 180, MaxLength = 60, Padding = new Thickness(5, 1, 5, 2),
            Background = Card, Foreground = Ink, CaretBrush = Ink, BorderBrush = Soft,
        };
        AutomationProperties.SetName(box, "Name für " + old);
        row.Who.Visibility = Visibility.Collapsed;
        row.Head.Children.Insert(0, box);
        void Close(bool save)
        {
            if (field != box) return;
            field = null;
            row.Head.Children.Remove(box);
            row.Who.Visibility = Visibility.Visible;
            var name = box.Text.Trim();
            if (save && name != "" && name != old) Renamed?.Invoke(session, line, name); else Refill();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) Close(true);
            if (e.Key == System.Windows.Input.Key.Escape) Close(false);
        };
        box.LostKeyboardFocus += (_, _) => Close(true);
        Activate();
        box.Focus();
        box.SelectAll();
    }

    void Status()
    {
        if (session == null) return;
        var recording = session.Phase == Phase.Recording;
        var t = TimeSpan.FromMilliseconds(session.Milliseconds);
        status.Text = session.Phase switch
        {
            Phase.Recording when session.Message != "" => session.Message,
            Phase.Recording => $"●  {(int)t.TotalMinutes}:{t.Seconds:00}",
            Phase.Working => session.Message != "" ? session.Message : "Letzte Sätze kommen noch",
            Phase.Done => "Im Verlauf gespeichert",
            _ => session.Message,
        };
        status.Foreground = recording && session.Message == "" ? Red : Ink;
        listening.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        hint.Text = session.Began == null ? "Gleich geht es los" : "Ich höre zu";
        copy.IsEnabled = rows.Children.Count > 0;
        main.Content = recording ? "Beenden" : "Verlauf öffnen";
        main.Visibility = session.Phase == Phase.Working ? Visibility.Collapsed : Visibility.Visible;
    }

#if SELBSTTEST
    public void RenameForTest(string name)
    {
        var row = rows.Children.OfType<Row>().First(r => r.Line.Person >= 0);
        Rename(row);
        if (field != null) { field.Text = name; field.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(field), 0, System.Windows.Input.Key.Enter) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent }); }
    }

    public string Where()
    {
        var h = new WindowInteropHelper(this).Handle;
        DwmGetWindowAttribute(h, 9, out var r, 16);
        return $"links {r.Left}, oben {r.Top}, rechts {r.Right}, unten {r.Bottom}; Bildschirm {System.Windows.Forms.Screen.FromHandle(h).WorkingArea}";
    }

    public string Fixed => string.Join(" / ", rows.Children.OfType<Row>().Select(r => $"{r.Line.Clock} {r.Line.Who}: {r.Line.Text}"));
    public string Open => string.Join(" / ", rows.Children.OfType<Row>().Where(r => r.Line.Draft != "").Select(r => $"{r.Line.Clock} {r.Line.Who}: {r.Line.Draft}"));
#endif
}
