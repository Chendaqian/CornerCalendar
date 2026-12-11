using CornerCalendar.Core.Models;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 和风天气数据源。使用控制台分配的 API Host 与 JWT（EdDSA）凭据，
/// 通过 GeoAPI 把城市名解析为坐标，再读取实时天气和八天预报。
/// </summary>
internal sealed class QWeatherWeatherProvider : IWeatherProvider
{
    private readonly WeatherProviderOptions _options;
    private readonly string? _host;
    private readonly string? _configurationError;

    public QWeatherWeatherProvider(WeatherProviderOptions options)
    {
        _options = options;
        if (!TryNormalizeApiHost(options.ApiHost, out string host))
        {
            _cacheIdentity = "qweather://invalid";
            _configurationError = "和风天气 API Host 无效。";
            return;
        }

        _host = host;
        _cacheIdentity = $"qweather://{host}";
        if (string.IsNullOrWhiteSpace(options.DeveloperId)
            || string.IsNullOrWhiteSpace(options.ProjectId)
            || string.IsNullOrWhiteSpace(options.KeyId)
            || string.IsNullOrWhiteSpace(options.PrivateKey))
        {
            _configurationError = "和风天气 JWT 凭据不完整。";
        }
    }

    public WeatherProviderKind Kind => WeatherProviderKind.QWeather;

    public string CacheIdentity => _cacheIdentity;

    private string _cacheIdentity = "qweather://invalid";

    public Task<WeatherInfo?> GetWeatherAsync(string? cityName, CancellationToken cancellationToken)
    {
        if (_configurationError != null || _host == null)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: QWeather is not configured: {_configurationError}");
            return Task.FromResult<WeatherInfo?>(null);
        }

