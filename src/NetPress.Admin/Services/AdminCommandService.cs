using System.Text.Json.Serialization;
using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Kernel.Admin;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>命令面板里的一条（给页面脚本的数据）。</summary>
/// <param name="Id">ID。</param>
/// <param name="Label">显示名。</param>
/// <param name="Url">跳转地址。</param>
/// <param name="Group">分组标题。</param>
/// <param name="Icon">图标名。</param>
/// <param name="Keywords">额外关键词。</param>
public sealed record AdminCommandEntry(string Id, string Label, string Url, string Group, string? Icon, IReadOnlyList<string> Keywords);

/// <summary>命令面板（35 P03）的命令列表：核心生成的「新建 X」与「打开 X」、登记的命令；按能力过滤。请求作用域。</summary>
public sealed class AdminCommandService(IAdminCommandRegistry registry, IContentTypeRegistry contentTypes, AdminMenuService menu, AdminContext admin, IStringLocalizer translator)
{
    /// <summary>当前用户可用的命令。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>命令。</returns>
    public async ValueTask<IReadOnlyList<AdminCommandEntry>> GetAsync(CancellationToken cancellationToken = default)
    {
        var owned = await admin.GetCapabilitiesAsync(cancellationToken);
        var removed = new HashSet<string>((registry as AdminCommandRegistry)?.Removed ?? [], StringComparer.Ordinal);
        var result = new List<AdminCommandEntry>();

        foreach (var type in contentTypes.All)
        {
            if (!type.ShowInAdmin || !owned.Contains(Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Create)))
            {
                continue;
            }

            var id = "new:" + type.Name;
            if (!removed.Contains(id))
            {
                result.Add(new AdminCommandEntry(id, type.NewLabel is { } newLabel ? admin.Localize(type.PluginId, newLabel) : translator["ContentEdit.AddNew", admin.Localize(type.PluginId, type.Label)].Value, AdminPaths.ContentNew(type.Name), translator["AdminTopbar.AddNew"].Value, "plus", [type.Name]));
            }
        }

        foreach (var command in registry.All)
        {
            if (!removed.Contains(command.Id) && AdminContext.Satisfies(owned, command.Capabilities))
            {
                result.Add(new AdminCommandEntry(command.Id, admin.Localize(command.PluginId, command.Label), command.Url, command.Group is { } group ? admin.Localize(command.PluginId, group) : translator["CommandPalette.Command"].Value, command.Icon, command.Keywords));
            }
        }

        foreach (var section in await menu.GetAsync(cancellationToken))
        {
            foreach (var item in section.Items)
            {
                if (item.Children.Count == 0)
                {
                    AddOpen(result, removed, item, item.Label, item.Icon, translator);
                    continue;
                }

                foreach (var child in item.Children)
                {
                    AddOpen(result, removed, child, translator["AdminCommand.Label", item.Label, child.Label].Value, item.Icon, translator);
                }
            }
        }

        return result;
    }

    private static void AddOpen(List<AdminCommandEntry> result, HashSet<string> removed, AdminMenuEntry entry, string label, string? icon, IStringLocalizer translator)
    {
        if (entry.Url is null)
        {
            return;
        }

        var id = "open:" + entry.Id;
        if (!removed.Contains(id))
        {
            result.Add(new AdminCommandEntry(id, label, entry.Url, translator["AdminCommand.GoTo"].Value, icon, []));
        }
    }
}

/// <summary>后台页面里嵌给脚本的 JSON。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IReadOnlyList<AdminCommandEntry>))]
internal sealed partial class AdminJsonContext : JsonSerializerContext
{
}
