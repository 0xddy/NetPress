using System.Text.Json.Serialization;

namespace NetPress.Modules.Feeds;

/// <summary>Feed 设置（设置键 <see cref="Key"/>）。</summary>
public sealed class FeedSettings
{
    /// <summary>设置键。</summary>
    public const string Key = "netpress.feeds";

    /// <summary>每个 feed 的条数（1–100，默认 20）。</summary>
    public int ItemCount { get; set; } = 20;

    /// <summary>输出全文（<c>content:encoded</c> / Atom <c>content</c>）而不只是摘要（默认关）。</summary>
    public bool FullText { get; set; }
}

/// <summary>Feed 设置的序列化上下文。</summary>
[JsonSerializable(typeof(FeedSettings))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class FeedJsonContext : JsonSerializerContext;
