namespace CornerCalendar.Core.Models;

/// <summary>
/// 天气数据源。
/// </summary>
public enum WeatherProviderKind
{
    /// <summary>Open-Meteo：免费、无需密钥。</summary>
    OpenMeteo,

    /// <summary>和风天气：使用 JWT（EdDSA）认证。</summary>
    QWeather
}
