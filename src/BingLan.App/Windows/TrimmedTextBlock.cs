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
    private double _cachedPixelsPerDip;

    public TrimmedTextBlock()
    {
        Focusable = false;
        IsTabStop = false;
        // 名称是自绘的 FormattedText：接上可视树之前取到的 DPI 是 1.0，
        // 125% 缩放下首帧会按 96 DPI 栅格化，看着发糊；等真正显示出来再重排重绘一次。
        Loaded += (_, _) => RefreshForDpi(force: true);
        DiagExpandProbe.RegisterName(this);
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

    /// <summary>
    /// 显示器缩放变化（跨屏、改缩放比例）后，用旧的 pixelsPerDip 排出来的结果要整份作废，
    /// 否则会一直沿用首次绘制时那套栅格化参数。
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        RefreshForDpi(force: true);
    }

    private void RefreshForDpi(bool force)
    {
        var dpi = CurrentPixelsPerDip();
        if (!force && Math.Abs(dpi - _cachedPixelsPerDip) < 0.001d)
        {
            return;
        }

        _cachedPixelsPerDip = dpi;
        _cached = null;
        _cachedKey = string.Empty;
        InvalidateMeasure();
        InvalidateVisual();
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

        DiagExpandProbe.LogRender(this);
        drawingContext.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        drawingContext.DrawText(formatted, new Point(0d, 0d));
        drawingContext.Pop();
    }

    private LayoutResult Resolve(string text, double width)
    {
        // DPI 参与排版（FormattedText 的 pixelsPerDip 会改变字形栅格化与行高），
        // 所以它一变，之前算好的结果就不能再用。
        var dpi = CurrentPixelsPerDip();
        if (Math.Abs(dpi - _cachedPixelsPerDip) > 0.001d)
        {
            _cachedPixelsPerDip = dpi;
            _cached = null;
            _cachedKey = string.Empty;
        }

        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{width:F2}|{MaxLines}|{FontSize}|{FontFamily.Source}|{FontWeight}|{FontStyle}|{FontStretch}|{dpi:F2}|{text}");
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
        var dpi = CurrentPixelsPerDip();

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

    private double CurrentPixelsPerDip()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            return dpi > 0d && double.IsFinite(dpi) ? dpi : 1d;
        }
        catch (InvalidOperationException)
        {
            return 1d;
        }
    }

    private readonly record struct LayoutResult(string Display, double Height, double Width);
}
