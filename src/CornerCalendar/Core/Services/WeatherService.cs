using CornerCalendar.Core.Models;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 天气服务入口：按设置选择 Open-Meteo 或和风天气数据源，
/// 统一负责本地缓存、后台刷新和请求去重。不在本地内置天气数据；
/// 网络失败时由界面显示失败状态。
/// </summary>
public static class WeatherService
{
    public const string DefaultWeatherApiUrl = "https://api.open-meteo.com/v1/forecast";
    public const int DefaultWeatherRefreshMinutes = 120;

    private static readonly object CacheSync = new();
    private static readonly ConcurrentDictionary<string, Task<WeatherInfo?>> RefreshTasks = new();
    private static readonly Dictionary<string, CachedWeather> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CornerCalendar",
        "weather-cache.json");

    private static bool _cacheLoaded;

    public static async Task<WeatherInfo?> GetWeatherAsync(
        string? cityName,
        CancellationToken cancellationToken = default,
        WeatherProviderOptions? providerOptions = null,
        int refreshMinutes = DefaultWeatherRefreshMinutes,
        bool forceRefresh = false)
    {
        IWeatherProvider provider = WeatherProviderFactory.Create(
            providerOptions ?? WeatherProviderOptions.Default);
        string cacheKey = BuildCacheKey(provider.CacheIdentity, cityName);
        TimeSpan cacheLifetime = GetCacheLifetime(refreshMinutes);
        CachedWeather? cached = GetCachedWeather(cacheKey);
        if (!forceRefresh && cached?.Weather != null)
        {
            if (DateTime.UtcNow - cached.UpdatedAtUtc >= cacheLifetime)
            {
                _ = RefreshWeatherAsync(
                    provider,
                    cityName,
                    cacheKey,
                    refreshMinutes,
                    CancellationToken.None,
                    force: true);
            }

            return cached.Weather;
        }

        return await RefreshWeatherAsync(
            provider,
            cityName,
            cacheKey,
            refreshMinutes,
            cancellationToken,
            force: true);
    }

    /// <summary>
    /// 后台刷新多个位置。请求并行执行，避免逐个位置等待网络响应。
    /// </summary>
    public static async Task RefreshAllAsync(
        IEnumerable<string> locations,
        WeatherProviderOptions? providerOptions = null,
        int refreshMinutes = DefaultWeatherRefreshMinutes,
        CancellationToken cancellationToken = default)
    {
        IWeatherProvider provider = WeatherProviderFactory.Create(
            providerOptions ?? WeatherProviderOptions.Default);
        string[] uniqueLocations = locations
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Task<WeatherInfo?>[] refreshTasks = uniqueLocations
            .Select(location =>
            {
                string cacheKey = BuildCacheKey(provider.CacheIdentity, location);
                return RefreshWeatherAsync(
                    provider,
                    location,
                    cacheKey,
                    refreshMinutes,
                    cancellationToken,
                    force: true);
            })
            .ToArray();

        await Task.WhenAll(refreshTasks);
    }

    private static Task<WeatherInfo?> RefreshWeatherAsync(
        IWeatherProvider provider,
        string? cityName,
        string cacheKey,
        int refreshMinutes,
        CancellationToken cancellationToken,
        bool force)
    {
        return RefreshTasks.GetOrAdd(
            cacheKey,
            _ => RefreshWeatherCoreAsync(
                provider,
                cityName,
                cacheKey,
                refreshMinutes,
                cancellationToken,
                force));
    }

    private static async Task<WeatherInfo?> RefreshWeatherCoreAsync(
        IWeatherProvider provider,
        string? cityName,
        string cacheKey,
        int refreshMinutes,
        CancellationToken cancellationToken,
        bool force)
    {
        try
        {
            CachedWeather? cached = GetCachedWeather(cacheKey);
            if (!force
                && cached?.Weather != null
                && DateTime.UtcNow - cached.UpdatedAtUtc < GetCacheLifetime(refreshMinutes))
                return cached.Weather;

            WeatherInfo? weather = await provider.GetWeatherAsync(cityName, cancellationToken);
            if (weather != null)
                SaveCachedWeather(cacheKey, weather);

            return weather;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Weather refresh failed: {ex.Message}");
            return GetCachedWeather(cacheKey)?.Weather;
        }
        finally
        {
            RefreshTasks.TryRemove(cacheKey, out _);
        }
    }

    private static string BuildCacheKey(string providerIdentity, string? cityName)
        => $"{providerIdentity}\n{(cityName ?? string.Empty).Trim()}";

    private static TimeSpan GetCacheLifetime(int refreshMinutes)
        => TimeSpan.FromMinutes(refreshMinutes is 30 or 60 or 120 or 240
            ? refreshMinutes
            : DefaultWeatherRefreshMinutes);

    private static CachedWeather? GetCachedWeather(string cacheKey)
    {
        EnsureCacheLoaded();
        lock (CacheSync)
            return Cache.TryGetValue(cacheKey, out CachedWeather? cached) ? cached : null;
    }

    private static void SaveCachedWeather(string cacheKey, WeatherInfo weather)
    {
        EnsureCacheLoaded();
        lock (CacheSync)
        {
            Cache[cacheKey] = new CachedWeather
            {
                UpdatedAtUtc = DateTime.UtcNow,
                Weather = weather
            };

            try
            {
                string? directory = Path.GetDirectoryName(CachePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string json = JsonSerializer.Serialize(Cache, new JsonSerializerOptions { WriteIndented = true });
                string tempPath = CachePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, CachePath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to save weather cache: {ex.Message}");
            }
        }
    }

    private static void EnsureCacheLoaded()
    {
        lock (CacheSync)
        {
            if (_cacheLoaded)
                return;

            _cacheLoaded = true;
            try
            {
                if (!File.Exists(CachePath))
                    return;

                string json = File.ReadAllText(CachePath);
                Dictionary<string, CachedWeather>? saved = JsonSerializer.Deserialize<Dictionary<string, CachedWeather>>(json);
                if (saved == null)
                    return;

                foreach ((string key, CachedWeather value) in saved)
                {
                    if (value.Weather != null)
                        Cache[key] = value;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to load weather cache: {ex.Message}");
            }
        }
    }

    private sealed class CachedWeather
    {
        public DateTime UpdatedAtUtc { get; set; }
        public WeatherInfo? Weather { get; set; }
    }
}
