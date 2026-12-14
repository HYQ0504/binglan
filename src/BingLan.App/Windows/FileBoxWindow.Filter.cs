using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BingLan.Core.Models;

namespace BingLan.App.Windows;

/// <summary>
/// 盒内筛选：Ctrl+F 或点放大镜唤出，只管当前盒当前页。
/// 筛选一旦输入就保持生效，不因为点去别处而中断；退出只有三条路：
/// 收起盒子、切页、按 Esc 或点胶囊上的 ✕。
/// 输入框失焦时收起来，有内容就把条件显示成一枚胶囊，省得一条下边框挂在标题栏里。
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

    /// <summary>点“筛选：xxx”这枚胶囊＝回到输入框继续改，不用再去找放大镜。</summary>
    private void FilterChip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ToggleFilterBox();
        e.Handled = true;
    }

    /// <summary>
    /// 输入框失焦就收起来，但筛选本身照旧生效：有内容换成胶囊，没内容把放大镜还原。
    /// 收的时候延到输入之后——点列表里的文件时焦点先走、点击后到，立刻重建列表会让这一下点空。
    /// </summary>
    private void FilterBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (FilterBox.Visibility != Visibility.Visible)
        {
            return;
        }

        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (FilterBox.Visibility != Visibility.Visible || FilterBox.IsKeyboardFocusWithin)
                {
                    return;
                }

                FilterBox.Visibility = Visibility.Collapsed;
                if (_filterText.Length > 0)
                {
                    ShowFilterChip();
                    return;
                }

                HideFilterBox();
            }),
            System.Windows.Threading.DispatcherPriority.Input);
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
        e.Handled = true;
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

        ResetFilter();
        ReloadItems();
    }

    /// <summary>收起盒子、切页、按 Esc 都走这里：筛选必须跟着盒子一起结束。</summary>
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
            ResetFilter();
            ReloadItems();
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
