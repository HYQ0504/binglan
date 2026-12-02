using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BingLan.App.Windows;

/// <summary>
/// 磁贴名称：按可用宽度折行，最多显示 <see cref="MaxLines"/> 行，超出部分用省略号收尾，
/// 与 Windows 桌面图标一致；<see cref="MaxLines"/> 设为 0 时显示完整名称（选中状态）。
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

    public static readonly DependencyProperty ShowFullTextProperty = DependencyProperty.Register(
        nameof(ShowFullText),
        typeof(bool),
        typeof(TrimmedTextBlock),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaxLinesProperty = DependencyProperty.Register(
        nameof(MaxLines),
        typeof(int),
        typeof(TrimmedTextBlock),
        new FrameworkPropertyMetadata(
            2,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    private const string Ellipsis = "…";

    /// <summary>纯图标模式没有盒子底色，用半透明黑当衬底，保证白字清楚。</summary>
    private static readonly Brush FramelessBackdrop = CreateFrozen(Color.FromArgb(0xB8, 0x16, 0x16, 0x16));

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

    /// <summary>
    /// 选中后在原位显示完整名称：只影响绘制，不影响布局，盒子高度和图标排布都不变，
    /// 多出来的行往下压到邻近图标上（和桌面图标选中时一样）。
    /// </summary>
    public bool ShowFullText
    {
        get => (bool)GetValue(ShowFullTextProperty);
        set => SetValue(ShowFullTextProperty, value);
    }

    /// <summary>最多显示的行数；0 表示完整显示，不截断。</summary>
    public int MaxLines
    {
        get => (int)GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    /// <summary>
    /// 选中显示完整名称时垫在文字下面的衬底，避免压住图标后字和图标花纹混在一起。
    /// 取所在盒子的底色；纯图标模式或底色几乎透明时退回半透明黑。
    /// </summary>
    private Brush? ResolveBackdrop()
    {
        for (DependencyObject? node = VisualTreeHelper.GetParent(this); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is FileBoxWindow box)
            {
                if (box.IsFramelessVisual)
                {
                    return FramelessBackdrop;
                }

                var brush = box.WidgetBackgroundBrush;
                return brush is SolidColorBrush solid && solid.Color.A < 0x60 ? FramelessBackdrop : brush;
            }
        }

        return null;
    }

    private static Brush CreateFrozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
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
        // 选中换行/取消选中也不会改变磁贴高度，整行图标就不会上下跳。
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

        if (ShowFullText)
        {
            // 选中态：按原始文本绘制，允许超出自身高度，压到下面的图标上，但不参与布局。
            var full = Create(text, width);
            full.TextAlignment = TextAlignment.Center;
            full.MaxTextWidth = width;

            // 先垫一层与盒子同色的半透明衬底，文字压在图标上也不会和图标花纹糊在一起。
            if (ResolveBackdrop() is { } backdrop)
            {
                const double padX = 3d;
                const double padY = 1.5d;
                var plateWidth = Math.Min(width, full.Width) + padX * 2d;
                var plate = new Rect(
                    (width - plateWidth) / 2d,
                    -padY,
                    plateWidth,
                    full.Height + padY * 2d);
                // 盒子底色本身带透明，再叠一层同样的色把下面的图标压淡，文字才压得住。
                drawingContext.DrawRoundedRectangle(backdrop, null, plate, 5d, 5d);
                if (backdrop is SolidColorBrush { Color.A: < 0xF0 })
                {
                    drawingContext.PushOpacity(0.6d);
                    drawingContext.DrawRoundedRectangle(backdrop, null, plate, 5d, 5d);
                    drawingContext.Pop();
                }
            }

            drawingContext.DrawText(full, new Point(0d, 0d));
            return;
        }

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
