using CornerCalendar.Core.Models;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 解析 RSS 2.0、RSS 1.0 (RDF) 与 Atom，输出供缓存和界面使用的纯文本条目。
/// </summary>
internal static partial class RssFeedParser
{
    internal const int MaxItemsPerFeed = 60;
    private const int MaxSummaryLength = 480;
    private const long MaxDocumentCharacters = 5_000_000;

    private static readonly Regex ScriptStylePattern = new(
        @"<(script|style)\b[^>]*>.*?</\1\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex BreakPattern = new(
        @"<(?:br\s*/?|/p|/div|/li|/h[1-6])\b[^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TagPattern = new(
        @"<[^>]+>",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex WhitespacePattern = new(
        @"\s+",
        RegexOptions.Compiled);

    internal static RssParsedFeed Parse(string xml, string sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            throw new FormatException("订阅源返回了空内容");
        }

        XDocument document;
        try
        {
            XmlReaderSettings settings = new()
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = MaxDocumentCharacters
            };
            using StringReader textReader = new(xml);
            using XmlReader xmlReader = XmlReader.Create(textReader, settings);
            document = XDocument.Load(xmlReader, LoadOptions.None);
        }
        catch (XmlException ex)
        {
            throw new FormatException("订阅源内容不是有效的 RSS 或 Atom", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new FormatException("订阅源内容超出大小限制或格式无效", ex);
        }

        XElement? root = document.Root;
        if (root is null)
        {
            throw new FormatException("订阅源缺少根节点");
        }

        string rootName = root.Name.LocalName;
        string? rawTitle;
        List<RssFeedItem> items;

        if (rootName.Equals("rss", StringComparison.OrdinalIgnoreCase))
        {
            XElement? channel = root.Elements().FirstOrDefault(element => IsNamed(element, "channel"));
            if (channel is null)
            {
                throw new FormatException("RSS 缺少 channel 节点");
            }

            rawTitle = ReadChildValue(channel, "title");
            items = ReadItems(channel.Elements().Where(element => IsNamed(element, "item")), sourceUrl);
        }
        else if (rootName.Equals("RDF", StringComparison.OrdinalIgnoreCase))
        {
            XElement? channel = root.Elements().FirstOrDefault(element => IsNamed(element, "channel"));
            rawTitle = channel is null ? null : ReadChildValue(channel, "title");
            items = ReadItems(root.Elements().Where(element => IsNamed(element, "item")), sourceUrl);
        }
        else if (rootName.Equals("feed", StringComparison.OrdinalIgnoreCase))
        {
            rawTitle = ReadChildValue(root, "title");
            items = ReadItems(root.Elements().Where(element => IsNamed(element, "entry")), sourceUrl);
        }
        else
        {
            throw new FormatException("不支持的订阅格式，仅支持 RSS 与 Atom");
        }

        string feedTitle = CleanText(rawTitle);
        if (string.IsNullOrWhiteSpace(feedTitle))
        {
            feedTitle = GetHost(sourceUrl);
        }

        return new RssParsedFeed
        {
            FeedTitle = feedTitle,
            Items = items
        };
    }

    private static List<RssFeedItem> ReadItems(IEnumerable<XElement> elements, string sourceUrl)
    {
        List<RssFeedItem> items = new(MaxItemsPerFeed);
        foreach ((XElement element, DateTimeOffset? publishedAt) in elements
            .Select(element => (Element: element, PublishedAt: ReadPublishedAt(element)))
            .OrderByDescending(entry => entry.PublishedAt))
        {
            RssFeedItem? item = ReadItem(element, sourceUrl, publishedAt);
            if (item is null)
                continue;

            items.Add(item);
            if (items.Count == MaxItemsPerFeed)
                break;
        }

        return items;
    }

