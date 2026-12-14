using System.Globalization;
using System.Text.Json;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

// Open-Meteo 公开预报接口客户端。只发送调用方传入的城市坐标，不做任何自动定位。
public sealed class WeatherService
{
    public const string ForecastEndpoint = "https://api.open-meteo.com/v1/forecast";
    public const string AirQualityEndpoint = "https://air-quality-api.open-meteo.com/v1/air-quality";

    /// <summary>请求默认取「今天 + 未来 5 天」；卡片可选 0–7 天，由 <see cref="RequestedDays"/> 覆盖。</summary>
    public const int ForecastDays = 6;

    private int _requestedDays = ForecastDays;

    /// <summary>
    /// 请求里要取的天数（含今天）。卡片设置“显示 N 天”时传 N + 1，换设置不必重建服务。
    /// </summary>
    public int RequestedDays
    {
        get => Volatile.Read(ref _requestedDays);
        set => Volatile.Write(ref _requestedDays, Math.Clamp(value, 1, 16));
    }

    public static readonly TimeSpan SuccessRefreshInterval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan BaseRetryDelay = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(30);

    // 15 秒覆盖直连（约 1–2 秒）和较慢的代理路径（实测可到 7 秒以上）。
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _httpClient;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    // Refreshes are serialized; readers on the UI thread see one complete location state.
    private volatile LocationState _state = new(null, null, null, 0, null);

    private sealed record LocationState(
        string? Key,
        WeatherSnapshot? LastSuccess,
        WeatherSnapshot? LastSnapshot,
        int ConsecutiveFailures,
        DateTimeOffset? NextRetryAt);

    public WeatherService()
        : this(null, null)
    {
    }

    public WeatherService(
        HttpMessageHandler? handler,
        TimeSpan? timeout = null,
        TimeProvider? time = null)
    {
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.Timeout = timeout ?? DefaultTimeout;
        _time = time ?? TimeProvider.System;
    }

    public DateTimeOffset? NextRetryAt => _state.NextRetryAt;

    // 退避是强制的调度建议：失败后调用方应等待 ShouldAttemptRefresh 放行再重试。
    public bool ShouldAttemptRefresh(DateTimeOffset now) => ShouldAttemptRefresh(_state, now);

    private static bool ShouldAttemptRefresh(LocationState state, DateTimeOffset now) =>
        state.ConsecutiveFailures == 0 || state.NextRetryAt is null || now >= state.NextRetryAt.Value;

    public bool ShouldAttemptRefresh(
        DateTimeOffset now,
        string city,
        double latitude,
        double longitude)
    {
        var state = _state;
        return !string.Equals(state.Key, CreateLocationKey(city, latitude, longitude), StringComparison.Ordinal) ||
               ShouldAttemptRefresh(state, now);
    }

    public WeatherSnapshot? GetLastSnapshot(string city, double latitude, double longitude)
    {
        var state = _state;
        return string.Equals(state.Key, CreateLocationKey(city, latitude, longitude), StringComparison.Ordinal)
            ? state.LastSnapshot
            : null;
    }

    public bool IsAutomaticRefreshDue(DateTimeOffset now, string city, double latitude, double longitude)
    {
        var state = _state;
        if (!string.Equals(state.Key, CreateLocationKey(city, latitude, longitude), StringComparison.Ordinal))
        {
            return true;
        }

        return ShouldAttemptRefresh(state, now) &&
               (state.LastSnapshot is not { Status: WeatherStatus.Fresh, UpdatedAt: { } last }
                || now - last >= SuccessRefreshInterval);
    }

    // 指数退避：1、2、4、8、16、30 分钟封顶，避免无限快速重试。
    public static TimeSpan ComputeRetryDelay(int consecutiveFailures)
    {
        if (consecutiveFailures <= 0)
        {
            return TimeSpan.Zero;
        }
        var shift = Math.Min(consecutiveFailures - 1, 5);
        var delay = TimeSpan.FromTicks(BaseRetryDelay.Ticks << shift);
        return delay > MaxRetryDelay ? MaxRetryDelay : delay;
    }

    public Task<WeatherSnapshot> RefreshAsync(
        string city,
        double latitude,
        double longitude,
        CancellationToken cancellationToken = default) =>
        RefreshAsync(city, latitude, longitude, forceRefresh: true, cancellationToken);

