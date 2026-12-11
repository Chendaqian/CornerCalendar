using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class QWeatherTests
{
    private const string CurrentJson = """
        {
          "condition": { "text": "少云", "code": "102" },
          "temperature": { "value": 31.71, "unit": "°C" },
          "feelsLike": { "value": 33.64, "unit": "°C" },
          "humidity": 0.69,
          "wind": {
            "direction": { "degree": 226, "compass": "sw" },
            "speed": { "value": 4.74, "unit": "m/s" },
            "scale": 3
          },
          "precipitation": {
            "amount": { "value": 0, "unit": "mm" },
            "type": "none"
          },
          "visibility": { "value": 29020, "unit": "m" },
          "dewPoint": { "value": 25.36, "unit": "°C" },
          "cloudCover": 0.05,
          "uvIndex": 3
        }
        """;

    private const string DailyJson = """
        {
          "days": [
            {
              "forecastStartTime": "2024-08-10T22:00Z",
              "astro": {
                "sunrise": "2024-08-11T04:22Z",
                "sunset": "2024-08-11T19:34Z"
              },
              "temperatureMax": { "value": 29.94, "unit": "°C" },
              "temperatureMin": { "value": 20.93, "unit": "°C" },
              "uvIndexMax": 6,
              "daytime": {
                "condition": { "text": "小雨", "code": "305" },
                "humidity": 0.52,
                "wind": {
                  "direction": { "degree": 270, "compass": "w" },
                  "speed": { "value": 1.87, "unit": "m/s" }
                },
                "precipitation": {
                  "amount": { "value": 0.75, "unit": "mm" },
                  "probability": 0.64
                },
                "cloudCover": 0.32
              },
              "nighttime": {
                "condition": { "text": "晴间多云", "code": "103" },
                "humidity": 0.56,
                "wind": {
                  "direction": { "degree": 343, "compass": "nnw" },
                  "speed": { "value": 2.33, "unit": "m/s" }
                },
                "precipitation": {
                  "amount": { "value": 0, "unit": "mm" },
                  "probability": 0
                },
                "cloudCover": 0.34
              }
            }
          ]
        }
        """;

    [Fact]
    public void ParseWeather_ReadsRootLevelCurrentAndDailyPayload()
    {
        using JsonDocument current = JsonDocument.Parse(CurrentJson);
        using JsonDocument daily = JsonDocument.Parse(DailyJson);

        WeatherInfo? weather = QWeatherWeatherProvider.ParseWeather(
            current.RootElement,
            daily.RootElement,
            "北京");

        Assert.NotNull(weather);
        Assert.Equal("北京", weather.City);
        Assert.Equal(31.71, weather.Temperature, 3);
        Assert.Equal("少云", weather.Description);
        Assert.Equal(WeatherIconKind.PartlyCloudy, weather.IconKind);
        Assert.Equal("102", weather.ProviderIconCode);
        Assert.Equal(33.64, weather.FeelsLikeTemperature, 3);
        Assert.Equal(69, weather.RelativeHumidity, 3);
        Assert.Equal(17.064, weather.WindSpeed, 3);
        Assert.Equal(0, weather.Precipitation, 3);
        Assert.Equal(5, weather.CloudCover, 3);
        Assert.Equal(3, weather.UvIndex, 3);
        Assert.Equal(25.36, weather.DewPoint, 3);
        Assert.Equal(29020, weather.Visibility, 3);

        WeatherForecastDay day = Assert.Single(weather.Forecast);
        Assert.Equal(new DateTime(2024, 8, 10, 22, 0, 0), day.Date);
        Assert.Equal(29.94, day.MaxTemperature, 3);
        Assert.Equal(20.93, day.MinTemperature, 3);
        Assert.Equal(56, day.RelativeHumidityMax, 3);
        Assert.Equal(52, day.RelativeHumidityMin, 3);
        Assert.Equal(34, day.CloudCover, 3);
        Assert.Equal(0, day.Visibility, 3);
        Assert.Equal("小雨", day.Description);
        Assert.Equal(WeatherIconKind.Rain, day.IconKind);
        Assert.Equal("305", day.ProviderIconCode);
        Assert.Equal(64, day.PrecipitationProbability, 3);
        Assert.Equal(8.388, day.WindSpeed, 3);
        Assert.Equal(0.75, day.PrecipitationSum, 3);
        Assert.Equal(6, day.UvIndexMax, 3);
        Assert.Equal("04:22", day.Sunrise);
        Assert.Equal("19:34", day.Sunset);
    }

    [Fact]
    public void ParseWeather_AcceptsNestedCurrentPayload()
    {
        using JsonDocument current = JsonDocument.Parse($$"""{"current": {{CurrentJson}}}""");
        using JsonDocument daily = JsonDocument.Parse(DailyJson);

        WeatherInfo? weather = QWeatherWeatherProvider.ParseWeather(
            current.RootElement,
            daily.RootElement,
            "当前位置");

        Assert.NotNull(weather);
        Assert.Equal(31.71, weather.Temperature, 3);
        Assert.Equal("少云", weather.Description);
    }

    [Fact]
    public void ParseWeather_ReturnsNullForErrorPayload()
    {
        using JsonDocument error = JsonDocument.Parse("""{"code":"401","message":"unauthorized"}""");
        using JsonDocument daily = JsonDocument.Parse(DailyJson);

        Assert.Null(QWeatherWeatherProvider.ParseWeather(error.RootElement, daily.RootElement, "北京"));
    }

    [Theory]
    [InlineData("abc.re.qweatherapi.com", "abc.re.qweatherapi.com")]
    [InlineData("https://abc.re.qweatherapi.com/", "abc.re.qweatherapi.com")]
    [InlineData("  https://abc.re.qweatherapi.com  ", "abc.re.qweatherapi.com")]
    public void TryNormalizeApiHost_AcceptsHostAndUrl(string input, string expected)
    {
        Assert.True(QWeatherWeatherProvider.TryNormalizeApiHost(input, out string host));
        Assert.Equal(expected, host);
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://abc.re.qweatherapi.com")]
    [InlineData("https://abc.re.qweatherapi.com/api")]
    [InlineData("https://abc.re.qweatherapi.com?x=1")]
    public void TryNormalizeApiHost_RejectsInvalidValues(string input)
    {
        Assert.False(QWeatherWeatherProvider.TryNormalizeApiHost(input, out _));
    }

    [Fact]
    public void CreateToken_UsesEdDsaHeaderAndClaims_AndVerifiesSignature()
    {
        Ed25519PrivateKeyParameters privateKey = new(new SecureRandom());
        string privateKeyPem = ExportPrivateKeyPem(privateKey);
        DateTimeOffset now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

        string token = QWeatherJwt.CreateToken(
            "key-id",
            "developer-id",
            "project-id",
            privateKeyPem,
            now);

        string[] parts = token.Split('.');
        Assert.Equal(3, parts.Length);

        using JsonDocument header = JsonDocument.Parse(QWeatherJwt.Base64UrlDecode(parts[0]));
        Assert.Equal("EdDSA", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("key-id", header.RootElement.GetProperty("kid").GetString());

        using JsonDocument payload = JsonDocument.Parse(QWeatherJwt.Base64UrlDecode(parts[1]));
        Assert.Equal("developer-id", payload.RootElement.GetProperty("iss").GetString());
        Assert.Equal("project-id", payload.RootElement.GetProperty("sub").GetString());
        Assert.Equal(now.ToUnixTimeSeconds() - 30, payload.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(now.ToUnixTimeSeconds() + QWeatherJwt.TokenLifetimeSeconds,
            payload.RootElement.GetProperty("exp").GetInt64());

        Ed25519Signer verifier = new();
        verifier.Init(false, privateKey.GeneratePublicKey());
        byte[] signingInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        verifier.BlockUpdate(signingInput, 0, signingInput.Length);
        Assert.True(verifier.VerifySignature(QWeatherJwt.Base64UrlDecode(parts[2])));
    }

    [Fact]
    public void TryValidatePrivateKey_RejectsInvalidPem()
    {
        Assert.False(QWeatherJwt.TryValidatePrivateKey("not a pem", out string error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void TryValidatePrivateKey_AcceptsGeneratedPkcs8Pem()
    {
        Ed25519PrivateKeyParameters privateKey = new(new SecureRandom());
        string pem = ExportPrivateKeyPem(privateKey);

        Assert.True(QWeatherJwt.TryValidatePrivateKey(pem, out string error));
        Assert.Empty(error);
    }

    private static string ExportPrivateKeyPem(Ed25519PrivateKeyParameters privateKey)
    {
        PrivateKeyInfo privateKeyInfo = PrivateKeyInfoFactory.CreatePrivateKeyInfo(privateKey);
        using StringWriter writer = new();
        using (PemWriter pemWriter = new(writer))
        {
            pemWriter.WriteObject(privateKeyInfo);
        }

        return writer.ToString();
    }
}
