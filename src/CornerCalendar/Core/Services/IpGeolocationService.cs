using System.Globalization;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 通过公网 IP 定位。多个来源并行请求，任意一个成功即可，避免单点故障。
/// </summary>
internal static class IpGeolocationService
{
    public static async Task<IpLocation?> LocateAsync(CancellationToken cancellationToken)
    {
        Task<IpLocation?>[] locationTasks =
        {
            TryLocateByIpAsync(
                "https://ipwho.is/",
                ParseIpWhoLocation,
                cancellationToken),
            TryLocateByIpAsync(
                "https://ipapi.co/json/",
                ParseIpApiCoLocation,
                cancellationToken),
            TryLocateByIpAsync(
                "http://ip-api.com/json/?fields=status,lat,lon,city",
                ParseIpApiLocation,
                cancellationToken)
        };

        IpLocation?[] locations = await Task.WhenAll(locationTasks);
        return locations.FirstOrDefault(value => value.HasValue);
    }

    private static async Task<IpLocation?> TryLocateByIpAsync(
        string url,
        Func<JsonElement, IpLocation?> parser,
        CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument document = await WeatherHttpClient.GetJsonAsync(url, cancellationToken);
            return parser(document.RootElement);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static IpLocation? ParseIpWhoLocation(JsonElement root)
    {
        if (!TryGetBoolean(root, "success", out bool success) || !success)
            return null;

        return CreateIpLocation(root, "latitude", "longitude", "city");
    }

    private static IpLocation? ParseIpApiCoLocation(JsonElement root)
    {
        if (TryGetBoolean(root, "error", out bool error) && error)
            return null;

        return CreateIpLocation(root, "latitude", "longitude", "city");
    }

    private static IpLocation? ParseIpApiLocation(JsonElement root)
    {
        if (!TryGetString(root, "status", out string? status)
            || !string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return CreateIpLocation(root, "lat", "lon", "city");
    }

    private static IpLocation? CreateIpLocation(
        JsonElement root,
        string latitudeName,
        string longitudeName,
        string cityName)
    {
        if (!TryGetDouble(root, latitudeName, out double latitude)
            || !TryGetDouble(root, longitudeName, out double longitude)
            || !double.IsFinite(latitude)
            || !double.IsFinite(longitude)
            || latitude is < -90 or > 90
            || longitude is < -180 or > 180)
        {
            return null;
        }

        string city = TryGetString(root, cityName, out string? value) ? value ?? string.Empty : string.Empty;
        return new IpLocation(latitude, longitude, city);
    }

    private static bool TryGetDouble(JsonElement root, string name, out double value)
    {
        value = double.NaN;
        if (!root.TryGetProperty(name, out JsonElement property))
            return false;

        if (property.ValueKind == JsonValueKind.Number)
            return property.TryGetDouble(out value);

        return property.ValueKind == JsonValueKind.String
            && double.TryParse(
                property.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
    }

    private static bool TryGetString(JsonElement root, string name, out string? value)
    {
        value = null;
        return root.TryGetProperty(name, out JsonElement property)
            && property.ValueKind == JsonValueKind.String
            && (value = property.GetString()) != null;
    }

    private static bool TryGetBoolean(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out JsonElement property)
            || (property.ValueKind != JsonValueKind.True
                && property.ValueKind != JsonValueKind.False))
        {
            return false;
        }

        value = property.GetBoolean();
        return true;
    }
}

internal readonly record struct IpLocation(double Latitude, double Longitude, string City);