    public async Task<WeatherSnapshot> RefreshAsync(
        string city,
        double latitude,
        double longitude,
        bool forceRefresh,
        CancellationToken cancellationToken = default,
        DateTimeOffset? currentTime = null)
    {
        var trimmedCity = city?.Trim() ?? "";
        if (trimmedCity.Length == 0)
        {
            return new WeatherSnapshot(
                WeatherStatus.NoCity, "", null, null, null, null, "", false, null, null);
        }

        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var locationKey = CreateLocationKey(trimmedCity, latitude, longitude);
            var state = _state;
            if (!string.Equals(state.Key, locationKey, StringComparison.Ordinal))
            {
                state = new LocationState(locationKey, null, null, 0, null);
                _state = state;
            }
            else if (!forceRefresh)
            {
                // Deduplicate concurrent/automatic refreshes across multiple monitors sharing one WeatherService,
                // honoring both the fresh interval and any active failure backoff set inside the gate.
                var now = currentTime ?? _time.GetLocalNow();
                if (!ShouldAttemptRefresh(state, now) && state.LastSnapshot is not null)
                {
                    return state.LastSnapshot;
                }
                if (state.LastSnapshot is { Status: WeatherStatus.Fresh, UpdatedAt: { } last }
                    && now - last < SuccessRefreshInterval)
                {
                    return state.LastSnapshot;
                }
            }

            try
            {
                var json = await _httpClient
                    .GetStringAsync(BuildRequestUrl(latitude, longitude, RequestedDays), cancellationToken)
                    .ConfigureAwait(false);
                WeatherSnapshot snapshot;
                try
                {
                    snapshot = ParseForecast(json, trimmedCity, _time.GetLocalNow());
                }
                catch (Exception exception) when (exception is KeyNotFoundException
                    or InvalidOperationException or FormatException)
                {
                    throw new JsonException("天气数据字段无效", exception);
                }
                _state = new LocationState(locationKey, snapshot, snapshot, 0, null);
                return snapshot;
            }
            catch (Exception exception) when (exception is OperationCanceledException
                or HttpRequestException
                or JsonException)
            {
                var failures = state.ConsecutiveFailures + 1;
                var retryAt = _time.GetLocalNow() + ComputeRetryDelay(failures);
                var message = exception switch
                {
                    OperationCanceledException => "请求超时",
                    JsonException => "返回数据无法解析",
                    _ => "网络请求失败"
                };
                var snapshot = state.LastSuccess is not null
                    ? state.LastSuccess with
                    {
                        Status = WeatherStatus.CachedFallback,
                        FromCache = true,
                        ErrorMessage = message
                    }
                    : new WeatherSnapshot(
                        WeatherStatus.Failed, trimmedCity,
                        null, null, null, null, "", false, null, message);
                _state = state with
                {
                    LastSnapshot = snapshot,
                    ConsecutiveFailures = failures,
                    NextRetryAt = retryAt
                };
                return snapshot;
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public static string BuildRequestUrl(double latitude, double longitude, int forecastDays = ForecastDays) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{ForecastEndpoint}?latitude={latitude:0.#####}&longitude={longitude:0.#####}&current=temperature_2m,relative_humidity_2m,weather_code,is_day&hourly=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min,weather_code&forecast_days={forecastDays}&forecast_hours={HourlyCount + 1}&timezone=auto");

    public static string BuildAirQualityUrl(double latitude, double longitude) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{AirQualityEndpoint}?latitude={latitude:0.#####}&longitude={longitude:0.#####}&current=us_aqi&timezone=auto");

    /// <summary>
    /// 空气质量单独取一次，失败了只是没有“空气优”这几个字，不影响天气本身的成败与退避。
    /// </summary>
    public async Task<int?> FetchAirQualityAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken = default)
    {
        // 空气接口偶发超时或 5xx。不重试就得等下一轮整点刷新，等于大半天没有“空气优”。
        for (var attempt = 1; ; attempt++)
        {
            var aqi = await TryFetchAirQualityOnceAsync(latitude, longitude, cancellationToken)
                .ConfigureAwait(false);
            if (aqi is not null || attempt >= 2)
            {
                return aqi;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(1200), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int?> TryFetchAirQualityOnceAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var json = await _httpClient
                .GetStringAsync(BuildAirQualityUrl(latitude, longitude), timeout.Token)
                .ConfigureAwait(false);
            return ParseAirQuality(json);
        }
        catch (Exception exception) when (exception is OperationCanceledException
            or HttpRequestException
            or JsonException
            or FormatException
            or InvalidOperationException
            or KeyNotFoundException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            return null;
        }
    }

    public static WeatherSnapshot ParseForecast(string json, string city, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var current = root.GetProperty("current");
        var temperature = current.GetProperty("temperature_2m").GetDouble();
        int? humidity = current.TryGetProperty("relative_humidity_2m", out var humidityElement)
            ? humidityElement.GetInt32()
            : null;
        var condition = current.TryGetProperty("weather_code", out var codeElement)
            ? DescribeWeatherCode(codeElement.GetInt32())
            : "未知天气";

        double? high = null;
        double? low = null;
        IReadOnlyList<WeatherDay>? daily = null;
        if (root.TryGetProperty("daily", out var dailyElement))
        {
            high = ReadFirstDailyValue(dailyElement, "temperature_2m_max");
            low = ReadFirstDailyValue(dailyElement, "temperature_2m_min");
            daily = ReadDailyForecast(dailyElement);
        }

        var isDay = current.TryGetProperty("is_day", out var daylight) ? ReadDaylight(daylight) : null;
        return new WeatherSnapshot(
            WeatherStatus.Fresh, city, temperature, high, low, humidity,
            condition, false, now, null, daily)
        {
            IsDay = isDay,
            Hours = ReadHours(root, current, isDay),
            Days = ReadDays(root)
        };
    }

    private static bool? ReadDaylight(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var flag) && flag is 0 or 1
            ? flag == 1 : null;

    /// <summary>How many days, starting with today, the large weather tile shows.</summary>
    public const int DailyCount = 3;

    /// <summary>Today and the next days, at most <see cref="DailyCount"/>; days with a missing value are skipped.</summary>
    private static IReadOnlyList<WeatherDay> ReadDays(JsonElement root)
    {
        if (!root.TryGetProperty("daily", out var daily)
            || !daily.TryGetProperty("time", out var times) || times.ValueKind != JsonValueKind.Array
            || !daily.TryGetProperty("temperature_2m_max", out var highs) || highs.ValueKind != JsonValueKind.Array
            || !daily.TryGetProperty("temperature_2m_min", out var lows) || lows.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var codes = daily.TryGetProperty("weather_code", out var codeArray) && codeArray.ValueKind == JsonValueKind.Array
            ? codeArray
            : default;
        var days = new List<WeatherDay>(DailyCount);
        for (var index = 0; index < times.GetArrayLength() && days.Count < DailyCount; index++)
        {
            if (!DateTime.TryParse(times[index].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                || index >= highs.GetArrayLength() || index >= lows.GetArrayLength()
                || highs[index].ValueKind != JsonValueKind.Number || lows[index].ValueKind != JsonValueKind.Number)
            {
                continue;
            }
            var condition = codes.ValueKind == JsonValueKind.Array && index < codes.GetArrayLength() && codes[index].ValueKind == JsonValueKind.Number
                ? DescribeWeatherCode(codes[index].GetInt32())
                : "未知天气";
            days.Add(new WeatherDay(
                DateOnly.FromDateTime(date.Date),
                condition,
                highs[index].GetDouble(),
                lows[index].GetDouble()));
        }
        return days;
    }

    /// <summary>How many hours, starting with the current one, the weather tile shows.</summary>
    public const int HourlyCount = 6;

    /// <summary>
    /// The forecast hours from the current local hour on, at most <see cref="HourlyCount"/>;
    /// entries with a missing value are skipped and a reply without hourly data gives none.
    /// </summary>
    private static IReadOnlyList<WeatherHour> ReadHours(JsonElement root, JsonElement current, bool? currentIsDay)
    {
        if (!root.TryGetProperty("hourly", out var hourly)
            || !hourly.TryGetProperty("time", out var times) || times.ValueKind != JsonValueKind.Array
            || !hourly.TryGetProperty("temperature_2m", out var temperatures) || temperatures.ValueKind != JsonValueKind.Array)
        {
            return [];
        }
        var codes = hourly.TryGetProperty("weather_code", out var codeArray) && codeArray.ValueKind == JsonValueKind.Array
            ? codeArray
            : default;
        var dayCount = hourly.TryGetProperty("is_day", out var daylight) && daylight.ValueKind == JsonValueKind.Array
            ? daylight.GetArrayLength() : 0;
        DateTime? from = current.TryGetProperty("time", out var nowElement)
            && DateTime.TryParse(nowElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var nowTime)
                ? nowTime.Date.AddHours(nowTime.Hour)
                : null;
        var hours = new List<WeatherHour>(HourlyCount);
        for (var index = 0; index < times.GetArrayLength() && index < temperatures.GetArrayLength() && hours.Count < HourlyCount; index++)
        {
            if (!DateTime.TryParse(times[index].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                || (from is { } start && time < start)
                || temperatures[index].ValueKind != JsonValueKind.Number)
            {
                continue;
            }
            var condition = codes.ValueKind == JsonValueKind.Array && index < codes.GetArrayLength() && codes[index].ValueKind == JsonValueKind.Number
                ? DescribeWeatherCode(codes[index].GetInt32())
                : "未知天气";
            // Sunrise or sunset may have passed since the start of the current hour.
            var isDay = index < dayCount ? ReadDaylight(daylight[index]) : null;
            hours.Add(new WeatherHour(time, temperatures[index].GetDouble(), condition,
                time == from ? currentIsDay ?? isDay : isDay));
        }
        return hours;
    }

    // daily 块是按天并行的数组；任何一天缺字段就跳过那一天，不整体失败。
    private static IReadOnlyList<WeatherDay>? ReadDailyForecast(JsonElement daily)
    {
        if (!daily.TryGetProperty("time", out var times) || times.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var highs = ReadDailyArray(daily, "temperature_2m_max");
        var lows = ReadDailyArray(daily, "temperature_2m_min");
        var codes = ReadDailyArray(daily, "weather_code");
        var days = new List<WeatherDay>(times.GetArrayLength());
        var index = 0;
        foreach (var time in times.EnumerateArray())
        {
            if (time.ValueKind == JsonValueKind.String &&
                DateOnly.TryParseExact(
                    time.GetString(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var date))
            {
                var code = index < codes.Count && codes[index] is { } value ? (int)value : -1;
                days.Add(new WeatherDay(
                    date,
                    code >= 0 ? DescribeWeatherCode(code) : "未知天气",
                    index < highs.Count ? highs[index] : null,
                    index < lows.Count ? lows[index] : null));
            }
            index++;
        }

        return days.Count > 0 ? days : null;
    }

    private static List<double?> ReadDailyArray(JsonElement daily, string property)
    {
        var values = new List<double?>();
        if (!daily.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return values;
        }

        foreach (var element in array.EnumerateArray())
        {
            values.Add(element.ValueKind == JsonValueKind.Number ? element.GetDouble() : null);
        }
        return values;
    }

    /// <summary>US AQI 的定性档位；拿不到数字时返回 null，卡片只显示天气现象。</summary>
    public static string? DescribeAirQuality(int? index) =>
        index switch
        {
            null => null,
            0 => "优",
            <= 50 => "优",
            <= 100 => "良",
            <= 150 => "轻度污染",
            <= 200 => "中度污染",
            <= 300 => "重度污染",
            _ => "严重污染"
        };

    public static int? ParseAirQuality(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("current", out var current) ||
            current.ValueKind != JsonValueKind.Object ||
            !current.TryGetProperty("us_aqi", out var aqi) ||
            aqi.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        return (int)Math.Round(aqi.GetDouble());
    }

    // WMO 天气代码，含义见 Open-Meteo 官方文档。
    public static string DescribeWeatherCode(int code) =>
        code switch
        {
            0 => "晴",
            1 => "大致晴",
            2 => "局部多云",
            3 => "阴",
            45 or 48 => "雾",
            51 or 53 or 55 => "毛毛雨",
            56 or 57 => "冻毛毛雨",
            61 => "小雨",
            63 => "中雨",
            65 => "大雨",
            66 or 67 => "冻雨",
            71 => "小雪",
            73 => "中雪",
            75 => "大雪",
            77 => "雪粒",
            80 => "小阵雨",
            81 => "阵雨",
            82 => "强阵雨",
            85 or 86 => "阵雪",
            95 => "雷暴",
            96 or 99 => "雷暴伴冰雹",
            _ => "未知天气"
        };

    private static double? ReadFirstDailyValue(JsonElement daily, string property)
    {
        if (daily.TryGetProperty(property, out var values) &&
            values.ValueKind == JsonValueKind.Array &&
            values.GetArrayLength() > 0 &&
            values[0].ValueKind == JsonValueKind.Number)
        {
            return values[0].GetDouble();
        }
        return null;
    }

    private static string CreateLocationKey(string city, double latitude, double longitude) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{city.Trim().ToUpperInvariant()}|{latitude:R}|{longitude:R}");
}
