using NetPress.Contents;

namespace NetPress.Modules.Posts;

/// <summary>文章与页面：两种核心内容类型；分类与标签：两个核心分类法。正文过滤器（智能引号、嵌入展开）随后续阶段加入。</summary>
public sealed class PostsPlugin : Plugin
{
    /// <summary>文章类型名。</summary>
    public const string PostType = "post";

    /// <summary>页面类型名。</summary>
    public const string PageType = "page";

    /// <summary>分类（分层）。</summary>
    public const string CategoryTaxonomy = "category";

    /// <summary>标签（扁平）。</summary>
    public const string TagTaxonomy = "tag";

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 文章：固定链接 /{slug}，出现在首页列表；没有单独的归档页（首页就是）
        shell.ContentTypes.Add(PostType, t => t
            .Label("文章")
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Excerpt | ContentFeature.FeaturedImage | ContentFeature.Revisions | ContentFeature.Comments | ContentFeature.Author)
            .Admin(icon: "posts", order: 10, newLabel: "写文章")
            .Public("/{slug}", showOnFrontPage: true));

        // 页面：同样 /{slug}，分层、可排序，不进首页列表；只有管理员与编辑能写（作者、投稿者默认没有页面的能力）
        shell.ContentTypes.Add(PageType, t => t
            .Label("页面")
            .Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.FeaturedImage | ContentFeature.Revisions | ContentFeature.Hierarchy | ContentFeature.Ordering | ContentFeature.Author)
            .Capabilities(authors: [], contributors: [])
            .Admin(icon: "pages", order: 20)
            .Public("/{slug}"));

        // 分类：分层，归档在 /category/{slug}；标签：扁平，归档在 /tag/{slug}；都只挂在文章上
        shell.Taxonomies.Add(CategoryTaxonomy, t => t.Label("分类").Hierarchical().Public("category").For(PostType));
        shell.Taxonomies.Add(TagTaxonomy, t => t.Label("标签").Public("tag").For(PostType));
    }
}
