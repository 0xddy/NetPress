namespace NetPress.Blocks;

/// <summary>同步样板保留 WordPress 的覆盖键，按本地定义映射到对应属性。</summary>
internal static class PatternOverrides
{
    internal const string Source = "core/pattern-overrides";
    internal const string Default = "__default";

    internal static readonly (string Type, string Native, string Local)[] Slots =
    [
        ("core/paragraph", "content", "text"), ("core/heading", "content", "text"),
        ("core/list-item", "content", "text"),
        ("core/image", "id", "media"), ("core/image", "url", "src"), ("core/image", "title", "title"),
        ("core/image", "alt", "alt"), ("core/image", "caption", "caption"),
        ("core/button", "url", "url"), ("core/button", "text", "text"),
        ("core/button", "linkTarget", "target"), ("core/button", "rel", "rel"),
        ("core/post-date", "datetime", "datetime"),
        ("core/navigation-link", "url", "url"), ("core/navigation-submenu", "url", "url"),
    ];
}
