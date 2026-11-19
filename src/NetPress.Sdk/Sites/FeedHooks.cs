using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Routing;

namespace NetPress.Sites;

/// <summary>公开内容订阅的扩展点。</summary>
public static class FeedHooks
{
    /// <summary>当前页面是否公布其列表订阅链接。全站和评论订阅不受此开关影响。</summary>
    public static readonly AsyncFilterHook<bool, RouteValues> Discovery = new("feed.discovery");

    /// <summary>变换 RSS、Atom 条目的摘要和全文。受密码保护的内容不调用此钩子。</summary>
    public static readonly AsyncFilterHook<FeedEntryText, FeedEntryArgs> Entry = new("feed.entry");
}

/// <summary>一个订阅条目的内容。</summary>
/// <param name="Summary">摘要，默认纯文本。</param>
/// <param name="Body">全文 HTML，仅当站点发布全文订阅时有值。</param>
public sealed record FeedEntryText(string? Summary, string? Body)
{
    /// <summary>摘要是否已安全编码成 HTML。</summary>
    public bool SummaryIsHtml { get; init; }
}

/// <summary>订阅条目附带的信息。</summary>
/// <param name="Content">公开内容。</param>
/// <param name="Url">内容绝对地址。</param>
/// <param name="Author">作者显示名。</param>
public sealed record FeedEntryArgs(Content Content, string Url, string? Author);
