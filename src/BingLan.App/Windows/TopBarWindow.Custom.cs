using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.App.TopBar;
using BingLan.App.Taskbar;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using Panel = System.Windows.Controls.Panel;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using ToolTip = System.Windows.Controls.ToolTip;

namespace BingLan.App.Windows;

public partial class TopBarWindow
{
    private readonly DispatcherTimer _minuteTimer;
    private const double PerformanceResizeEdgeDip = 7d;
    private bool _performanceResizing;
    private bool _performanceResizeMoved;
    private Point _performanceResizeOrigin;
    private double _performanceResizeStartWidth;
    private bool _performanceGrowsLeft;
    private DateTime _performanceClickSuppressUntil;
    private static PerformanceSnapshot? s_lastSnapshot;
    private DateTime _clockMonth;
    private static readonly SolidColorBrush TodayBrush = CreateTodayBrush();

    private void ArmMinuteTimer()
    {
        var now = DateTime.Now;
        var msToNextMinute = Math.Clamp(60_000 - ((now.Second * 1000) + now.Millisecond) + 50, 250, 60_050);
        _minuteTimer.Interval = TimeSpan.FromMilliseconds(msToNextMinute);
        _minuteTimer.Start();
    }

    private void OnMinuteTick()
    {
        if (_closing) return;
        ArmMinuteTimer();
        if (!_sampler.IsRunning && IsLoaded && IsVisible)
        {
            RenderModules();
        }
    }

    /// <summary>
    /// WPF 解析字体族是惰性的。顶栏如果在字体缓存建起来之前就画完第一帧，glyph 会落到
    /// 默认字体上，显示成一个小方框，直到下一次重绘才恢复——这正是“性能模块只剩个方框”
    /// 的来源。先量一遍常用图标，把缓存提前建好。
    /// </summary>
    private void PrewarmStatusIconFont()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            foreach (var glyph in new[] { GlyphDiagnostic, GlyphPower, GlyphVolume, GlyphWifi })
            {
                var measured = new FormattedText(
                    glyph,
                    System.Globalization.CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight,
                    new Typeface(StatusIconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    12d,
                    System.Windows.Media.Brushes.White,
                    dpi);
                _ = measured.Width;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // 预热只是兜底，失败不影响顶栏绘制。
        }
    }

    /// <summary>
    /// True when the pointer is on the performance module's resize grip. The grip sits on the
    /// edge that actually moves: the right bar group is right-aligned, so widening it grows
    /// leftwards and the grab handle belongs on the left edge.
    /// </summary>
    /// <summary>
    /// 按步长微调固定宽度：拖拽不好停在某个值时，用菜单一下一下加/减更稳。
    /// 还没钉住时先钉在当前宽度，再在此基础上调整。
    /// </summary>
    private void AdjustPerformanceWidth(double delta)
    {
        var current = TopBarRules.EffectivePerformanceWidth(_state)
            ?? ModuleText(TopBarModuleKind.Performance)?.ActualWidth
            ?? 0d;
        if (current <= 0d)
        {
            return;
        }

        if (TopBarRules.SetPerformanceWidth(_state, current + delta))
        {
            ApplyTopBarQuickEdit();
        }
    }

    private static bool IsOnPerformanceResizeEdge(Button button, Point position, bool gripOnLeftEdge) =>
        button.ActualWidth > 0d
        && position.Y >= 0d
        && position.Y <= button.ActualHeight
        && (gripOnLeftEdge
            ? position.X >= 0d && position.X <= PerformanceResizeEdgeDip
            : position.X >= button.ActualWidth - PerformanceResizeEdgeDip && position.X <= button.ActualWidth);

