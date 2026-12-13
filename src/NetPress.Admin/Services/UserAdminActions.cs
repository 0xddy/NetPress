using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NetPress.Hooks;
using NetPress.Kernel.Shells;
using NetPress.Plugins;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>校验并本地化后的单用户快捷操作。</summary>
/// <param name="PluginId">来源插件 ID。</param>
/// <param name="Id">操作局部 ID。</param>
/// <param name="Order">排序权重。</param>
/// <param name="Label">本地化后的显示文案。</param>
/// <param name="Url">已校验的后台站内链接。</param>
/// <param name="Danger">是否危险样式。</param>
/// <param name="AriaLabel">可选无障碍标签。</param>
public sealed record ResolvedUserAdminAction(
    string PluginId,
    string Id,
    int Order,
    string Label,
    string Url,
    bool Danger,
    string? AriaLabel);

/// <summary>收集、授权并校验用户列表与编辑页的插件快捷操作。请求作用域。</summary>
public sealed partial class UserAdminActions(IHooks hooks, AdminContext admin, ILogger<UserAdminActions> logger)
{
    private const int MaxLocalIdLength = 64;

    /// <summary>批量加载一组用户在指定展示面上的合法操作。</summary>
    /// <param name="users">目标用户集合。</param>
    /// <param name="surface">展示位置（列表行或编辑页顶栏）。</param>
    /// <param name="capabilities">当前请求用户拥有的能力集合。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>按用户 ID 分组的合法操作映射。</returns>
    public async Task<IReadOnlyDictionary<long, IReadOnlyList<ResolvedUserAdminAction>>> LoadAsync(
        IReadOnlyList<User> users,
        UserAdminSurface surface,
        IReadOnlySet<string> capabilities,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(capabilities);
        if (users.Count == 0)
        {
            return new Dictionary<long, IReadOnlyList<ResolvedUserAdminAction>>();
        }

        IReadOnlyList<UserAdminRowAction> raw;
        try
        {
            raw = await hooks.ApplyAsync(
                UserHooks.AdminRowActions,
                [],
                new UserAdminRowActionsArgs(users, admin.Principal, surface),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "加载用户扩展操作钩子失败（展示面 {Surface}）。", surface);
            return new Dictionary<long, IReadOnlyList<ResolvedUserAdminAction>>();
        }

        if (raw.Count == 0)
        {
            return new Dictionary<long, IReadOnlyList<ResolvedUserAdminAction>>();
        }

        var targetIds = new HashSet<long>(users.Count);
        foreach (var user in users)
        {
            targetIds.Add(user.Id);
        }

        var seen = new HashSet<(long UserId, string PluginId, string Id)>();
        var grouped = new Dictionary<long, List<ResolvedUserAdminAction>>();

        foreach (var item in raw)
        {
            if (item is null
                || !IsAllowedPluginId(item.PluginId)
                || !IsValidLocalId(item.Id)
                || !targetIds.Contains(item.UserId)
                || string.IsNullOrWhiteSpace(item.Label))
            {
                continue;
            }

            if (item.Capability is not null && !capabilities.Contains(item.Capability))
            {
                continue;
            }

            if (AdminPaths.TryAdminLink(item.Url) is not { } safeUrl)
            {
                logger.LogWarning("已过滤用户扩展操作中的非法站内链接：插件 {PluginId} 操作 {ActionId}。", item.PluginId, item.Id);
                continue;
            }

            if (!seen.Add((item.UserId, item.PluginId, item.Id)))
            {
                logger.LogWarning("忽略重复的用户扩展操作定义：用户 {UserId} 插件 {PluginId} 操作 {ActionId}。", item.UserId, item.PluginId, item.Id);
                continue;
            }

            var label = admin.Localize(item.PluginId, item.Label).Trim();
            if (label.Length == 0)
            {
                continue;
            }

            var ariaLabel = string.IsNullOrWhiteSpace(item.AriaLabel)
                ? null
                : admin.Localize(item.PluginId, item.AriaLabel).Trim();

            if (!grouped.TryGetValue(item.UserId, out var list))
            {
                list = [];
                grouped[item.UserId] = list;
            }

            list.Add(new ResolvedUserAdminAction(item.PluginId, item.Id, item.Order, label, safeUrl, item.Danger, ariaLabel));
        }

        var result = new Dictionary<long, IReadOnlyList<ResolvedUserAdminAction>>(grouped.Count);
        foreach (var (userId, list) in grouped)
        {
            list.Sort(static (left, right) =>
            {
                var orderComparison = left.Order.CompareTo(right.Order);
                if (orderComparison != 0)
                {
                    return orderComparison;
                }

                var pluginComparison = string.CompareOrdinal(left.PluginId, right.PluginId);
                return pluginComparison != 0 ? pluginComparison : string.CompareOrdinal(left.Id, right.Id);
            });
            result[userId] = list;
        }

        return result;
    }

    internal static bool IsAllowedPluginId(string? pluginId) =>
        PluginId.IsValid(pluginId) || string.Equals(pluginId, RegistrySet.CorePluginId, StringComparison.Ordinal);

    internal static bool IsValidLocalId([NotNullWhen(true)] string? id) =>
        id is not null && id.Length is > 0 and <= MaxLocalIdLength && LocalIdPattern().IsMatch(id);

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalIdPattern();
}
