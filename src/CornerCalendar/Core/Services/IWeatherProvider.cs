using CornerCalendar.Core.Models;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 天气数据源。实现负责把供应商响应转换为统一的 <see cref="WeatherInfo"/>。
/// </summary>
internal interface IWeatherProvider
{
    WeatherProviderKind Kind { get; }

    /// <summary>
    /// 缓存身份：同一身份下的天气数据可复用本地缓存。
    /// </summary>
    string CacheIdentity { get; }

    Task<WeatherInfo?> GetWeatherAsync(string? cityName, CancellationToken cancellationToken);
}
