using System.IO;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.App.Windows;

public partial class FileBoxWindow
{
    private const int UndoDepth = 20;
    private readonly List<UndoStep> _undoHistory = [];
    private bool _undoInProgress;

    private sealed record UndoStep(
        string Label,
        List<FileMappingState> Items,
        bool Barrier,
        string? RemoveEmptyDirectory = null);

    /// <summary>
    /// 在改动盒子内容之前记一份快照，Ctrl+Z 就回到这一步。只覆盖映射级改动：
    /// 移除、粘贴、新建文件夹、排序、上下移动、改名。删除到回收站会另插一条屏障。
    /// removeEmptyDirectory 用于「新建文件夹」：撤销时顺带删掉刚建的那个空目录，
    /// 和资源管理器里 Ctrl+Z 抹掉新建文件夹是同一个效果；目录里已经有东西就只撤映射。
    /// </summary>
    internal void PushUndo(string label, string? removeEmptyDirectory = null)
    {
        if (_undoInProgress)
        {
            return;
        }

        CaptureState();
        _undoHistory.Add(new UndoStep(label, CloneItems(State.Items), Barrier: false, removeEmptyDirectory));
        TrimUndoHistory();
    }

    /// <summary>
    /// 删除到回收站之后调用：原文件已经进了回收站，这个动作不装进撤销栈，
    /// 而是插一条屏障，避免 Ctrl+Z 跨过删除去改掉更早的操作。
    /// </summary>
    internal void PushUndoBarrier(string label)
    {
        if (_undoInProgress)
        {
            return;
        }

        _undoHistory.Add(new UndoStep(label, [], Barrier: true));
        TrimUndoHistory();
    }

    /// <summary>压栈后发现实际什么都没改（比如上移已经在顶），把这条栈项丢掉。</summary>
    internal void DropLastUndo()
    {
        if (_undoHistory.Count > 0 && !_undoHistory[^1].Barrier)
        {
            _undoHistory.RemoveAt(_undoHistory.Count - 1);
        }
    }

    internal bool CanUndo => _undoHistory.Count > 0;

    /// <summary>下一步能撤销什么，给右键菜单的「撤销：xxx」用；栈顶是删除屏障时没有可撤项。</summary>
    internal string? NextUndoLabel =>
        _undoHistory.Count > 0 && !_undoHistory[^1].Barrier ? _undoHistory[^1].Label : null;

    internal void ClearUndoHistory() => _undoHistory.Clear();

    internal void UndoLast()
    {
        if (_undoHistory.Count == 0)
        {
            SetOperationStatus("没有可撤销的操作");
            return;
        }

        var step = _undoHistory[^1];
        _undoHistory.RemoveAt(_undoHistory.Count - 1);
        if (step.Barrier)
        {
            SetOperationStatus($"{step.Label}不能撤销，原文件在回收站里，可以从那里还原");
            return;
        }

        _undoInProgress = true;
        try
        {
            State.Items = CloneItems(step.Items);
            FileMappingService.Normalize(State);
            PruneSelection();
            ReloadItems();
            RefreshTabStripItems();
            RefreshCount();
            NotifyStateChanged();
            SetOperationStatus($"已撤销：{step.Label}");
            RemoveEmptyDirectoryIfStillEmpty(step.RemoveEmptyDirectory);
        }
        finally
        {
            _undoInProgress = false;
        }
    }

    /// <summary>
    /// 「新建文件夹」的撤销：目录还在、而且里面没放任何东西，就一并删掉；
    /// 已经往里放了文件或子目录，就只撤销盒子里的映射，目录留着。
    /// </summary>
    private static void RemoveEmptyDirectoryIfStillEmpty(string? directory)
    {
        if (directory is null || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory, recursive: false);
            }
        }
        catch (Exception)
        {
            // 文件夹被占用或没有权限时保持原样，撤销映射已经完成。
        }
    }

    private void TrimUndoHistory()
    {
        while (_undoHistory.Count > UndoDepth)
        {
            _undoHistory.RemoveAt(0);
        }
    }

    private static List<FileMappingState> CloneItems(IEnumerable<FileMappingState> items) =>
        items.Select(item => new FileMappingState
        {
            Id = item.Id,
            Path = item.Path,
            Title = item.Title,
            Order = item.Order,
            ExtensionData = item.ExtensionData is null
                ? null
                : new Dictionary<string, JsonElement>(item.ExtensionData)
        }).ToList();
}
