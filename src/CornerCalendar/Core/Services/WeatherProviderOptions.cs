using CornerCalendar.Core.Models;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 创建天气数据源所需的配置快照。
/// </summary>
public sealed record WeatherProviderOptions(
    WeatherProviderKind Kind,
    string ApiUrl,
    string ApiHost,
    string DeveloperId,
    string ProjectId,
    string KeyId,
    string PrivateKey)
{
    public static WeatherProviderOptions Default { get; } = new(
        WeatherProviderKind.OpenMeteo,
        WeatherService.DefaultWeatherApiUrl,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty,
        string.Empty);

    public static WeatherProviderOptions FromSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new WeatherProviderOptions(
            settings.WeatherProvider,
            settings.WeatherApiUrl ?? string.Empty,
            settings.QWeatherApiHost ?? string.Empty,
            settings.QWeatherDeveloperId ?? string.Empty,
            settings.QWeatherProjectId ?? string.Empty,
            settings.QWeatherKeyId ?? string.Empty,
            settings.QWeatherPrivateKey ?? string.Empty);
    }
}
