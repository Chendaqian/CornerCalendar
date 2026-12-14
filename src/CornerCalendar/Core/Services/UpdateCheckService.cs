using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>GitHub 上最新 Release 的标签与页面地址。</summary>
public sealed record UpdateInfo(string Tag, string ReleaseUrl);

/// <summary>
/// 检查 GitHub Releases 的最新版本。设置页的手动检查与启动后的自动检查共用。
/// </summary>
public static class UpdateCheckService
{
    private const string GitHubLatestReleaseApi = "https://api.github.com/repos/Chendaqian/CornerCalendar/releases/latest";
    public const string GitHubReleasesUrl = "https://github.com/Chendaqian/CornerCalendar/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CornerCalendar/1.0");
        return client;
    }

    /// <summary>
    /// 应用版本号（来自 csproj 的 Version，构建时写入 InformationalVersion；
    /// SDK 可能追加 "+提交哈希" 后缀，需截断）
    /// </summary>
    public static string CurrentVersion
    {
        get
        {
            string version = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0";
            int plus = version.IndexOf('+');
            return plus >= 0 ? version[..plus] : version;
        }
    }

    /// <summary>
    /// 请求最新 Release。接口不可达、返回内容异常或缺少标签时返回 null。
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken cancellationToken)
    {
        string json = await Http.GetStringAsync(GitHubLatestReleaseApi, cancellationToken);
        return ParseLatestRelease(json);
    }

    /// <summary>解析 releases/latest 接口的返回；标签为空时返回 null。</summary>
    public static UpdateInfo? ParseLatestRelease(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        string tag = document.RootElement.TryGetProperty("tag_name", out JsonElement tagElement)
            && tagElement.ValueKind == JsonValueKind.String
                ? tagElement.GetString()?.Trim() ?? ""
                : "";
        if (tag.Length == 0)
            return null;

        string releaseUrl = document.RootElement.TryGetProperty("html_url", out JsonElement urlElement)
            && urlElement.ValueKind == JsonValueKind.String
                ? urlElement.GetString() ?? GitHubReleasesUrl
                : GitHubReleasesUrl;
        return new UpdateInfo(tag, releaseUrl.Length > 0 ? releaseUrl : GitHubReleasesUrl);
    }

    /// <summary>
    /// 最新版本是否高于当前版本。任一版本号无法解析时按有新版本处理，交给用户判断。
    /// </summary>
    public static bool IsNewer(string latestTag, string currentVersion)
    {
        if (!Version.TryParse(Normalize(latestTag), out Version? latest)
            || !Version.TryParse(Normalize(currentVersion), out Version? current))
            return true;

        return latest > current;
    }

    /// <summary>
    /// 是否需要自动提醒：有新版本，且该版本未被用户跳过。
    /// </summary>
    public static bool ShouldNotify(string latestTag, string currentVersion, string skippedVersion)
        => IsNewer(latestTag, currentVersion) && !IsSameTag(latestTag, skippedVersion);

    /// <summary>两个标签是否指向同一版本，标签写法不同（如 v1.4.1 与 1.4.1）也算相同。</summary>
    public static bool IsSameTag(string left, string right)
    {
        string normalizedLeft = Normalize(left);
        string normalizedRight = Normalize(right);
        if (normalizedLeft.Length == 0 || normalizedRight.Length == 0)
            return false;
        if (string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase))
            return true;

        return Version.TryParse(normalizedLeft, out Version? leftVersion)
            && Version.TryParse(normalizedRight, out Version? rightVersion)
            && leftVersion == rightVersion;
    }

    private static string Normalize(string tag) => tag.Trim().TrimStart('v', 'V');
}
