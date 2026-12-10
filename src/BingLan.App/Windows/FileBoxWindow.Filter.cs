using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// 盒内就地筛选：Ctrl+F 唤出标题栏里的输入框，只过滤当前盒当前页；Esc 清空并退出。
/// 筛选期间禁止指针拖拽，避免在“只显示一部分”的列表上算重排索引而打乱真实顺序。
/// </summary>
public partial class FileBoxWindow
{
    private string _filterText = string.Empty;

    internal bool HasActiveFilter => _filterText.Length > 0;

    private bool MatchesFilter(FileMappingState item)
    {
        if (_filterText.Length == 0)
        {
            return true;
        }

        var name = string.IsNullOrWhiteSpace(item.Title) ? Path.GetFileName(item.Path) : item.Title!;
        return name.Contains(_filterText, StringComparison.OrdinalIgnoreCase)
            || item.Path.Contains(_filterText, StringComparison.OrdinalIgnoreCase);
    }

    private void ToggleFilterBox()
    {
        if (FilterBox.Visibility == Visibility.Visible)
        {
            HideFilterBox();
            return;
        }

        FilterButton.Visibility = Visibility.Collapsed;
        FilterChip.Visibility = Visibility.Collapsed;
        FilterBox.Text = _filterText;
        FilterBox.Visibility = Visibility.Visible;
        FilterBox.Focus();
        FilterBox.SelectAll();
    }

    private void FilterButton_Click(object sender, RoutedEventArgs e) => ToggleFilterBox();

    /// <summary>
    /// 输入框一失焦就收起来：没输入内容时连放大镜一起还原（原来那条下边框会一直挂在标题栏里），
    /// 有内容时换成胶囊，筛选继续生效，还能点掉。
    /// </summary>
    private void FilterBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FilterBox.Visibility != Visibility.Visible)
        {
            return;
        }

        FilterBox.Visibility = Visibility.Collapsed;
        if (_filterText.Length == 0)
        {
            HideFilterBox();
            return;
        }

        ShowFilterChip();
    }

    private void ShowFilterChip()
    {
        if (IsUnclaimedDesktop)
        {
            return;
        }

        FilterChipText.Text = $"筛选：{_filterText}";
        FilterChip.Visibility = Visibility.Visible;
    }

    private void FilterChipClose_Click(object sender, RoutedEventArgs e)
    {
        FilterChip.Visibility = Visibility.Collapsed;
        _filterText = string.Empty;
        FilterBox.Text = string.Empty;
        if (!IsUnclaimedDesktop && !State.IsCollapsed)
        {
            FilterButton.Visibility = Visibility.Visible;
        }

        ReloadItems();
    }

    private void HideFilterBox()
    {
        FilterBox.Visibility = Visibility.Collapsed;
        FilterChip.Visibility = Visibility.Collapsed;
        if (!IsUnclaimedDesktop)
        {
            FilterButton.Visibility = Visibility.Visible;
        }

        if (_filterText.Length == 0)
        {
            return;
        }

        _filterText = string.Empty;
        FilterBox.Text = string.Empty;
        ReloadItems();
    }

    /// <summary>切页、折叠、换盒时把筛选状态收干净，避免筛选跟着跑到别的页。</summary>
    internal void ResetFilter()
    {
        FilterBox.Visibility = Visibility.Collapsed;
        FilterChip.Visibility = Visibility.Collapsed;
        if (!IsUnclaimedDesktop && !State.IsCollapsed)
        {
            FilterButton.Visibility = Visibility.Visible;
        }

        if (_filterText.Length == 0)
        {
            return;
        }

        _filterText = string.Empty;
        FilterBox.Text = string.Empty;
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var text = FilterBox.Text.Trim();
        if (string.Equals(text, _filterText, StringComparison.Ordinal))
        {
            return;
        }

        _filterText = text;
        ReloadItems();
    }

    private void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HideFilterBox();
            Keyboard.ClearFocus();
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Keyboard.ClearFocus();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ToggleFilterBox();
        }
    }

    /// <summary>筛选没有结果时，空态文案要说清是“筛没的”，别让人以为盒子被清空了。</summary>
    private void UpdateFilterPresentation()
    {
        if (HasActiveFilter)
        {
            CountText.Text = $"{_items.Count} / {State.Items.Count} 项";
            if (!IsUnclaimedDesktop)
            {
                FileBoxEmptyTitleText.Text = "没有匹配的文件";
                FileBoxEmptyGuideText.Text = "Esc 退出筛选，回到整页";
            }

            return;
        }

        if (IsUnclaimedDesktop)
        {
            return;
        }

        FileBoxEmptyTitleText.Text = "把文件或文件夹拖到这里";
        FileBoxEmptyGuideText.Text = "只记录路径，不移动、不复制、不改原文件；也可点右上角 + 添加";
    }
}
