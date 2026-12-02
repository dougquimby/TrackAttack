using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TrackAttack.Models;

namespace TrackAttack.Views;

/// <summary>Displays earned stars and, optionally, progress toward the next rating.</summary>
public sealed class StarRatingControl : Control
{
    /// <summary>Creates a star rating display.</summary>
    public StarRatingControl() => AutomationProperties.SetName(this, "0 out of five stars");

    /// <summary>Identifies the displayed rating property.</summary>
    public static readonly DependencyProperty RatingProperty = DependencyProperty.Register(
        nameof(Rating), typeof(QuizStarRating), typeof(StarRatingControl),
        new FrameworkPropertyMetadata(default(QuizStarRating), FrameworkPropertyMetadataOptions.AffectsRender, OnRatingChanged));

    /// <summary>Identifies the progress ring visibility property.</summary>
    public static readonly DependencyProperty ShowProgressProperty = DependencyProperty.Register(
        nameof(ShowProgress), typeof(bool), typeof(StarRatingControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Gets or sets the displayed rating.</summary>
    public QuizStarRating Rating
    {
        get => (QuizStarRating)GetValue(RatingProperty);
        set => SetValue(RatingProperty, value);
    }

    /// <summary>Gets or sets whether to show progress toward the next rating.</summary>
    public bool ShowProgress
    {
        get => (bool)GetValue(ShowProgressProperty);
        set => SetValue(ShowProgressProperty, value);
    }

    /// <inheritdoc />
    protected override Size MeasureOverride(Size constraint)
    {
        var size = Math.Max(12, FontSize);
        return new Size(size * (ShowProgress ? 6 : 5), size * 1.25);
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var size = Math.Max(12, FontSize);
        var earned = Foreground ?? Brushes.SlateGray;
        var gold = new SolidColorBrush(Color.FromRgb(230, 160, 25));
        var muted = TryFindResource("MutedTextBrush") as Brush ?? Brushes.Gray;
        var typeface = new Typeface("Segoe UI Symbol");
        for (var index = 0; index < 5; index++)
        {
            var brush = Rating.IsGold ? gold : index < Rating.Stars ? earned : muted;
            var glyph = index < Rating.Stars || Rating.IsGold ? "★" : "☆";
            DrawStar(drawingContext, glyph, brush, typeface, size,
                new Point(index * size + size / 2, size * 0.625));
        }

        if (!ShowProgress || Rating.IsGold)
            return;

        var ringIndex = Rating.Stars < 5 ? Rating.Stars : 5;
        var center = new Point(ringIndex * size + size / 2, size * 0.625);
        var radius = size * 0.46;
        var ringBrush = Rating.Stars == 5 ? gold : earned;
        if (Rating.Stars == 5)
            DrawStar(drawingContext, "☆", gold, typeface, size, center);
        drawingContext.DrawEllipse(null, new Pen(muted, 1), center, radius, radius);
        var progress = Math.Clamp(Rating.Progress, 0, 1);
        if (progress <= 0)
            return;
        if (progress >= 1)
        {
            drawingContext.DrawEllipse(null, new Pen(ringBrush, 2), center, radius, radius);
            return;
        }
        var angle = progress * Math.PI * 2 - Math.PI / 2;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            context.ArcTo(new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)),
                new Size(radius, radius), 0, progress > 0.5, SweepDirection.Clockwise, true, false);
        }
        drawingContext.DrawGeometry(null, new Pen(ringBrush, 2), geometry);
    }

    private void DrawStar(DrawingContext drawingContext, string glyph, Brush brush, Typeface typeface, double size, Point center)
    {
        var text = new FormattedText(glyph, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            typeface, size * 0.82, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var geometry = text.BuildGeometry(new Point());
        var bounds = geometry.Bounds;
        drawingContext.PushTransform(new TranslateTransform(
            center.X - bounds.Left - bounds.Width / 2,
            center.Y - bounds.Top - bounds.Height / 2));
        drawingContext.DrawGeometry(brush, null, geometry);
        drawingContext.Pop();
    }

    private static void OnRatingChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        var control = (StarRatingControl)target;
        var rating = (QuizStarRating)args.NewValue;
        var label = rating.IsGold ? "Five gold stars" : $"{rating.Stars} out of five stars";
        if (control.ShowProgress && !rating.IsGold)
            label += $", {rating.Progress:P0} toward {(rating.Stars == 5 ? "gold stars" : "the next star")}";
        AutomationProperties.SetName(control, label);
    }
}
