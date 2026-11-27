using NetPress.Hooks;

namespace NetPress.Contents;

/// <summary>保存前，可否决。<see cref="Before"/> 为修改前的内容，新建时为 <see langword="null"/>。</summary>
/// <param name="Draft">即将保存的草稿（已过 <c>Normalize</c>，slug 已生成）。</param>
/// <param name="Before">修改前的内容。</param>
public sealed record ContentSaving(ContentDraft Draft, Content? Before) : VetoableArgs;

/// <summary>保存后。</summary>
/// <param name="Content">保存后的内容。</param>
/// <param name="Before">修改前的内容；新建时为 <see langword="null"/>。</param>
/// <param name="IsNew">是否新建。</param>
public sealed record ContentSaved(Content Content, Content? Before, bool IsNew);

/// <summary>状态迁移。</summary>
/// <param name="Content">迁移后的内容。</param>
/// <param name="From">原状态；新建时为 <see langword="null"/>。</param>
/// <param name="To">新状态。</param>
public sealed record ContentStatusChanged(Content Content, string? From, string To);

/// <summary>状态变为已发布。</summary>
/// <param name="Content">内容。</param>
public sealed record ContentPublished(Content Content);

/// <summary>内容钩子。带键的钩子以内容类型为键：<c>ContentHooks.Saved.For("post")</c>。</summary>
public static class ContentHooks
{
    /// <summary>输出标题前。参数：所属内容的引用。相当于 WordPress 的 <c>the_title</c>。</summary>
    public static readonly KeyedFilterHook<string, ContentRef> Title = new("content.title");

    /// <summary>正文渲染完成后的 HTML。相当于 WordPress 的 <c>the_content</c>。</summary>
    public static readonly KeyedFilterHook<Html, ContentRef> Body = new("content.body");

    /// <summary>输出摘要前。相当于 WordPress 的 <c>get_the_excerpt</c>。</summary>
    public static readonly KeyedFilterHook<string, ContentRef> Excerpt = new("content.excerpt");

    /// <summary>展示或公开输出特色图前（异步，可做 I/O，如水印改图、CDN 裁图、防盗链代理、默认封面兜底）。不用于编辑回显、审计与 WXR 导出。</summary>
    public static readonly KeyedAsyncFilterHook<FeaturedImage?, FeaturedImageContext> FeaturedImage = new("content.featured-image");

    /// <summary>保存前改写草稿（异步，可做 I/O，比如生成 slug）。此时 slug 已按默认规则生成，可以改。相当于 WordPress 的 <c>wp_insert_post_data</c>。</summary>
    public static readonly KeyedAsyncFilterHook<ContentDraft, ContentRef> Normalize = new("content.normalize");

    /// <summary>保存前，可否决。</summary>
    public static readonly KeyedActionHook<ContentSaving> Saving = new("content.saving");

    /// <summary>保存后。相当于 WordPress 的 <c>save_post</c>。</summary>
    public static readonly KeyedActionHook<ContentSaved> Saved = new("content.saved");

    /// <summary>状态迁移（任意两个状态之间，含新建）。相当于 WordPress 的 <c>transition_post_status</c>。</summary>
    public static readonly KeyedActionHook<ContentStatusChanged> StatusChanged = new("content.status-changed");

    /// <summary>状态变为已发布。相当于 WordPress 的 <c>publish_post</c>。</summary>
    public static readonly KeyedActionHook<ContentPublished> Published = new("content.published");

    /// <summary>彻底删除后。相当于 WordPress 的 <c>deleted_post</c>。</summary>
    public static readonly KeyedActionHook<ContentRef> Deleted = new("content.deleted");

    /// <summary>生成了一条修订（手动保存或发布）。相当于 WordPress 的 <c>_wp_put_post_revision</c>。</summary>
    public static readonly KeyedActionHook<ContentRevisionCreated> RevisionCreated = new("content.revision-created");

    /// <summary>从修订恢复后（在 <c>Saved</c> 之后）。相当于 WordPress 的 <c>wp_restore_post_revision</c>。</summary>
    public static readonly KeyedActionHook<ContentRestored> Restored = new("content.restored");
}
