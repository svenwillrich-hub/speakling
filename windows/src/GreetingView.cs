using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Speakling;

/// <summary>Zeichnet die Begrüßung über die Einstellungen. Ein Klick überspringt sie. Den Ablauf rechnet Greeting.cs.</summary>
sealed class GreetingView : Grid
{
    static Color Hex(string s) { return (Color)ColorConverter.ConvertFromString(s); }
    static readonly Color Panel = Hex("#0C2723"), Mint = Hex("#8CF0D3"), Ink = Hex("#E9F7F2"), Soft = Hex("#9FBFB6");
    static readonly Color[] Colors = { Mint, Hex("#F3B184"), Hex("#9CC4F5"), Hex("#CDB2F0") };

    readonly Stopwatch clock = new Stopwatch();
    readonly Stage stage = new Stage();
    readonly TextBlock[] lines;
    readonly double length;
    readonly Action chime;
    bool rung;

    public GreetingView(string title, string hint, double length, Action chime)
    {
        this.length = length;
        this.chime = chime;
        Background = new SolidColorBrush(Panel);
        Cursor = System.Windows.Input.Cursors.Hand;
        Focusable = true;
        FocusVisualStyle = null;
        Opacity = 0;
        AutomationProperties.SetName(this, title + ". " + hint);
        lines = new[] { Line(title, 30, Ink, FontWeights.SemiBold), Line(hint, 16, Soft, FontWeights.Normal) };
        var all = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 30, 30) };
        all.Children.Add(stage);
        foreach (var l in lines) all.Children.Add(l);
        Children.Add(all);
        MouseLeftButtonUp += (_, e) => { e.Handled = true; Leave(); };
        KeyDown += (_, e) => { e.Handled = true; Leave(); };
        Loaded += (_, __) => { clock.Start(); CompositionTarget.Rendering += Draw; Focus(); };
        Unloaded += (_, __) => CompositionTarget.Rendering -= Draw;
    }

    static TextBlock Line(string text, double size, Color color, FontWeight weight)
    {
        return new TextBlock
        {
            Text = text, FontSize = size, FontWeight = weight, Foreground = new SolidColorBrush(color), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 440, Margin = new Thickness(0, 0, 0, 10), RenderTransform = new TranslateTransform(),
        };
    }

    void Draw(object sender, EventArgs e)
    {
        var t = clock.Elapsed.TotalSeconds;
        if (t >= length) { Leave(); return; }
        if (!rung && t >= Greeting.Hit) { rung = true; chime(); }
        Opacity = Greeting.Cover(t, length);
        stage.Time = SystemParameters.ClientAreaAnimation ? t : 100; // in Windows abgeschaltet: gleich das fertige Bild
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i].Opacity = Greeting.Text(stage.Time, i);
            ((TranslateTransform)lines[i].RenderTransform).Y = 14 * (1 - lines[i].Opacity);
        }
        stage.InvalidateVisual();
    }

    void Leave()
    {
        CompositionTarget.Rendering -= Draw;
        var parent = Parent as Panel;
        if (parent != null) parent.Children.Remove(this);
    }

    /// <summary>Scheibe mit Balken oder Häkchen, Wellen und Funken.</summary>
    sealed class Stage : FrameworkElement
    {
        public double Time;

        public Stage() { Height = 260; IsHitTestVisible = false; }

        static Brush Paint(Color c, double opacity) { var b = new SolidColorBrush(c) { Opacity = opacity }; b.Freeze(); return b; }
        static Pen Stroke(Color c, double opacity, double width) { var p = new Pen(Paint(c, opacity), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }

        protected override void OnRender(DrawingContext d)
        {
            const double R = 46;
            var t = Time;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            for (var i = 0; i < Greeting.Waves; i++)
            {
                var w = Greeting.Wave(t, i);
                if (w > 0 && w < 1) d.DrawEllipse(null, Stroke(Mint, .55 * (1 - w), 2.5), c, R + 80 * w, R + 80 * w);
            }
            var s = Greeting.Spark(t);
            if (s > 0 && s < 1) for (var i = 0; i < Greeting.Sparks; i++)
            {
                double a = (i + .5) * 2 * Math.PI / Greeting.Sparks, from = R + 10 + 58 * s, to = from + 14 * (1 - s);
                d.DrawLine(Stroke(Colors[i % Colors.Length], 1 - s * s, 4), new Point(c.X + Math.Cos(a) * from, c.Y + Math.Sin(a) * from), new Point(c.X + Math.Cos(a) * to, c.Y + Math.Sin(a) * to));
            }
            d.PushTransform(new ScaleTransform(Greeting.Disc(t), Greeting.Disc(t), c.X, c.Y));
            d.DrawEllipse(Paint(Mint, 1), null, c, R, R);
            for (var i = 0; i < 3; i++)
            {
                double h = Greeting.Bar(t, i) * (i == 1 ? 21 : 14), x = c.X + (i - 1) * 17;
                if (h > .5) d.DrawLine(Stroke(Panel, 1, 8), new Point(x, c.Y - h), new Point(x, c.Y + h));
            }
            // Häkchen: erst der kurze Strich, dann der lange
            var k = Greeting.Tick(t);
            if (k > 0)
            {
                Point p1 = new Point(c.X - 19, c.Y + 1), p2 = new Point(c.X - 6, c.Y + 14), p3 = new Point(c.X + 20, c.Y - 13);
                var pen = Stroke(Panel, 1, 8);
                d.DrawLine(pen, p1, p1 + (p2 - p1) * Math.Min(1, k * 3));
                if (k > 1 / 3.0) d.DrawLine(pen, p2, p2 + (p3 - p2) * ((k * 3 - 1) / 2));
            }
            d.Pop();
        }
    }
}
