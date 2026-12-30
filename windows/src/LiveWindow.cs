using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Speakling;

/// <summary>Mitschrift während der Notizen. Fester Text ist hell, was sich noch ändern kann, blasser.</summary>
sealed class LiveWindow : Window
{
    static Brush Color(string hex) { var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
    static readonly Brush Panel = Color("#0C2723"), Line = Color("#2C5049"), Ink = Color("#E9F7F2"), Soft = Color("#9FBFB6"), Red = Color("#FF6B52");

    // Schmale dunkle Bildlaufleiste, die von Windows ist hell
    const string SlimBar = @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
        <Setter Property='Width' Value='12'/><Setter Property='MinWidth' Value='12'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
        <Border Background='#3F6B62' CornerRadius='3' Margin='3,2'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";

    readonly Settings settings;
    readonly Run text = new(), draft = new() { Foreground = Soft };
    readonly ScrollViewer scroll;
    readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
    readonly Button copy, main;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly IntPtr front = GetForegroundWindow();
    double opened, border;
    Session session;

    public event Action<Session> StopClicked, CopyClicked;
    public event Action OpenClicked;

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

        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 27, Margin = new Thickness(18, 14, 18, 14) };
        block.Inlines.Add(text);
        block.Inlines.Add(draft);
        scroll = new ScrollViewer { Content = block, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = true };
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

    static Button Button(string label, Action click)
    {
        var b = new Button { Content = label, Foreground = Ink, Background = Color("#1D443D"), BorderBrush = Line, FontSize = 15, Padding = new Thickness(14, 5, 14, 6), Margin = new Thickness(8, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand };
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
        var (done, open) = (s.Text, s.Draft);
        if (done != text.Text || open != draft.Text)
        {
            text.Text = done;
            draft.Text = done != "" && open != "" ? " " + open : open;
            copy.Content = "Kopieren";
            if (follow) scroll.ScrollToEnd();
        }
        Status();
    }

    void Status()
    {
        if (session == null) return;
        var recording = session.Phase == Phase.Recording;
        var t = TimeSpan.FromMilliseconds(session.Milliseconds);
        status.Text = session.Phase switch
        {
            Phase.Recording when session.Message != "" => session.Message,
            Phase.Recording => $"●  {(int)t.TotalMinutes}:{t.Seconds:00}" + (text.Text + draft.Text == "" ? "  Gleich geht es los" : ""),
            Phase.Working => session.Message != "" ? session.Message : "Letzte Sätze kommen noch",
            Phase.Done => "Im Verlauf gespeichert",
            _ => session.Message,
        };
        status.Foreground = recording && session.Message == "" ? Red : Ink;
        copy.IsEnabled = text.Text + draft.Text != "";
        main.Content = recording ? "Beenden" : "Verlauf öffnen";
        main.Visibility = session.Phase == Phase.Working ? Visibility.Collapsed : Visibility.Visible;
    }

#if SELBSTTEST
    public string Where()
    {
        var h = new WindowInteropHelper(this).Handle;
        DwmGetWindowAttribute(h, 9, out var r, 16);
        return $"links {r.Left}, oben {r.Top}, rechts {r.Right}, unten {r.Bottom}; Bildschirm {System.Windows.Forms.Screen.FromHandle(h).WorkingArea}";
    }

    public string Fixed => text.Text;
    public string Open => draft.Text;
#endif
}
