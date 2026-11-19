using System.Text.RegularExpressions;

namespace NetPress.Blocks;

/// <summary>供区块渲染和 WXR 共用的公开出版物地址识别。</summary>
internal sealed partial record PublicationEmbedSource(string Provider, string Url, string Id, string? Publisher = null)
{
    internal static bool IsProvider(string? provider) => provider is "canva" or "issuu" or "scribd" or "pinterest" or "amazon-kindle";

    internal static bool CanResize(string? provider) => provider is "issuu" or "scribd";

    internal static PublicationEmbedSource? Find(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
            !address.IsDefaultPort || address.UserInfo.Length != 0 || url!.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        var path = address.AbsolutePath.TrimEnd('/');
        switch (address.Host)
        {
            case "canva.com" or "www.canva.com" when CanvaPath().Match(path) is { Success: true } canva:
                return new("canva", "https://www.canva.com" + path, canva.Groups[1].Value);
            case "issuu.com" or "www.issuu.com" when IssuuPath().Match(path) is { Success: true } issuu:
                return new("issuu", "https://issuu.com" + path, issuu.Groups[2].Value, issuu.Groups[1].Value);
            case "scribd.com" or "www.scribd.com" when ScribdPath().Match(path) is { Success: true } scribd:
                return new("scribd", "https://www.scribd.com" + path, scribd.Groups[1].Value);
            case "amazon.com" or "www.amazon.com" when KindlePath().Match(path) is { Success: true } kindle:
                var asin = kindle.Groups[1].Value.ToUpperInvariant();
                return new("amazon-kindle", "https://www.amazon.com/dp/" + asin, asin);
            default:
                if (PinterestHost().IsMatch(address.Host) && PinterestPath().Match(path) is { Success: true } pin)
                    return new("pinterest", "https://www.pinterest.com" + path + "/", pin.Groups[1].Value);
                return null;
        }
    }

    [GeneratedRegex(@"\A/design/([A-Za-z0-9_-]{4,80})(?:/[A-Za-z0-9_-]{4,120})?/view\z", RegexOptions.CultureInvariant)]
    private static partial Regex CanvaPath();

    [GeneratedRegex(@"\A/([A-Za-z0-9_-]{1,100})/docs/([A-Za-z0-9_-]{1,160})\z", RegexOptions.CultureInvariant)]
    private static partial Regex IssuuPath();

    [GeneratedRegex(@"\A/(?:doc|document)/([0-9]{1,24})(?:/[^/]{1,512})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex ScribdPath();

    [GeneratedRegex(@"\A(?:/[^/]{1,512})?/dp/([A-Za-z0-9]{10})\z", RegexOptions.CultureInvariant)]
    private static partial Regex KindlePath();

    [GeneratedRegex(@"\A(?:(?:[a-z]{2}|www)\.)?pinterest\.com(?:\.(?:au|mx))?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PinterestHost();

    [GeneratedRegex(@"\A/pin/([0-9]{1,24})\z", RegexOptions.CultureInvariant)]
    private static partial Regex PinterestPath();
}