    /// <summary>
    /// 把性能读数钉成指定宽度。网速从 9.9 MB/s 涨到 1024.9 MB/s 时位数变多，
    /// 自适应宽度会带着整个顶栏抖；钉住后读数只在自己的格子里变。
    /// </summary>
    private void ApplyPerformanceTextWidth(double width)
    {
        if (ModuleText(TopBarModuleKind.Performance) is not { } text)
        {
            return;
        }

        text.MaxWidth = width;
        text.Width = width;
        text.TextAlignment = TextAlignment.Left;
        _performanceReservedTextWidth = width;
        UpdateSearchHostWidth();
    }

    private void PerformanceModule_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        if (_performanceResizing)
        {
            // 位移一律按窗口坐标算：模块自己变宽会移动它的左边缘，用按钮内坐标会把这段
            // 位移再计一次，拖一下就冲到上下限。
            var delta = e.GetPosition(this).X - _performanceResizeOrigin.X;
            var target = Math.Clamp(
                _performanceResizeStartWidth + (_performanceGrowsLeft ? -delta : delta),
                TopBarState.MinimumPerformanceWidthDip,
                TopBarState.MaximumPerformanceWidthDip);
            if (Math.Abs(target - _performanceResizeStartWidth) >= 2d)
            {
                _performanceResizeMoved = true;
            }

            ApplyPerformanceTextWidth(target);
            e.Handled = true;
            return;
        }