        return GetWeatherCoreAsync(cityName, cancellationToken);
    }

    /// <summary>
    /// 把用户输入的 Host 规范化为纯主机名；允许带 https:// 前缀和末尾斜杠。
    /// </summary>
    public static bool TryNormalizeApiHost(string? value, out string host)
    {
        host = string.Empty;
        string text = (value ?? string.Empty).Trim();
        if (text.Length == 0)
            return false;

        if (!text.Contains("://", StringComparison.Ordinal))
            text = "https://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrWhiteSpace(uri.Host)
            || !string.IsNullOrEmpty(uri.Query)
            || uri.AbsolutePath is not ("" or "/"))
        {
            return false;
        }

        host = uri.Host;
        return true;
    }

    private async Task<WeatherInfo?> GetWeatherCoreAsync(
        string? cityName,
        CancellationToken cancellationToken)
    {
        string baseUrl = $"https://{_host}";
        string token = QWeatherTokenCache.GetToken(_options);

        double latitude;
        double longitude;
        string city;

        if (string.IsNullOrWhiteSpace(cityName))
        {
            IpLocation? location = await IpGeolocationService.LocateAsync(cancellationToken);
            if (location is not IpLocation valid)
                return null;

            (latitude, longitude, city) = (valid.Latitude, valid.Longitude, valid.City);
            city = string.IsNullOrWhiteSpace(city) ? "当前位置" : city;
        }
        else
        {
            (double resolvedLatitude, double resolvedLongitude, string resolvedCity) =
                await LookupCityAsync(baseUrl, cityName.Trim(), token, cancellationToken);
            if (double.IsNaN(resolvedLatitude) || double.IsNaN(resolvedLongitude))
                return null;

            (latitude, longitude, city) = (resolvedLatitude, resolvedLongitude, resolvedCity);
        }

        string currentUrl =
            $"{baseUrl}/weather/v1/current/{FormatCoordinate(latitude)}/{FormatCoordinate(longitude)}" +
            "?localTime=true&lang=zh";
        string dailyUrl =
            $"{baseUrl}/weather/v1/daily/{FormatCoordinate(latitude)}/{FormatCoordinate(longitude)}" +
            "?localTime=true&lang=zh&days=8";

        Task<JsonDocument> currentTask = WeatherHttpClient.GetJsonAsync(
            currentUrl,
            cancellationToken,
            request => AddBearer(request, token));
        Task<JsonDocument> dailyTask = WeatherHttpClient.GetJsonAsync(
            dailyUrl,
            cancellationToken,
            request => AddBearer(request, token));

        try
        {
            await Task.WhenAll(currentTask, dailyTask);
        }
        catch
        {
            // 任一请求失败时，已成功完成的另一份响应文档也需要释放，避免池化缓冲区泄漏。
            DisposeIfCompleted(currentTask);
            DisposeIfCompleted(dailyTask);
            throw;
        }

        using JsonDocument currentDocument = currentTask.Result;
        using JsonDocument dailyDocument = dailyTask.Result;
        return ParseWeather(currentDocument.RootElement, dailyDocument.RootElement, city);
    }

    private static async Task<(double latitude, double longitude, string city)> LookupCityAsync(
        string baseUrl,
        string cityName,
        string token,
        CancellationToken cancellationToken)
    {
        string url =
            $"{baseUrl}/geo/v2/city/lookup?location={Uri.EscapeDataString(cityName)}&number=1&lang=zh";

        using JsonDocument document = await WeatherHttpClient.GetJsonAsync(
            url,
            cancellationToken,
            request => AddBearer(request, token));
        JsonElement root = document.RootElement;

        // GeoAPI 用 code 表达结果，200 以外（例如找不到城市）直接失败。
        if (root.TryGetProperty("code", out JsonElement codeElement)
            && !IsSuccessCode(codeElement))
        {
            return (double.NaN, double.NaN, string.Empty);
        }

        if (!root.TryGetProperty("location", out JsonElement locations))
            return (double.NaN, double.NaN, string.Empty);

        JsonElement first = locations.ValueKind == JsonValueKind.Array
            ? locations.EnumerateArray().FirstOrDefault()
            : locations;
        if (first.ValueKind != JsonValueKind.Object)
            return (double.NaN, double.NaN, string.Empty);

        double latitude = Number(first, "lat");
        double longitude = Number(first, "lon");
        if (!IsValidCoordinate(latitude, longitude))
            return (double.NaN, double.NaN, string.Empty);

        string name = Text(first, string.Empty, "name");
        return (latitude, longitude, string.IsNullOrWhiteSpace(name) ? cityName : name);
    }

    internal static WeatherInfo? ParseWeather(
        JsonElement currentRoot,
        JsonElement dailyRoot,
        string city)
    {
        // 实时天气接口把字段放在根节点；兼容个别代理或旧版本包一层 current 的返回。
        if (currentRoot.ValueKind != JsonValueKind.Object)
            return null;

        JsonElement current = currentRoot;
        if (currentRoot.TryGetProperty("current", out JsonElement nestedCurrent)
            && nestedCurrent.ValueKind == JsonValueKind.Object)
        {
            current = nestedCurrent;
        }
        else if (!currentRoot.TryGetProperty("temperature", out _))
        {
            return null;
        }

        // 和风天气错误响应会带非 200 的 code，不能把错误响应当成 0 值天气展示。
        if (IsErrorPayload(currentRoot) || IsErrorPayload(dailyRoot))
            return null;

        int conditionCode = (int)Number(current, "condition", "code");
        string description = Text(current, "未知", "condition", "text");
        (string mappedDescription, WeatherIconKind iconKind) = MapCondition(conditionCode, description);
        List<WeatherForecastDay> forecast = ParseForecast(dailyRoot, mappedDescription, conditionCode);

        return new WeatherInfo(
            city,
            Number(current, "temperature", "value"),
            mappedDescription,
            iconKind,
            Number(current, "feelsLike", "value"),
            Percent(Number(current, "humidity")),
            Number(current, "wind", "speed", "value") * 3.6,
            Number(current, "precipitation", "amount", "value"),
            Percent(Number(current, "cloudCover")),
            Number(current, "uvIndex"),
            Number(current, "dewPoint", "value"),
            Number(current, "visibility", "value"),
            forecast,
            ToProviderIconCode(conditionCode));
    }

    private static List<WeatherForecastDay> ParseForecast(
        JsonElement dailyRoot,
        string fallbackDescription,
        int fallbackCode)
    {
        List<WeatherForecastDay> forecast = new(8);
        if (!dailyRoot.TryGetProperty("days", out JsonElement days)
            || days.ValueKind != JsonValueKind.Array)
        {
            return forecast;
        }

        int index = 0;
        foreach (JsonElement day in days.EnumerateArray())
        {
            if (forecast.Count >= 8)
                break;

            DateTime date = ParseDate(Text(day, string.Empty, "forecastStartTime"))
                ?? DateTime.Today.AddDays(index);
            index++;

            JsonElement daytime = TryGet(day, out JsonElement dayPart, "daytime") ? dayPart : default;
            JsonElement nighttime = TryGet(day, out JsonElement nightPart, "nighttime") ? nightPart : default;
            bool hasDaytime = daytime.ValueKind == JsonValueKind.Object;
            bool hasNighttime = nighttime.ValueKind == JsonValueKind.Object;

            string description = Text(daytime, string.Empty, "condition", "text");
            int conditionCode = (int)Number(daytime, "condition", "code");
            if (string.IsNullOrWhiteSpace(description))
            {
                description = Text(nighttime, string.Empty, "condition", "text");
                conditionCode = (int)Number(nighttime, "condition", "code");
            }
            if (string.IsNullOrWhiteSpace(description))
            {
                description = fallbackDescription;
                conditionCode = fallbackCode;
            }
            (string mappedDescription, WeatherIconKind iconKind) = MapCondition(conditionCode, description);

            double daytimeHumidity = hasDaytime ? Percent(Number(daytime, "humidity")) : 0;
            double nighttimeHumidity = hasNighttime ? Percent(Number(nighttime, "humidity")) : 0;
            double maxTemperature = Number(day, "temperatureMax", "value");
            double minTemperature = Number(day, "temperatureMin", "value");
            double precipitation =
                (hasDaytime ? Number(daytime, "precipitation", "amount", "value") : 0)
                + (hasNighttime ? Number(nighttime, "precipitation", "amount", "value") : 0);
            double precipitationProbability = Percent(Math.Max(
                hasDaytime ? Number(daytime, "precipitation", "probability") : 0,
                hasNighttime ? Number(nighttime, "precipitation", "probability") : 0));
            double windSpeed = Math.Max(
                hasDaytime ? Number(daytime, "wind", "speed", "value") : 0,
                hasNighttime ? Number(nighttime, "wind", "speed", "value") : 0) * 3.6;
            double cloudCover = Percent(Math.Max(
                hasDaytime ? Number(daytime, "cloudCover") : 0,
                hasNighttime ? Number(nighttime, "cloudCover") : 0));

            forecast.Add(new WeatherForecastDay(
                date,
                maxTemperature,
                minTemperature,
                // 和风天气日预报没有体感温度，用最高/最低气温近似，避免展示伪造数据。
                maxTemperature,
                minTemperature,
                Math.Max(daytimeHumidity, nighttimeHumidity),
                Math.Min(daytimeHumidity, nighttimeHumidity),
                cloudCover,
                // 日预报不提供能见度；界面在 0 时会隐藏该项。
                0,
                mappedDescription,
                iconKind,
                precipitationProbability,
                Math.Max(0, windSpeed),
                Math.Max(0, precipitation),
                Number(day, "uvIndexMax"),
                FormatTime(Text(day, string.Empty, "astro", "sunrise")),
                FormatTime(Text(day, string.Empty, "astro", "sunset")),
                ToProviderIconCode(conditionCode)));
        }

        return forecast;
    }

    internal static (string description, WeatherIconKind kind) MapCondition(int code, string? description)
    {
        string text = string.IsNullOrWhiteSpace(description) ? "未知" : description;
        WeatherIconKind kind = code switch
        {
            100 => WeatherIconKind.Clear,
            101 or 102 or 103 => WeatherIconKind.PartlyCloudy,
            104 => WeatherIconKind.Cloudy,
            302 or 303 or 304 => WeatherIconKind.Thunder,
            >= 300 and <= 399 => WeatherIconKind.Rain,
            >= 400 and <= 499 => WeatherIconKind.Snow,
            >= 500 and <= 515 => WeatherIconKind.Fog,
            _ => WeatherIconKind.Unknown
        };
        return (text, kind);
    }

    private static void AddBearer(HttpRequestMessage request, string token)
        => request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");

    private static void DisposeIfCompleted(Task<JsonDocument> task)
    {
        if (task.IsCompletedSuccessfully)
            task.Result.Dispose();
    }

    private static string FormatCoordinate(double value)
        => Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// 保留和风天气原始图标代码；0 表示接口没有返回有效代码，交给本地图标回退。
    /// </summary>
    private static string? ToProviderIconCode(int code)
        => code > 0 ? code.ToString(CultureInfo.InvariantCulture) : null;

    private static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90 and <= 90
            && longitude is >= -180 and <= 180;

    private static bool IsSuccessCode(JsonElement code) => code.ValueKind switch
    {
        JsonValueKind.String => string.Equals(code.GetString(), "200", StringComparison.Ordinal),
        JsonValueKind.Number => code.TryGetInt32(out int number) && number == 200,
        _ => true
    };

    private static bool IsErrorPayload(JsonElement root)
        => root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("code", out JsonElement code)
            && !IsSuccessCode(code);

    private static DateTime? ParseDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out DateTimeOffset offset))
        {
            return offset.DateTime;
        }

        return DateTime.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out DateTime date)
            ? date
            : null;
    }

    private static string FormatTime(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "--:--";

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out DateTimeOffset time)
            ? time.ToString("HH:mm", CultureInfo.InvariantCulture)
            : "--:--";
    }

    private static double Percent(double value) => Math.Clamp(value * 100, 0, 100);

    private static bool TryGet(
        JsonElement root,
        out JsonElement value,
        params string[] path)
    {
        value = root;
        foreach (string name in path)
        {
            if (value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty(name, out value))
            {
                value = default;
                return false;
            }
        }

        return value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    }

    private static string Text(JsonElement root, string fallback, params string[] path)
    {
        if (!TryGet(root, out JsonElement value, path)
            || value.ValueKind != JsonValueKind.String)
        {
            return fallback;
        }

        string? text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    private static double Number(JsonElement root, params string[] path)
    {
        if (!TryGet(root, out JsonElement value, path))
            return 0;

        if (value.ValueKind == JsonValueKind.Number)
            return value.TryGetDouble(out double number) ? number : 0;

        return value.ValueKind == JsonValueKind.String
            && double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed)
            ? parsed
            : 0;
    }
}
