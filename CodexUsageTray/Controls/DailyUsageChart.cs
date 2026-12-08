using CodexUsageTray.Services;
using CodexUsageTray.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace CodexUsageTray.Controls;

/// <summary>Stacked daily columns: Codex (accent) at the bottom, Claude on top.</summary>
public sealed partial class DailyUsageChart : Grid
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(
        nameof(Bars), typeof(IReadOnlyList<DailyBar>), typeof(DailyUsageChart), new PropertyMetadata(null, (sender, _) => ((DailyUsageChart)sender).Redraw()));

    // Claude's brand orange reads clearly next to any Windows accent colour, light or dark.
    private static readonly SolidColorBrush ClaudeBrush = new(ColorHelper.FromArgb(255, 217, 119, 87));
    private const double LabelHeight = 18;
    private readonly Canvas _canvas = new();

    public DailyUsageChart()
    {
        Height = 150;
        Children.Add(_canvas);
        SizeChanged += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
    }

    public static SolidColorBrush ClaudeColor => ClaudeBrush;

    public IReadOnlyList<DailyBar>? Bars
    {
        get => (IReadOnlyList<DailyBar>?)GetValue(BarsProperty);
        set => SetValue(BarsProperty, value);
    }

    private void Redraw()
    {
        _canvas.Children.Clear();
        IReadOnlyList<DailyBar>? bars = Bars;
        double width = ActualWidth;
        double plotHeight = ActualHeight - LabelHeight;
        if (bars is null || bars.Count == 0 || width <= 0 || plotHeight <= 0)
        {
            return;
        }

        double max = bars.Max(bar => bar.Codex + bar.Claude);
        double slot = width / bars.Count;
        double barWidth = Math.Max(2, slot * 0.62);
        Brush codexBrush = Resource("AccentFillColorDefaultBrush") ?? new SolidColorBrush(Colors.SteelBlue);
        Brush baseline = Resource("DividerStrokeColorDefaultBrush") ?? new SolidColorBrush(Colors.Gray);
        Brush labelBrush = Resource("TextFillColorSecondaryBrush") ?? new SolidColorBrush(Colors.Gray);
        _canvas.Children.Add(new Rectangle { Width = width, Height = 1, Fill = baseline, Margin = new Thickness(0, plotHeight, 0, 0) });

        int labelEvery = bars.Count <= 7 ? 1 : bars.Count <= 14 ? 2 : 5;
        for (int index = 0; index < bars.Count; index++)
        {
            DailyBar bar = bars[index];
            double left = index * slot + (slot - barWidth) / 2;
            double codexHeight = max <= 0 ? 0 : plotHeight * bar.Codex / max;
            double claudeHeight = max <= 0 ? 0 : plotHeight * bar.Claude / max;

            // A transparent full-height hit target carries the tooltip, so empty days are hoverable too.
            Rectangle hit = new() { Width = slot, Height = plotHeight, Fill = new SolidColorBrush(Colors.Transparent), Margin = new Thickness(index * slot, 0, 0, 0) };
            ToolTipService.SetToolTip(hit, bar.Tooltip);
            _canvas.Children.Add(hit);
            AddSegment(left, plotHeight - codexHeight, barWidth, codexHeight, codexBrush, bar.Tooltip);
            AddSegment(left, plotHeight - codexHeight - claudeHeight, barWidth, claudeHeight, ClaudeBrush, bar.Tooltip);

            if (index % labelEvery == 0 || index == bars.Count - 1)
            {
                TextBlock label = new()
                {
                    Text = bar.Day.ToString("M/d", LanguageSettingsService.CurrentCulture),
                    FontSize = 11,
                    Foreground = labelBrush,
                    Width = slot * labelEvery,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(index * slot + slot / 2 - slot * labelEvery / 2, plotHeight + 3, 0, 0),
                };
                _canvas.Children.Add(label);
            }
        }
    }

    private void AddSegment(double left, double top, double width, double height, Brush fill, string tooltip)
    {
        if (height < 0.5)
        {
            return;
        }

        Rectangle segment = new() { Width = width, Height = height, Fill = fill, RadiusX = 2, RadiusY = 2, Margin = new Thickness(left, top, 0, 0) };
        ToolTipService.SetToolTip(segment, tooltip);
        _canvas.Children.Add(segment);
    }

    private static Brush? Resource(string key) =>
        Application.Current.Resources.TryGetValue(key, out object value) ? value as Brush : null;
}
