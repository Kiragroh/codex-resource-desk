using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ResourceDesk.App;

/// <summary>A small status glyph. Only visible working glyphs have a rendering clock.</summary>
public sealed class ChatStatusIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(ChatStatusIcon), new FrameworkPropertyMetadata("idle", FrameworkPropertyMetadataOptions.AffectsRender, Changed));
    static readonly DependencyProperty AngleProperty = DependencyProperty.Register("Angle", typeof(double), typeof(ChatStatusIcon), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    internal bool IsAnimating { get; private set; }
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0, 138, 201));
    static readonly Brush Purple = new SolidColorBrush(Color.FromRgb(180, 157, 210));
    static readonly Brush Quiet = new SolidColorBrush(Color.FromRgb(105, 124, 144));
    public ChatStatusIcon()
    {
        Width = Height = 20;
        Loaded += (_, _) => { SystemParameters.StaticPropertyChanged += MotionChanged; UpdateAnimation(); };
        Unloaded += (_, _) => { SystemParameters.StaticPropertyChanged -= MotionChanged; UpdateAnimation(); };
        IsVisibleChanged += (_, _) => UpdateAnimation();
    }
    void MotionChanged(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) UpdateAnimation(); }
    static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((ChatStatusIcon)d).UpdateAnimation();
    void UpdateAnimation()
    {
        bool animate = Kind == "working" && IsLoaded && IsVisible && SystemParameters.ClientAreaAnimation;
        if (animate == IsAnimating) return;
        IsAnimating = animate;
        if (!animate) { BeginAnimation(AngleProperty, null); return; }
        var rotation = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1200)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(rotation, 24);
        BeginAnimation(AngleProperty, rotation);
    }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var color = Kind == "working" ? Blue : Kind is "new" or "attention" or "error" ? Purple : Quiet;
        var pen = new Pen(color, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.PushTransform(new ScaleTransform(ActualWidth / 20, ActualHeight / 20));
        if (Kind == "working")
        {
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromRgb(36, 61, 80)), 2), new(10, 10), 7, 7);
            dc.PushTransform(new RotateTransform((double)GetValue(AngleProperty), 10, 10));
            var arc = new StreamGeometry();
            using (var g = arc.Open()) { g.BeginFigure(new(10, 3), false, false); g.ArcTo(new(3, 10), new(7, 7), 0, true, SweepDirection.Clockwise, true, false); }
            dc.DrawGeometry(null, pen, arc); dc.Pop();
        }
        else
        {
            dc.DrawEllipse(null, pen, new(10, 10), 7, 7);
            if (Kind == "new") { dc.DrawLine(pen, new(6, 10), new(9, 13)); dc.DrawLine(pen, new(9, 13), new(14, 7)); }
            else if (Kind is "attention" or "error") { dc.DrawLine(pen, new(10, 6), new(10, 10)); dc.DrawEllipse(color, null, new(10, 13), 1, 1); }
            else if (Kind == "idle") dc.DrawEllipse(color, null, new(10, 10), 2, 2);
            else dc.DrawLine(pen, new(7, 10), new(13, 10));
        }
        dc.Pop();
    }
}
