using CornerCalendar.Core.Models;

namespace CornerCalendar.Core.Services;

internal static class WeatherProviderFactory
{
    public static IWeatherProvider Create(WeatherProviderOptions options) => options.Kind switch
    {
        WeatherProviderKind.QWeather => new QWeatherWeatherProvider(options),
        _ => new OpenMeteoWeatherProvider(options.ApiUrl)
    };
}
