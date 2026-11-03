using System.Globalization;
using NetPress.Contents.Fields;
using NetPress.Documents;
using NetPress.Plugins;

namespace NetPress.Admin.Services;

/// <summary>文章列表的查看模式，按当前站点的账号保存，文章、页面和其他内容类型共用。</summary>
internal sealed class PostListMode(AdminContext admin, IDocumentStoreFactory documents, IDistributedLock writeLock)
{
    private const string Collection = "posts-list-mode";
    private readonly IDocumentStore<string> _store = documents.Create("netpress.admin", FieldJsonContext.Default.String, new DocumentIndexes<string>());

    internal async Task<bool> ExpandedAsync(CancellationToken cancellationToken) =>
        admin.UserId is long userId && await _store.GetAsync(Collection, userId.ToString(CultureInfo.InvariantCulture), cancellationToken) == "excerpt";

    internal async Task SaveAsync(bool expanded, CancellationToken cancellationToken)
    {
        if (admin.UserId is not long userId)
            return;
        var key = userId.ToString(CultureInfo.InvariantCulture);
        await using var lease = await writeLock.AcquireAsync("netpress.admin.posts-list-mode", cancellationToken);
        if (expanded)
            await _store.SaveAsync(Collection, key, "excerpt", cancellationToken);
        else
            await _store.DeleteAsync(Collection, key, cancellationToken);
    }
}
