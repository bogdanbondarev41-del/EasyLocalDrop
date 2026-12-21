using System;
using System.Windows;
using System.Windows.Media;

namespace LocalDrop.App.Controls;

/// <summary>The LocalDrop signature: a quiet route line with a marker and a directional chevron.</summary>
public sealed class RouteProgress : FrameworkElement
{
    public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(
        nameof(Fraction), typeof(double), typeof(RouteProgress),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(RouteProgress),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush), typeof(Brush), typeof(RouteProgress),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MarkerBrushProperty = DependencyProperty.Register(
        nameof(MarkerBrush), typeof(Brush), typeof(RouteProgress),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Fraction
    {
        get => (double)GetValue(FractionProperty);
        set => SetValue(FractionProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush? MarkerBrush
    {
        get => (Brush?)GetValue(MarkerBrushProperty);
        set => SetValue(MarkerBrushProperty, value);
    }

    public RouteProgress()
    {
        Height = 16;
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 16 || height < 8) return;

        var track = TrackBrush ?? Brushes.DimGray;
        var fill = FillBrush ?? Brushes.Orange;
        var marker = MarkerBrush ?? Brushes.Gray;
        var y = Math.Round(height / 2.0);
        var start = 4.0;
        var end = width - 10.0;
        if (end <= start + 4) return;

        var trackPen = new Pen(track, 2.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        trackPen.Freeze();
        dc.DrawLine(trackPen, new Point(start, y), new Point(end, y));

        var fraction = Math.Clamp(Fraction, 0.0, 1.0);
        if (fraction > 0.001)
        {
            var fillPen = new Pen(fill, 2.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            fillPen.Freeze();
            dc.DrawLine(fillPen, new Point(start, y), new Point(start + (end - start) * fraction, y));
        }

        dc.DrawEllipse(marker, null, new Point(start, y), 2.6, 2.6);

        var arrowBrush = fraction >= 0.999 ? fill : marker;
        var arrowPen = new Pen(arrowBrush, 1.6)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        arrowPen.Freeze();
        dc.DrawLine(arrowPen, new Point(end - 3.0, y - 4.0), new Point(end + 1.0, y));
        dc.DrawLine(arrowPen, new Point(end - 3.0, y + 4.0), new Point(end + 1.0, y));
    }
}
