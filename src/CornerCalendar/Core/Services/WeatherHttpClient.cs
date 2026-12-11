using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 天气相关 HTTP 请求的公共入口：统一超时、User-Agent 与 Gzip 解压。
/// </summary>
internal static class WeatherHttpClient
{
    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        SocketsHttpHandler handler = new()
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        HttpClient client = new(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CornerCalendar/1.0");
        return client;
    }

    public static async Task<JsonDocument> GetJsonAsync(
        string url,
        CancellationToken cancellationToken,
        Action<HttpRequestMessage>? configureRequest = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        configureRequest?.Invoke(request);

        using HttpResponseMessage response = await Http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            string detail = await response.Content.ReadAsStringAsync(cancellationToken);
            if (detail.Length > 300)
                detail = detail[..300];
            throw new HttpRequestException(
                $"天气请求失败（HTTP {(int)response.StatusCode}）：{detail}",
                null,
                response.StatusCode);
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }
}
