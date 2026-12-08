using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace CodexUsageTray.Controls;

/// <summary>A rounded usage meter; Level 0/1/2 colors the fill accent/caution/critical.</summary>
public sealed partial class UsageMeterBar : Grid
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(UsageMeterBar), new PropertyMetadata(0d, OnVisualChanged));

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(int), typeof(UsageMeterBar), new PropertyMetadata(0, OnVisualChanged));

    private readonly Border _fill = new() { HorizontalAlignment = HorizontalAlignment.Left };

    public UsageMeterBar()
    {
        Height = 8;
        Border track = new() { Background = Brush("ControlStrongFillColorDisabledBrush") };
        Children.Add(track);
        Children.Add(_fill);
        SizeChanged += (_, _) => UpdateFill();
        ActualThemeChanged += (_, _) =>
        {
            track.Background = Brush("ControlStrongFillColorDisabledBrush");
            UpdateFill();
        };
        UpdateCorners(track);
        UpdateFill();
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public int Level
    {
        get => (int)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    private static void OnVisualChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        ((UsageMeterBar)sender).UpdateFill();
    }

    private void UpdateCorners(Border track)
    {
        CornerRadius radius = new(Height / 2);
        track.CornerRadius = radius;
        _fill.CornerRadius = radius;
    }

    private void UpdateFill()
    {
        double percent = Math.Clamp(Value, 0, 100);
        // Keep a visible dot for small non-zero values, like the reference design.
        double width = ActualWidth * percent / 100;
        _fill.Width = percent <= 0 ? 0 : Math.Max(Height, width);
        _fill.Background = Brush(Level switch
        {
            >= 2 => "SystemFillColorCriticalBrush",
            1 => "SystemFillColorCautionBrush",
            _ => "AccentFillColorDefaultBrush",
        });
    }

    private static Brush? Brush(string key) =>
        Application.Current.Resources.TryGetValue(key, out object value) ? value as Brush : null;
}
