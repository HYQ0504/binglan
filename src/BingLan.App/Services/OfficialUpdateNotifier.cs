using System.IO;
using System.Net.Http;
using System.Text.Json;
using BingLan.Core.Services;

namespace BingLan.App.Services;

internal readonly record struct OfficialCheckResult(string? LatestTag, string? NotifyTag);

/// <summary>
/// 官方新版提醒：查 GitHub 上 keros68/binglan 的 tag 列表，比当前版本新就返回该 tag。
/// 只做提醒，不下载、不安装 —— 合并要走定制分支的 update.ps1。
/// </summary>
internal sealed class OfficialUpdateNotifier
{
    private const string Endpoint = "https://api.github.com/repos/keros68/binglan/tags?per_page=20";
    private const string NoticeFile = "official-update-notice.json";

    private readonly HttpClient _httpClient;

    public OfficialUpdateNotifier(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient();
    }

    /// <summary>查询结果：LatestTag 是查到的最新 tag，NotifyTag 是这次需要提醒的 tag（不用提醒为 null）。</summary>
    public async Task<OfficialCheckResult> CheckAsync(
        Version current,
        string dataDirectory,
        CancellationToken cancellationToken = default)
    {
        string json;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            // GitHub API 要求带 User-Agent，否则 403
            request.Headers.TryAddWithoutValidation("User-Agent", "BingLan-Desktop");
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new OfficialCheckResult(null, null);
            }

            json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException
            or OperationCanceledException
            or InvalidOperationException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return new OfficialCheckResult(null, null);
        }

        var latest = OfficialUpdateRules.Latest(OfficialUpdateRules.ParseTagNames(json));
        var latestTag = latest is null ? null : "v" + latest.ToString(3);
        if (!OfficialUpdateRules.ShouldNotify(latest, current, ReadNotifiedTag(dataDirectory)))
        {
            return new OfficialCheckResult(latestTag, null);
        }

        WriteNotifiedTag(dataDirectory, latestTag!);
        return new OfficialCheckResult(latestTag, latestTag);
    }

    private static string? ReadNotifiedTag(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, NoticeFile);
            if (!File.Exists(path))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.TryGetProperty("LastNotifiedTag", out var tag) &&
                   tag.ValueKind == JsonValueKind.String
                ? tag.GetString()
                : null;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            return null;
        }
    }

    private static void WriteNotifiedTag(string dataDirectory, string tag)
    {
        try
        {
            Directory.CreateDirectory(dataDirectory);
            File.WriteAllText(
                Path.Combine(dataDirectory, NoticeFile),
                JsonSerializer.Serialize(new { LastNotifiedTag = tag, NotifiedUtc = DateTimeOffset.UtcNow }));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 写不进去只是下次可能再提醒一次，不值得打断。
        }
    }
}
