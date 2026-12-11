using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 和风天气 JWT 令牌：EdDSA（Ed25519）签名，供 API 请求的 Authorization 头使用。
/// 文档要求 iss=开发者 ID、sub=项目 ID、kid=凭据 ID，iat/exp 为秒级时间戳。
/// </summary>
internal static class QWeatherJwt
{
    /// <summary>令牌有效期。和风天气允许较长有效期，这里取 15 分钟并提前刷新。</summary>
    public const int TokenLifetimeSeconds = 900;

    public static string CreateToken(
        string keyId,
        string developerId,
        string projectId,
        string privateKeyPem,
        DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(keyId))
            throw new ArgumentException("凭据 ID 不能为空。", nameof(keyId));
        if (string.IsNullOrWhiteSpace(developerId))
            throw new ArgumentException("开发者 ID 不能为空。", nameof(developerId));
        if (string.IsNullOrWhiteSpace(projectId))
            throw new ArgumentException("项目 ID 不能为空。", nameof(projectId));

        Ed25519PrivateKeyParameters privateKey = LoadPrivateKey(privateKeyPem);
        DateTimeOffset issuedAt = now ?? DateTimeOffset.UtcNow;
        long iat = issuedAt.AddSeconds(-30).ToUnixTimeSeconds();
        long exp = issuedAt.AddSeconds(TokenLifetimeSeconds).ToUnixTimeSeconds();

        string header = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            alg = "EdDSA",
            kid = keyId.Trim()
        }));
        string payload = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = developerId.Trim(),
            sub = projectId.Trim(),
            iat,
            exp
        }));
        string signingInput = $"{header}.{payload}";
        byte[] data = Encoding.ASCII.GetBytes(signingInput);

        Ed25519Signer signer = new();
        signer.Init(true, privateKey);
        signer.BlockUpdate(data, 0, data.Length);
        string signature = Base64UrlEncode(signer.GenerateSignature());
        return $"{signingInput}.{signature}";
    }

    /// <summary>
    /// 校验用户粘贴的 PEM 私钥能否解析为 Ed25519 私钥；用于设置保存时提前提示。
    /// </summary>
    public static bool TryValidatePrivateKey(string? privateKeyPem, out string error)
    {
        try
        {
            _ = LoadPrivateKey(privateKeyPem ?? string.Empty);
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static Ed25519PrivateKeyParameters LoadPrivateKey(string privateKeyPem)
    {
        string text = (privateKeyPem ?? string.Empty).Trim();
        if (text.Length == 0)
            throw new FormatException("私钥为空。");
        if (!text.Contains("BEGIN", StringComparison.Ordinal))
            throw new FormatException("私钥不是 PEM 格式，请粘贴完整内容（包含 BEGIN/END 行）。");

        object? pemObject;
        try
        {
            using StringReader reader = new(text);
            pemObject = new PemReader(reader).ReadObject();
        }
        catch (Exception ex)
        {
            throw new FormatException("无法解析 Ed25519 私钥，请使用和风天气控制台下载的 PKCS#8 PEM 私钥。", ex);
        }

        try
        {
            return pemObject switch
            {
                Ed25519PrivateKeyParameters key => key,
                AsymmetricCipherKeyPair pair when pair.Private is Ed25519PrivateKeyParameters key => key,
                PrivateKeyInfo info when PrivateKeyFactory.CreateKey(info) is Ed25519PrivateKeyParameters key => key,
                _ => throw new FormatException("私钥不是 Ed25519 类型，请确认使用的是和风天气控制台生成的私钥。")
            };
        }
        catch (FormatException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new FormatException("无法读取 Ed25519 私钥。", ex);
        }
    }

    private static string Base64UrlEncode(byte[] bytes)
        => Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    /// <summary>
    /// 仅供测试验证签名使用：把 JWT 的 base64url 段还原为字节。
    /// </summary>
    internal static byte[] Base64UrlDecode(string value)
    {
        string padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            2 => "==",
            3 => "=",
            _ => string.Empty
        };
        return Convert.FromBase64String(padded);
    }
}
