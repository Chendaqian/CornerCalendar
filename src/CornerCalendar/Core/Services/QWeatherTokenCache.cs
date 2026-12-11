using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 按凭据缓存和风天气 JWT，避免每次请求都重新解析私钥和签名。
/// </summary>
internal static class QWeatherTokenCache
{
    private static readonly ConcurrentDictionary<string, CachedToken> Tokens = new(StringComparer.Ordinal);
    private static readonly object Sync = new();

    public static string GetToken(WeatherProviderOptions options)
    {
        string cacheKey = BuildCacheKey(options);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (TryGetToken(cacheKey, now, out string token))
            return token;

        lock (Sync)
        {
            if (TryGetToken(cacheKey, now, out token))
                return token;

            string created = QWeatherJwt.CreateToken(
                options.KeyId,
                options.DeveloperId,
                options.ProjectId,
                options.PrivateKey,
                now);
            Tokens[cacheKey] = new CachedToken(
                created,
                now.AddSeconds(QWeatherJwt.TokenLifetimeSeconds));
            return created;
        }
    }

    private static bool TryGetToken(
        string cacheKey,
        DateTimeOffset now,
        out string token)
    {
        token = string.Empty;
        if (!Tokens.TryGetValue(cacheKey, out CachedToken? cached))
            return false;

        // 提前一分钟换令牌，避免请求途中过期。
        if (cached.ExpiresAtUtc - TimeSpan.FromSeconds(60) <= now)
            return false;

        token = cached.Token;
        return true;
    }

    private static string BuildCacheKey(WeatherProviderOptions options)
    {
        string material =
            $"{options.DeveloperId}\n{options.ProjectId}\n{options.KeyId}\n{options.PrivateKey}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    private sealed record CachedToken(string Token, DateTimeOffset ExpiresAtUtc);
}
