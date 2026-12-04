using System.Text.Json;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

/// <summary>一条“原文件不在了，但附近有个像它的文件”的候选。</summary>
public sealed record MissingCandidate(string Path, long Length, DateTime Modified, int Score, string Reason);

/// <summary>
/// 给映射留一份文件指纹（大小 + 修改时间），文件失效后再按指纹在附近找候选。
/// 这里只管“找”，要不要重连由用户点了才执行——不做自动重连。
/// </summary>
public static class MissingFileFinder
{
    internal const string LengthKey = "fsLen";
    internal const string ModifiedKey = "fsUtc";

    /// <summary>把当前文件的大小和修改时间记进映射，供以后失效时比对。</summary>
    public static void CaptureFingerprint(FileMappingState item)
    {
        if (string.IsNullOrWhiteSpace(item.Path) || FileMappingService.IsShellEntry(item.Path))
        {
            return;
        }

        try
        {
            var info = new FileInfo(item.Path);
            if (!info.Exists)
            {
                return;
            }

            item.ExtensionData ??= [];
            item.ExtensionData[LengthKey] = JsonSerializer.SerializeToElement(info.Length);
            item.ExtensionData[ModifiedKey] = JsonSerializer.SerializeToElement(info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 读不到指纹就当没有；失效时退化成按名字找。
        }
    }

    public static long? StoredLength(FileMappingState item) => ReadLong(item, LengthKey);

    public static long? StoredModifiedTicks(FileMappingState item) => ReadLong(item, ModifiedKey);

    private static long? ReadLong(FileMappingState item, string key)
    {
        if (item.ExtensionData is null || !item.ExtensionData.TryGetValue(key, out var value))
        {
            return null;
        }

        try
        {
            return value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// 在原文件所在目录和指定根目录（通常是桌面）里找可能的同一文件。评分规则：
    /// 大小完全相等最可信，其次是名字主干相同，最后看修改时间是否接近。
    /// </summary>
    public static IReadOnlyList<MissingCandidate> Find(
        FileMappingState item,
        string? extraRoot,
        int max = 6)
    {
        var original = item.Path;
        if (string.IsNullOrWhiteSpace(original) || FileMappingService.IsShellEntry(original))
        {
            return [];
        }

        var roots = new List<string>();
        var directory = Path.GetDirectoryName(original);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            roots.Add(directory);
        }

        if (!string.IsNullOrWhiteSpace(extraRoot)
            && Directory.Exists(extraRoot)
            && !roots.Contains(extraRoot, StringComparer.OrdinalIgnoreCase))
        {
            roots.Add(extraRoot);
        }

        if (roots.Count == 0)
        {
            return [];
        }

        var stem = Path.GetFileNameWithoutExtension(original);
        var extension = Path.GetExtension(original);
        var treatAsDirectory = string.IsNullOrEmpty(extension);
        var storedLength = StoredLength(item);
        var storedTicks = StoredModifiedTicks(item);
        var results = new List<MissingCandidate>();

        foreach (var root in roots)
        {
            IEnumerable<string> entries;
            try
            {
                entries = treatAsDirectory
                    ? Directory.EnumerateDirectories(root)
                    : Directory.EnumerateFiles(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var candidate in entries)
            {
                if (string.Equals(candidate, original, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var name = Path.GetFileName(candidate);
                var candidateStem = Path.GetFileNameWithoutExtension(candidate);
                if (!treatAsDirectory
                    && !string.Equals(Path.GetExtension(candidate), extension, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var score = 0;
                var reasons = new List<string>();

                if (string.Equals(candidateStem, stem, StringComparison.OrdinalIgnoreCase))
                {
                    score += 45;
                    reasons.Add("同名");
                }
                else if (candidateStem.Contains(stem, StringComparison.OrdinalIgnoreCase)
                         || stem.Contains(candidateStem, StringComparison.OrdinalIgnoreCase))
                {
                    score += 20;
                    reasons.Add("名字相近");
                }
                else
                {
                    // 改个名（如“报告”改成“报告-终版”）时两边没有互相包含，靠前半截相同的字面兜住。
                    var prefix = CommonPrefix(candidateStem, stem);
                    if (prefix >= 2 && prefix >= Math.Min(candidateStem.Length, stem.Length) / 2)
                    {
                        score += 25;
                        reasons.Add("名字接近");
                    }
                }

                long length = 0;
                DateTime modified;
                if (treatAsDirectory)
                {
                    if (!string.Equals(name, Path.GetFileName(original), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    modified = SafeLastWrite(candidate, directory: true);
                }
                else
                {
                    try
                    {
                        var info = new FileInfo(candidate);
                        length = info.Length;
                        modified = info.LastWriteTime;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    if (storedLength is { } expected && expected == length)
                    {
                        score += 50;
                        reasons.Add("大小相同");
                    }
                }

                if (storedTicks is { } ticks)
                {
                    var delta = Math.Abs(modified.ToUniversalTime().Ticks - ticks);
                    if (delta <= TimeSpan.FromDays(2).Ticks)
                    {
                        score += 10;
                        reasons.Add("修改时间接近");
                    }
                }

                // 阈值压得低一点：没有留指纹（文件在记录之前就被改掉）时，名字相近是唯一线索。
                // 候选只用来给用户挑，多列一个不会出事，漏掉就找不回来了。
                if (score < 25 || reasons.Count == 0)
                {
                    continue;
                }

                results.Add(new MissingCandidate(
                    candidate,
                    length,
                    modified,
                    score,
                    string.Join(" · ", reasons)));
            }
        }

        return results
            .OrderByDescending(candidate => candidate.Score)
            .ThenByDescending(candidate => candidate.Modified)
            .Take(max)
            .ToList();
    }

    private static DateTime SafeLastWrite(string path, bool directory)
    {
        try
        {
            return directory ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>忽略大小写的公共前缀字数，用来判断“只是改了个名”。</summary>
    private static int CommonPrefix(string left, string right)
    {
        var limit = Math.Min(left.Length, right.Length);
        var index = 0;
        while (index < limit
               && char.ToLowerInvariant(left[index]) == char.ToLowerInvariant(right[index]))
        {
            index++;
        }

        return index;
    }
}
