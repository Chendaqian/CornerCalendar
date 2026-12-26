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

    private static readonly WeatherCache Cache = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CornerCalendar",
        "weather-cache.json"));

    public static Task<WeatherInfo?> GetWeatherAsync(
        string? cityName,
        CancellationToken cancellationToken = default,
        WeatherProviderOptions? providerOptions = null,
        int refreshMinutes = DefaultWeatherRefreshMinutes,
        bool forceRefresh = false)
    {
        IWeatherProvider provider = WeatherProviderFactory.Create(providerOptions ?? WeatherProviderOptions.Default);

        return Cache.GetWeatherAsync(provider, cityName, refreshMinutes, forceRefresh, cancellationToken);
    }

    public static Task RefreshAllAsync(
        IEnumerable<string> locations,
        WeatherProviderOptions? providerOptions = null,
        int refreshMinutes = DefaultWeatherRefreshMinutes,
        CancellationToken cancellationToken = default)
    {
        IWeatherProvider provider = WeatherProviderFactory.Create(providerOptions ?? WeatherProviderOptions.Default);

        return Cache.RefreshAllAsync(provider, locations, cancellationToken);
    }
}

internal sealed class WeatherCache(string path)
{
    private readonly object _cacheSync = new();
    private readonly object _fileSync = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<WeatherInfo?>>> _refreshTasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedWeather> _cache = new(StringComparer.OrdinalIgnoreCase);
    private bool _cacheLoaded;
    private bool _dirty;

    public async Task<WeatherInfo?> GetWeatherAsync(
        IWeatherProvider provider,
        string? cityName,
        int refreshMinutes,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string cacheKey = BuildCacheKey(provider.CacheIdentity, cityName);
        CachedWeather? cached = GetCachedWeather(cacheKey);
        if (!forceRefresh && cached?.Weather != null)
        {
            if (DateTime.UtcNow - cached.UpdatedAtUtc >= GetCacheLifetime(refreshMinutes))
                _ = RefreshWeatherAsync(provider, cityName, cacheKey, persist: true);

            return cached.Weather;
        }

        return await RefreshWeatherAsync(provider, cityName, cacheKey, persist: true).WaitAsync(cancellationToken);
    }

    public async Task RefreshAllAsync(IWeatherProvider provider, IEnumerable<string> locations, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string[] cities = locations.Select(city => city.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        await RefreshBatchAsync(provider, cities).WaitAsync(cancellationToken);
    }

    private async Task RefreshBatchAsync(IWeatherProvider provider, string[] cities)
    {
        await Task.WhenAll(cities.Select(city =>
            RefreshWeatherAsync(provider, city, BuildCacheKey(provider.CacheIdentity, city), persist: false)));
        await Task.Run(PersistCache);
    }

    private Task<WeatherInfo?> RefreshWeatherAsync(
        IWeatherProvider provider, string? cityName, string cacheKey, bool persist)
    {
        // 先登记再发起请求，确保同步完成时也能移除任务。调用方只取消自己的等待。
        return _refreshTasks.GetOrAdd(cacheKey, key => new Lazy<Task<WeatherInfo?>>(
            () => RefreshWeatherCoreAsync(provider, cityName, key, persist))).Value;
    }

    private async Task<WeatherInfo?> RefreshWeatherCoreAsync(
        IWeatherProvider provider, string? cityName, string cacheKey, bool persist)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(1));
            WeatherInfo? weather = await provider.GetWeatherAsync(cityName, timeout.Token).ConfigureAwait(false);
            if (weather == null)
                return null;

            EnsureCacheLoaded();
            lock (_cacheSync)
            {
                _cache[cacheKey] = new CachedWeather { UpdatedAtUtc = DateTime.UtcNow, Weather = weather };
                _dirty = true;
            }
            if (persist)
                await Task.Run(PersistCache).ConfigureAwait(false);

            return weather;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Weather refresh failed: {ex.Message}");
            return GetCachedWeather(cacheKey)?.Weather;
        }
        finally
        {
            _refreshTasks.TryRemove(cacheKey, out _);
        }
    }

    private static string BuildCacheKey(string providerIdentity, string? cityName)
        => $"{providerIdentity}\n{(cityName ?? string.Empty).Trim()}";

    private static TimeSpan GetCacheLifetime(int refreshMinutes)
        => TimeSpan.FromMinutes(refreshMinutes is 30 or 60 or 120 or 240
            ? refreshMinutes
            : WeatherService.DefaultWeatherRefreshMinutes);

    private CachedWeather? GetCachedWeather(string cacheKey)
    {
        EnsureCacheLoaded();
        lock (_cacheSync)
            return _cache.TryGetValue(cacheKey, out CachedWeather? cached) ? cached : null;
    }

    private void PersistCache()
    {
        lock (_fileSync)
        {
            Dictionary<string, CachedWeather> snapshot;
            lock (_cacheSync)
            {
                if (!_dirty)
                    return;

                snapshot = new(_cache, StringComparer.OrdinalIgnoreCase);
                _dirty = false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string tempPath = path + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot));
                File.Move(tempPath, path, overwrite: true);
            }
            catch (Exception ex)
            {
                lock (_cacheSync)
                    _dirty = true;
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to save weather cache: {ex.Message}");
            }
        }
    }

    private void EnsureCacheLoaded()
    {
        lock (_cacheSync)
        {
            if (_cacheLoaded)
                return;

            _cacheLoaded = true;
            try
            {
                if (!File.Exists(path))
                    return;

                string json = File.ReadAllText(path);
                Dictionary<string, CachedWeather>? saved = JsonSerializer.Deserialize<Dictionary<string, CachedWeather>>(json);
                if (saved == null)
                    return;

                foreach ((string key, CachedWeather value) in saved)
                {
                    if (value.Weather != null)
                        _cache[key] = value;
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