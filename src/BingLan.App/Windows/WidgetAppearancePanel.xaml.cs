using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BingLan.App.Interop;
using MediaColor = System.Windows.Media.Color;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfUserControl = System.Windows.Controls.UserControl;

namespace BingLan.App.Windows;

public partial class WidgetAppearancePanel : WpfUserControl
{
    private WidgetWindowBase? _window;
    private bool _isRefreshing;

    internal static void Diag(string message)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BingLanWidgets");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "bold-diag.log"),
                $"{DateTime.Now:HH:mm:ss.fff}  {message}{Environment.NewLine}");
        }
        catch
        {
            // 诊断日志失败不影响功能
        }
    }

    // A typed size applies after a short pause, or at once on Enter or leaving the box.
    private readonly System.Windows.Threading.DispatcherTimer _sizeTimer =
        new() { Interval = TimeSpan.FromMilliseconds(400) };

    public WidgetAppearancePanel()
    {
        InitializeComponent();
        TitleFontFamilyPicker.ItemsSource = InstalledFontCatalog.Names;
        // One click sets the body, title bar and text colours together; the boxes below
        // stay for fine adjustment.
        PaletteSwatches.Fill(PaletteSwatchPanel, palette =>
        {
            if (_window is null)
            {
                return;
            }
            var colors = BingLan.Core.Models.DesktopStyleRules.FromPalette(
                palette, _window.WidgetAppearance.BackgroundOpacity);
            _window.SetWidgetBackgroundColor(colors.BackgroundColor);
            _window.SetWidgetHeaderColor(colors.HeaderColor);
            _window.SetWidgetHeaderOpacity(colors.HeaderOpacity);
            _window.SetWidgetTextColor(colors.TextColor);
            RefreshValues();
            NotifyAppearanceEdited();
        });
        _sizeTimer.Tick += (_, _) => ApplySize(showResult: false);
    }

    private void NotifyAppearanceEdited() => AppearanceEdited?.Invoke();

    /// <summary>Raised when the user edits card colour or opacity through this panel.</summary>
    internal event Action? AppearanceEdited;

    /// <summary>The shared card material, for the light-glass palette and density.</summary>
    internal BingLan.Core.Models.DesktopStyleState SharedStyle { get; set; } = new();

    // The segmented radios show the current material; custom colours read as the
    // nearer of light and dark glass when the panel refreshes.
    private void CardLook_Changed(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing
            || _window is null
            || sender is not FrameworkElement { Tag: string tag }
            || !Enum.TryParse<BingLan.Core.Models.GlassMode>(tag, out var mode))
        {
            return;
        }

        var look = SettingsWindow.CardLook(mode, SharedStyle, _window.WidgetAppearance.BackgroundOpacity);
        _window.SetWidgetBackgroundColor(look.BackgroundColor);
        _window.SetWidgetBackgroundOpacity(look.BackgroundOpacity);
        _window.SetWidgetHeaderColor(look.HeaderColor);
        _window.SetWidgetHeaderOpacity(look.HeaderOpacity);
        _window.SetWidgetTextColor(look.TextColor);
        if (_window is NoteWidgetWindow note)
        {
            note.SetBodyColor(look.TextColor);
        }
        RefreshValues();
        NotifyAppearanceEdited();
    }

    public void Attach(WidgetWindowBase window)
    {
        if (_window is not null)
        {
            _window.WidgetChanged -= OnWidgetChanged;
        }

        _window = window;
        _window.WidgetChanged += OnWidgetChanged;
        RefreshValues();
    }

    /// <summary>
    /// 卡片自己换了外观（比如组合盒切到别的分页）时，把这几项跟着改过来。
    /// 不跟着改的话，勾选框显示的还是上一页的值，勾一下等于把「已经是这样」再设一遍，
    /// 看着就像勾了没反应。
    /// </summary>
    private void OnWidgetChanged(WidgetWindowBase window)
    {
        if (_isRefreshing || _window is null || !ReferenceEquals(window, _window))
        {
            return;
        }

        var appearance = _window.WidgetAppearance;
        _isRefreshing = true;
        try
        {
            if (TitleFontBoldToggle.IsChecked != appearance.TitleFontBold)
            {
                TitleFontBoldToggle.IsChecked = appearance.TitleFontBold;
            }
            if (TitleFontItalicToggle.IsChecked != appearance.TitleFontItalic)
            {
                TitleFontItalicToggle.IsChecked = appearance.TitleFontItalic;
            }
            if (Math.Abs(BackgroundOpacitySlider.Value - appearance.BackgroundOpacity) > 0.001)
            {
                BackgroundOpacitySlider.Value = appearance.BackgroundOpacity;
            }
            if (_window is FileBoxWindow fileBox &&
                Math.Abs(ExpandedOpacitySlider.Value -
                    (fileBox.ExpandedBackgroundOpacity ?? appearance.BackgroundOpacity)) > 0.001)
            {
                ExpandedOpacitySlider.Value =
                    fileBox.ExpandedBackgroundOpacity ?? appearance.BackgroundOpacity;
            }
        }
        finally
        {
            _isRefreshing = false;
        }
        RefreshLabels();
    }

    public void RefreshValues()
    {
        if (_window is null)
        {
            return;
        }

        _isRefreshing = true;
        try
        {
            BackgroundColorEditor.Text = _window.WidgetAppearance.BackgroundColor;
            HeaderColorEditor.Text = _window.WidgetAppearance.HeaderColor;
            TextColorEditor.Text = _window.WidgetAppearance.TextColor;
            BackgroundOpacitySlider.Value = _window.WidgetAppearance.BackgroundOpacity;
            HeaderOpacitySlider.Value = _window.WidgetAppearance.HeaderOpacity;
            CornerRadiusSlider.Value = _window.WidgetCornerRadius;
            var titleFontFamily = InstalledFontCatalog.Resolve(
                _window.WidgetAppearance.TitleFontFamily);
            TitleFontFamilyPicker.SelectedItem = titleFontFamily;
            TitleFontBoldToggle.IsChecked = _window.WidgetAppearance.TitleFontBold;
            TitleFontItalicToggle.IsChecked = _window.WidgetAppearance.TitleFontItalic;
            Diag(
                $"refresh window={_window.GetType().Name} obj={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_window.WidgetAppearance)} " +
                $"bold={_window.WidgetAppearance.TitleFontBold} checkbox={TitleFontBoldToggle.IsChecked} " +
                (_window is FileBoxWindow rfb && rfb.Tabs.Count > 0 ? $"tab0Bold={rfb.Tabs[0].Appearance.TitleFontBold}" : "tabs=-"));
            var inferredLook = SettingsWindow.InferLook(_window.WidgetAppearance);
            CardLookLightRadio.IsChecked = inferredLook == BingLan.Core.Models.GlassMode.Light;
            CardLookDarkRadio.IsChecked = inferredLook == BingLan.Core.Models.GlassMode.Dark;
            CardLookClearRadio.IsChecked = inferredLook == BingLan.Core.Models.GlassMode.Clear;
            WidthEditor.Text = $"{_window.ActualWidth:0.#}";
            HeightEditor.Text = $"{_window.ActualHeight:0.#}";
            if (_window is FileBoxWindow fileBox)
            {
                // 收纳盒：展开态可以单独一档浓度，折叠条不受影响。
                ExpandedOpacityRow.Visibility = Visibility.Visible;
                ExpandedOpacitySlider.Value =
                    fileBox.ExpandedBackgroundOpacity ?? _window.WidgetAppearance.BackgroundOpacity;
                ExpandedOpacityFollowButton.IsEnabled = fileBox.ExpandedBackgroundOpacity is not null;
            }
            else
            {
                ExpandedOpacityRow.Visibility = Visibility.Collapsed;
            }
            RefreshLabels();
            RefreshColorChips();
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    private void BackgroundOpacitySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isRefreshing && _window is not null)
        {
            _window.SetWidgetBackgroundOpacity(e.NewValue);
            NotifyAppearanceEdited();
        }
        RefreshLabels();
    }

    private void ExpandedOpacitySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isRefreshing && _window is FileBoxWindow fileBox)
        {
            fileBox.SetExpandedBackgroundOpacity(e.NewValue);
            NotifyAppearanceEdited();
        }

        RefreshLabels();
    }

    private void ExpandedOpacityFollowButton_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_window is FileBoxWindow fileBox)
        {
            fileBox.SetExpandedBackgroundOpacity(null);
            RefreshValues();
            NotifyAppearanceEdited();
        }
    }

    private void HeaderOpacitySlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isRefreshing && _window is not null)
        {
            _window.SetWidgetHeaderOpacity(e.NewValue);
            NotifyAppearanceEdited();
        }
        RefreshLabels();
    }

    private void CornerRadiusSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isRefreshing && _window is not null)
        {
            _window.WidgetCornerRadius = e.NewValue;
        }
        RefreshLabels();
    }

    private void TitleFontFamilyPicker_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!_isRefreshing &&
            TitleFontFamilyPicker.SelectedItem is string fontFamily)
        {
            _window?.SetWidgetTitleFontFamily(fontFamily);
            if (_window is FileBoxWindow fileBox)
            {
                fileBox.PropagateTitleTypographyToTabs();
            }
            NotifyAppearanceEdited();
        }
    }

    private void TitleFontStyleToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing || _window is null)
        {
            return;
        }

        _window.SetWidgetTitleFontBold(TitleFontBoldToggle.IsChecked == true);
        _window.SetWidgetTitleFontItalic(TitleFontItalicToggle.IsChecked == true);
        var fb = _window as FileBoxWindow;
        if (fb is not null)
        {
            // 组合盒：组里其它页也一起改，否则切一次标签就被旧外观盖回去。
            fb.PropagateTitleTypographyToTabs();
        }
        NotifyAppearanceEdited();
        Diag(
            $"toggle window={_window.GetType().Name} obj={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_window.WidgetAppearance)} " +
            $"appearanceBold={_window.WidgetAppearance.TitleFontBold} checkbox={TitleFontBoldToggle.IsChecked} " +
            (fb is null || fb.Tabs.Count == 0 ? "tabs=-" : $"tab0Bold={fb.Tabs[0].Appearance.TitleFontBold} tabs={fb.Tabs.Count}"));
    }

    private void BackgroundColorEditor_LostFocus(object sender, RoutedEventArgs e) =>
        CommitBackgroundColor();

    private void HeaderColorEditor_LostFocus(object sender, RoutedEventArgs e) =>
        CommitHeaderColor();

    private void ColorEditor_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        if (ReferenceEquals(sender, BackgroundColorEditor))
        {
            CommitBackgroundColor();
        }
        else
        {
            if (ReferenceEquals(sender, HeaderColorEditor))
            {
                CommitHeaderColor();
            }
            else
            {
                CommitTextColor();
            }
        }
        Keyboard.ClearFocus();
        e.Handled = true;
    }

    private void BackgroundColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window is null || !TryChooseColor(_window.WidgetAppearance.BackgroundColor, out var color))
        {
            return;
        }
        _window.SetWidgetBackgroundColor(color);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void HeaderColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window is null || !TryChooseColor(_window.WidgetAppearance.HeaderColor, out var color))
        {
            return;
        }
        _window.SetWidgetHeaderColor(color);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void TextColorEditor_LostFocus(object sender, RoutedEventArgs e) =>
        CommitTextColor();

    private void TextColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window is null || !TryChooseColor(_window.WidgetAppearance.TextColor, out var color))
        {
            return;
        }
        _window.SetWidgetTextColor(color);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void QuickTextColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window is null || sender is not FrameworkElement { Tag: string color })
        {
            return;
        }
        _window.SetWidgetTextColor(color);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_window is null)
        {
            return;
        }
        _window.ResetWidgetAppearance();
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void SizeEditor_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isRefreshing || _window is null)
        {
            return;
        }
        _sizeTimer.Stop();
        _sizeTimer.Start();
    }

    private void SizeEditor_LostFocus(object sender, RoutedEventArgs e) => ApplySize(showResult: true);

    private void SizeEditor_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplySize(showResult: true);
            e.Handled = true;
        }
    }

    // While typing, the box keeps what was typed; when editing ends it shows the size the
    // card actually took, for example after a value outside the allowed range.
    private void ApplySize(bool showResult)
    {
        _sizeTimer.Stop();
        if (_window is null)
        {
            return;
        }

        var maximumWidth = double.IsPositiveInfinity(_window.MaxWidth)
            ? 1600d
            : _window.MaxWidth;
        var maximumHeight = double.IsPositiveInfinity(_window.MaxHeight)
            ? 1200d
            : _window.MaxHeight;
        _window.Width = ParseSize(
            WidthEditor.Text,
            _window.ActualWidth,
            _window.MinWidth,
            maximumWidth);
        _window.Height = ParseSize(
            HeightEditor.Text,
            _window.ActualHeight,
            _window.MinHeight,
            maximumHeight);
        if (showResult)
        {
            Dispatcher.BeginInvoke(RefreshValues, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private void CommitBackgroundColor()
    {
        if (_window is null)
        {
            return;
        }
        _window.SetWidgetBackgroundColor(BackgroundColorEditor.Text);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void CommitHeaderColor()
    {
        if (_window is null)
        {
            return;
        }
        _window.SetWidgetHeaderColor(HeaderColorEditor.Text);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void CommitTextColor()
    {
        if (_window is null)
        {
            return;
        }
        _window.SetWidgetTextColor(TextColorEditor.Text);
        RefreshValues();
        NotifyAppearanceEdited();
    }

    private void RefreshLabels()
    {
        if (BackgroundOpacityText is null ||
            HeaderOpacityText is null ||
            CornerRadiusText is null)
        {
            return;
        }
        BackgroundOpacityText.Text = $"{BackgroundOpacitySlider.Value:P0}";
        if (ExpandedOpacityText is not null && ExpandedOpacitySlider is not null)
        {
            ExpandedOpacityText.Text = $"{ExpandedOpacitySlider.Value:P0}";
        }
        HeaderOpacityText.Text = $"{HeaderOpacitySlider.Value:P0}";
        CornerRadiusText.Text = $"{CornerRadiusSlider.Value:0.#}";
    }

    private void RefreshColorChips()
    {
        SetColorChip(BackgroundColorChip, BackgroundColorEditor.Text);
        SetColorChip(HeaderColorChip, HeaderColorEditor.Text);
        SetColorChip(TextColorChip, TextColorEditor.Text);
    }

    private static void SetColorChip(Border chip, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            chip.Background = null;
            return;
        }

        try
        {
            var color = ParseMediaColor(value);
            var brush = new SolidColorBrush(MediaColor.FromRgb(color.R, color.G, color.B));
            brush.Freeze();
            chip.Background = brush;
        }
        catch (FormatException)
        {
            // Keep the last valid swatch while a colour is still being typed.
        }
    }

    private bool TryChooseColor(string current, out string color)
    {
        var mediaColor = ParseMediaColor(current);
        if (!NativeColorDialog.TryPickColor(Window.GetWindow(this), mediaColor, out color))
        {
            color = current;
            return false;
        }

        return true;
    }

    private static MediaColor ParseMediaColor(string value) =>
        (MediaColor)System.Windows.Media.ColorConverter.ConvertFromString(value)!;

    private static double ParseSize(
        string value,
        double fallback,
        double minimum,
        double maximum) =>
        double.TryParse(value, out var parsed)
            ? Math.Clamp(parsed, minimum, maximum)
            : fallback;

}
