using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BingLan.App.Windows;

/// <summary>
/// 磁贴名称：按可用宽度折行，最多显示 <see cref="MaxLines"/> 行，超出部分用省略号收尾，
/// 与 Windows 桌面图标一致；完整名称走悬停提示，不再占用磁贴布局。
/// WPF 自带的 TextTrimming 在“折行 + 限高”下会把省略号落在第一行、第二行留空，
/// 这里直接用 FormattedText（与 WPF 同一套排版引擎）算出能放下的字数，自己排版绘制，
/// 高度也在 MeasureOverride 里如实上报，避免名称变高后撑不出盒子的正确尺寸。
/// </summary>
public sealed class TrimmedTextBlock : Control
{
    public static readonly DependencyProperty SourceTextProperty = DependencyProperty.Register(
        nameof(SourceText),
        typeof(string),
        typeof(TrimmedTextBlock),
        new FrameworkPropertyMetadata(
            string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxLinesProperty = DependencyProperty.Register(
        nameof(MaxLines),
        typeof(int),
        typeof(TrimmedTextBlock),
        new FrameworkPropertyMetadata(
            2,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private const string Ellipsis = "…";

    private LayoutResult? _cached;
    private string _cachedKey = string.Empty;

    public TrimmedTextBlock()
    {
        Focusable = false;
        IsTabStop = false;
    }

    public string SourceText
    {
        get => (string)GetValue(SourceTextProperty);
        set => SetValue(SourceTextProperty, value);
    }

    /// <summary>最多显示的行数；0 表示完整显示，不截断。</summary>
    public int MaxLines
    {
        get => (int)GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == FontFamilyProperty
            || e.Property == FontSizeProperty
            || e.Property == FontWeightProperty
            || e.Property == FontStyleProperty
            || e.Property == FontStretchProperty)
        {
            InvalidateMeasure();
        }
        else if (e.Property == ForegroundProperty)
        {
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var text = SourceText ?? string.Empty;
        var width = availableSize.Width;
        if (double.IsInfinity(width))
        {
            width = 10000d;
        }

        if (text.Length == 0 || width <= 0d || double.IsNaN(width))
        {
            return new Size(0d, 0d);
        }

        var layout = Resolve(text, width);
        // 始终按 MaxLines 行的标准高度占位：只有一行名字的图标不会被压矮，
        // 每格高度一致，整行图标就不会上下跳。
        var height = layout.Height;
        if (MaxLines > 0)
        {
            height = Math.Max(height, Create("国", width).Height * MaxLines);
        }

        return new Size(Math.Min(width, layout.Width), height);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var text = SourceText ?? string.Empty;
        var width = RenderSize.Width;
        if (text.Length == 0 || width <= 0d)
        {
            return;
        }

        var layout = Resolve(text, width);

        var formatted = Create(layout.Display, width);
        formatted.TextAlignment = TextAlignment.Center;
        formatted.MaxTextWidth = width;

        drawingContext.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        drawingContext.DrawText(formatted, new Point(0d, 0d));
        drawingContext.Pop();
    }

    private LayoutResult Resolve(string text, double width)
    {
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{width:F2}|{MaxLines}|{FontSize}|{FontFamily.Source}|{FontWeight}|{FontStyle}|{FontStretch}|{text}");
        if (_cached is { } cached && _cachedKey == key)
        {
            return cached;
        }

        var lineHeight = Create("国", width).Height;
        var maxHeight = MaxLines > 0 ? lineHeight * MaxLines + 0.5d : double.PositiveInfinity;

        var display = text;
        var full = Create(text, width);
        if (full.Height > maxHeight)
        {
            display = TrimToHeight(text, width, maxHeight);
        }

        var measure = Create(display, width);
        // 宽度铺满磁贴（文字自身居中），高度按实际排版行数上报。
        var result = new LayoutResult(display, Math.Min(measure.Height, maxHeight), width);

        _cached = result;
        _cachedKey = key;
        return result;
    }

    /// <summary>二分查找最长的“前缀 + 省略号”，要求排版高度不超过 maxHeight。</summary>
    private string TrimToHeight(string text, double width, double maxHeight)
    {
        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            var candidate = text[..middle].TrimEnd() + Ellipsis;
            if (Create(candidate, width).Height <= maxHeight)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low <= 0 ? text : text[..low].TrimEnd() + Ellipsis;
    }

    private FormattedText Create(string value, double maxWidth)
    {
        double dpi;
        try
        {
            dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        }
        catch (InvalidOperationException)
        {
            dpi = 1d;
        }

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var text = new FormattedText(
            value,
            CultureInfo.CurrentUICulture,
            FlowDirection,
            typeface,
            FontSize,
            Foreground ?? Brushes.Black,
            dpi)
        {
            MaxTextWidth = maxWidth
        };
        return text;
    }

    private readonly record struct LayoutResult(string Display, double Height, double Width);
}