        button.Cursor = IsOnPerformanceResizeEdge(
            button,
            e.GetPosition(button),
            ReferenceEquals(button.Parent, RightModules))
            ? Cursors.SizeWE
            : Cursors.Arrow;
    }

    private void PerformanceModule_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        _performanceGrowsLeft = ReferenceEquals(button.Parent, RightModules);
        if (!IsOnPerformanceResizeEdge(button, e.GetPosition(button), _performanceGrowsLeft))
        {
            return;
        }

        if (ModuleText(TopBarModuleKind.Performance) is not { } text)
        {
            return;
        }

        _performanceResizing = true;
        _performanceResizeMoved = false;
        _performanceResizeOrigin = e.GetPosition(this);
        // 未钉住时从当前实际宽度起拖，第一下拖动顺带完成「固定」。
        _performanceResizeStartWidth = text.ActualWidth > 0d ? text.ActualWidth : _performanceReservedTextWidth;
        button.CaptureMouse();
        e.Handled = true;
    }

    private void PerformanceModule_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_performanceResizing || sender is not Button button)
        {
            return;
        }

        _performanceResizing = false;
        if (button.IsMouseCaptured)
        {
            button.ReleaseMouseCapture();
        }

        button.Cursor = Cursors.Arrow;
        e.Handled = true;
        if (!_performanceResizeMoved)
        {
            return;
        }

        _performanceClickSuppressUntil = DateTime.UtcNow.AddMilliseconds(300);
        var width = ModuleText(TopBarModuleKind.Performance)?.Width ?? _performanceReservedTextWidth;
        if (TopBarRules.SetPerformanceWidth(_state, width))
        {
            // 重建顶栏，让固定宽度进入布局，并让居中搜索条按新宽度让位。
            ApplyTopBarQuickEdit();
        }
    }

    private FrameworkElement BuildClockCard(Brush inkBrush)
    {
        var panel = new StackPanel { Width = 268 };
        var now = DateTime.Now;
        panel.Children.Add(new TextBlock
        {
            Text = now.ToString(_environment.Use24HourClock ? "HH:mm" : "hh:mm tt"),
            Foreground = inkBrush,
            FontSize = 24
        });
        var lunarToday = LunarDayText.FullDate(now);
        var dateLine = $"{now.Year}年{now.Month}月{now.Day}日 星期{"日一二三四五六"[(int)now.DayOfWeek]}";
        if (!string.IsNullOrEmpty(lunarToday))
        {
            dateLine += $" · {lunarToday}";
        }
        panel.Children.Add(new TextBlock
        {
            Text = dateLine,
            Foreground = inkBrush,
            Opacity = 0.82,
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 10)
        });
        panel.Children.Add(BuildMonthView(inkBrush));
        return panel;
    }

    private FrameworkElement BuildMonthView(Brush inkBrush)
    {
        var panel = new StackPanel();

        // Month title row with previous/next navigation.
        var title = new TextBlock
        {
            Text = MonthTitle(_clockMonth),
            Foreground = inkBrush,
            FontSize = 13,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var previous = CreateMonthNavButton("‹", "上一月", -1, inkBrush);
        var next = CreateMonthNavButton("›", "下一月", 1, inkBrush);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(previous, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(next, System.Windows.Controls.Dock.Right);
        header.Children.Add(previous);
        header.Children.Add(next);
        header.Children.Add(title);
        panel.Children.Add(header);

        var grid = new Grid();
        for (var column = 0; column < 7; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        }
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        for (var row = 1; row < 7; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(36) });
        }

        // Monday-first weeks, the calendar convention in Chinese layouts.
        var weekdayNames = WeeklyCalendarRules.WeekdayHeaders(weekStartsOnSunday: false, shortForm: true);
        for (var column = 0; column < 7; column++)
        {
            var headerCell = new TextBlock
            {
                Text = weekdayNames[column],
                Foreground = inkBrush,
                Opacity = 0.65,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(headerCell, 0);
            Grid.SetColumn(headerCell, column);
            grid.Children.Add(headerCell);
        }

        var daysInMonth = DateTime.DaysInMonth(_clockMonth.Year, _clockMonth.Month);
        var leading = WeeklyCalendarRules.LeadingDaysForMonth(_clockMonth, weekStartsOnSunday: false);
        for (var day = 1; day <= daysInMonth; day++)
        {
            var index = leading + day - 1;
            var row = index / 7 + 1;
            var column = index % 7;
            var date = new DateTime(_clockMonth.Year, _clockMonth.Month, day);
            var isToday = date == DateTime.Today;
            var cellInk = isToday ? Brushes.White : inkBrush;
            var lunar = LunarDayText.For(date);
            var dayContent = new StackPanel
            {
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            dayContent.Children.Add(new TextBlock
            {
                Text = day.ToString(),
                Foreground = cellInk,
                Opacity = isToday ? 1.0 : 0.9,
                FontSize = 13,
                FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });
            if (!string.IsNullOrEmpty(lunar))
            {
                dayContent.Children.Add(new TextBlock
                {
                    Text = lunar,
                    Foreground = cellInk,
                    Opacity = isToday ? 0.92 : (lunar.EndsWith('月') ? 0.8 : 0.62),
                    FontSize = 11,
                    Margin = new Thickness(0, -1, 0, 0),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                });
            }
            FrameworkElement cell = isToday
                ? new Border
                {
                    Background = TodayBrush,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(1),
                    Child = dayContent
                }
                : dayContent;
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, column);
            grid.Children.Add(cell);
        }
        panel.Children.Add(grid);
        return panel;
    }

    private static SolidColorBrush CreateTodayBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(216, 37, 116, 200));
        brush.Freeze();
        return brush;
    }

    private Button CreateMonthNavButton(string glyph, string automationName, int months, Brush inkBrush)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                Foreground = inkBrush,
                FontSize = 15
            },
            Style = (Style)Resources["ModuleButton"],
            MinWidth = 28,
            Padding = new Thickness(4, 0, 4, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(button, automationName);
        button.Click += (_, _) => ShiftMonth(months, inkBrush);
        return button;
    }

    private void ShiftMonth(int months, Brush inkBrush)
    {
        _clockMonth = _clockMonth.AddMonths(months);
        if (_clockFlyout?.Child is Border card)
        {
            card.Child = BuildClockCard(inkBrush);
        }
    }

    private static string MonthTitle(DateTime month) =>
        month.Year + "年" + month.Month + "月";

    private static string FormatClock(
        bool use24HourClock,
        bool showDate,
        bool showLunarDate,
        TopBarClockStyle style = TopBarClockStyle.Full) =>
        TopBarModuleRules.FormatClock(DateTime.Now, use24HourClock, showDate, showLunarDate, style);
}
