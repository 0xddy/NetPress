using System.Globalization;
using NetPress.Contents.Fields;
using NetPress.Documents;
using NetPress.Plugins;

namespace NetPress.Admin.Services;

/// <summary>按站点、账号、主题和内容类型保存块编辑器的模板显示偏好。</summary>
internal sealed class ContentTemplatePreferences(AdminContext admin, IDocumentStoreFactory documents, IDistributedLock writeLock)
{
    private const string Collection = "content-template-preferences";
    private readonly IDocumentStore<string> _store = documents.Create("netpress.admin", FieldJsonContext.Default.String, new DocumentIndexes<string>());

    internal async Task<bool?> ReadAsync(string theme, string type, CancellationToken ct)
    {
        if (admin.UserId is not { } user)
            return null;
        return await _store.GetAsync(Collection, Key(user, theme, type), ct) switch
        {
            "on" => true,
            "off" => false,
            _ => null,
        };
    }

    internal async Task<bool> SaveAsync(string theme, string type, bool show, CancellationToken ct)
    {
        if (admin.UserId is not { } user)
            return false;
        var key = Key(user, theme, type);
        await using var lease = await writeLock.AcquireAsync("netpress.admin." + Collection + "." + key, ct);
        await _store.SaveAsync(Collection, key, show ? "on" : "off", ct);
        return true;
    }

    private static string Key(long user, string theme, string type) =>
        user.ToString(CultureInfo.InvariantCulture) + ":" + theme + ":" + type;
}
