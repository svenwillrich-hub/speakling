using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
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
        FontSize = 15;
        MinWidth = 320;
        MinHeight = 180;
        Topmost = true;
        ShowActivated = false; // die Besprechung behält den Fokus
        Position();

        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 23, Margin = new Thickness(18, 14, 18, 14) };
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
            var r = RestoreBounds;
            if (r.IsEmpty) return;
            settings.LiveBounds = new[] { r.Left, r.Top, r.Width, r.Height };
            settings.Save();
        };
    }

    /// <summary>Wo es zuletzt stand, sonst unten rechts. Auf einem abgezogenen Bildschirm wäre es verloren.</summary>
    void Position()
    {
        var area = SystemParameters.WorkArea;
        (Width, Height) = (460, 300);
        (Left, Top) = (area.Right - Width - 16, area.Bottom - Height - 16);
        if (settings.LiveBounds is not { Length: 4 } b) return;
        var all = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!all.Contains(new Rect(b[0] + 40, b[1] + 5, 60, 30))) return;
        (Left, Top, Width, Height) = (b[0], b[1], b[2], b[3]);
    }

    static Button Button(string label, Action click)
    {
        var b = new Button { Content = label, Foreground = Ink, Background = Color("#1D443D"), BorderBrush = Line, Padding = new Thickness(14, 5, 14, 6), Margin = new Thickness(8, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand };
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
    public string Fixed => text.Text;
    public string Open => draft.Text;
#endif
}