    private static RssFeedItem? ReadItem(XElement element, string sourceUrl, DateTimeOffset? publishedAt)
    {
        string title = CleanText(ReadChildValue(element, "title"));
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        string summary = CleanText(ReadContent(element));
        if (summary.Length > MaxSummaryLength)
        {
            int length = MaxSummaryLength - 1;
            if (char.IsHighSurrogate(summary[length - 1]))
            {
                length--;
            }

            summary = summary[..length].TrimEnd() + "…";
        }

        return new RssFeedItem
        {
            Title = title,
            Link = ReadLink(element, sourceUrl),
            Summary = summary,
            PublishedAt = publishedAt
        };
    }

    private static string ReadContent(XElement item)
    {
        string[] names = ["encoded", "content", "description", "summary"];
        foreach (string name in names)
        {
            XElement? element = item.Elements().FirstOrDefault(child => IsNamed(child, name));
            if (element is null)
            {
                continue;
            }

            string raw = element.HasElements
                ? string.Join(" ", element.Nodes().Select(node =>
                    node is XElement ? node.ToString(SaveOptions.DisableFormatting) : node.ToString()))
                : element.Value;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }
        }

        return "";
    }

    private static string ReadLink(XElement item, string sourceUrl)
    {
        foreach (XElement element in item.Elements().Where(child => IsNamed(child, "link")))
        {
            string? rel = (string?)element.Attribute("rel");
            if (!string.IsNullOrWhiteSpace(rel)
                && !rel.Equals("alternate", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? href = (string?)element.Attribute("href");
            string candidate = string.IsNullOrWhiteSpace(href) ? element.Value.Trim() : href.Trim();
            if (TryResolveHttpUrl(candidate, sourceUrl, out string resolved))
            {
                return resolved;
            }
        }

        string[] idNames = ["guid", "id"];
        foreach (string name in idNames)
        {
            XElement? idElement = item.Elements().FirstOrDefault(child => IsNamed(child, name));
            if (idElement is null)
            {
                continue;
            }

            string? isPermalink = (string?)idElement.Attribute("isPermaLink");
            if (isPermalink is not null && isPermalink.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryResolveHttpUrl(idElement.Value.Trim(), sourceUrl, out string resolved))
            {
                return resolved;
            }
        }

        return "";
    }

    private static bool TryResolveHttpUrl(string candidate, string sourceUrl, out string resolved)
    {
        resolved = "";
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        Uri? absolute;
        if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? direct))
        {
            absolute = direct;
        }
        else if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out Uri? baseUri)
            && Uri.TryCreate(baseUri, candidate, out Uri? relative))
        {
            absolute = relative;
        }
        else
        {
            return false;
        }

        if ((absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrWhiteSpace(absolute.Host))
        {
            return false;
        }

        resolved = absolute.AbsoluteUri;
        return true;
    }

    private static DateTimeOffset? ReadPublishedAt(XElement item)
    {
        string[] names = ["pubDate", "published", "updated", "date", "created", "issued", "modified"];
        foreach (string name in names)
        {
            string value = ReadChildValue(item, name);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            if (DateTimeOffset.TryParse(
                    value.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static string CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        string text = value;
        for (int pass = 0; pass < 3; pass++)
        {
            text = ScriptStylePattern.Replace(text, " ");
            text = BreakPattern.Replace(text, " ");
            text = TagPattern.Replace(text, " ");
            string decoded = WebUtility.HtmlDecode(text);
            if (string.Equals(decoded, text, StringComparison.Ordinal))
            {
                break;
            }

            text = decoded;
        }

        text = ScriptStylePattern.Replace(text, " ");
        text = TagPattern.Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        return WhitespacePattern.Replace(text, " ").Trim();
    }

    private static string ReadChildValue(XElement parent, string localName)
    {
        XElement? child = parent.Elements().FirstOrDefault(element => IsNamed(element, localName));
        return child?.Value ?? "";
    }

    private static bool IsNamed(XElement element, string localName) =>
        element.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase);

    private static string GetHost(string sourceUrl)
    {
        return Uri.TryCreate(sourceUrl, UriKind.Absolute, out Uri? uri)
            && !string.IsNullOrWhiteSpace(uri.Host)
                ? uri.Host
                : "RSS";
    }
}
