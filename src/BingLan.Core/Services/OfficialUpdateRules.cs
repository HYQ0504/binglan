using System.Text.Json;

namespace BingLan.Core.Services;

/// <summary>
/// 官方仓库 tag 的解析与「要不要提醒」的判定。纯逻辑，不碰网络，方便离线测试。
/// </summary>
public static class OfficialUpdateRules
{
    /// <summary>把 "v0.9.15" / "0.9.15" 这类 tag 解析成版本号；不是版本号返回 null。</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var text = tag.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        return Version.TryParse(text, out var version) ? version : null;
    }

    /// <summary>GitHub /tags 接口返回里的 name 列表；解析不了就当没有。</summary>
    public static IReadOnlyList<string> ParseTagNames(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var names = new List<string>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("name", out var name) &&
                    name.ValueKind == JsonValueKind.String &&
                    name.GetString() is { Length: > 0 } value)
                {
                    names.Add(value);
                }
            }

            return names;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>按版本号（不是字符串）取最大；一个合法 tag 都没有返回 null。</summary>
    public static Version? Latest(IEnumerable<string> tags)
    {
        Version? latest = null;
        foreach (var tag in tags)
        {
            if (ParseTag(tag) is not { } version)
            {
                continue;
            }

            if (latest is null || version > latest)
            {
                latest = version;
            }
        }

        return latest;
    }

    /// <summary>
    /// 官方比当前新、且这个 tag 还没提醒过时才提醒。提醒过一次就不再唠叨同一个版本。
    /// </summary>
    public static bool ShouldNotify(Version? latest, Version current, string? notifiedTag)
    {
        if (latest is null || latest <= current)
        {
            return false;
        }

        // Version 是引用类型，没重载 ==：直接写 != 比的是引用，而每次 ParseTag 都会新建对象，
        // 于是"同一个版本"永远比不上，提醒过一次还会再提醒。按值比较才对。
        return ParseTag(notifiedTag) is not { } notified || !notified.Equals(latest);
    }
}
