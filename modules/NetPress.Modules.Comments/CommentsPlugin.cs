using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin;
using NetPress.Comments;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Modules.Comments;

/// <summary>
/// 评论模块：评论的存储、审核能力（<c>comments:moderate</c>）与钩子在核心内容子系统里（表由核心迁移管理，见 17）；本模块是启停开关与扩展点的落脚处——
/// 评论表单与端点随 REST API 加入，反垃圾、通知等在这里挂 <c>Comment.Normalize</c> / <c>Comment.Saving</c>；后台的「评论」菜单项与待审角标由这里登记。
/// 「讨论」设置里的分类与嵌套规则（<see cref="CommentModeration"/>）也在这里挂上。
/// </summary>
/// <remarks>
/// 嵌套层数由 <c>Comment.Saving</c> 否决太深的回复；初始状态（能审核的人与内容作者本人直接通过、禁止使用的评论关键字 → 回收站、必须人工批准 / 审核关键词 / 链接数 → 待审、
/// 先前须有评论通过 → 通过或待审）由 <c>Comment.Normalize</c> 里的 <see cref="CommentModeration.StatusForAsync"/> 填进草稿——
/// 只管新评论，且调用方（后台回复、REST 指定了状态的）没给状态时；之后核心照旧过 <c>Comment.InitialStatus</c>，反垃圾插件仍可改成 spam。
/// </remarks>
public sealed class CommentsPlugin : Plugin
{
    /// <summary>后台评论页的地址。</summary>
    public const string AdminPath = "/admin/comments";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddScoped<CommentModeration>();
        services.AddSingleton<CommentThrottle>();
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 「讨论」设置的分类规则：新评论且调用方没指定状态时，由规则定初始状态
        shell.Hooks.FilterAsync(CommentHooks.Normalize, static async (draft, args, context) =>
        {
            if (args.Before is not null || draft.Status is not null)
            {
                return draft;
            }

            var moderation = context.Services.GetRequiredService<CommentModeration>();
            return draft with { Status = await moderation.StatusForAsync(draft, args.Content, context.CancellationToken) };
        }, id: "moderation");

        // 前置准入（节流与嵌套深度）：在 Normalize 与外部反垃圾调用之前拦截超频与超深回复。
        shell.Hooks.On(CommentHooks.Submitting, static async (submitting, context) =>
        {
            if (!submitting.Draft.Imported
                && (submitting.Draft.UserId is not null || !string.IsNullOrWhiteSpace(submitting.Draft.IpAddress))
                && !await context.Services.GetRequiredService<ICapabilityChecker>().HasAsync(
                    context.Services.GetRequiredService<ICurrentUser>().Principal, Capabilities.CommentsModerate, context.CancellationToken))
            {
                var throttle = context.Services.GetRequiredService<CommentThrottle>();
                if (!throttle.TryAcquire(submitting.Draft.UserId, submitting.Draft.IpAddress))
                {
                    var translator = context.Services.GetRequiredService<IStringLocalizer>();
                    submitting.Veto(translator[I18n.Mark("CommentsPlugin.TooManyComments")].Value);
                    return;
                }
            }

            if (submitting.Draft.ParentId is null)
            {
                return;
            }

            var moderation = context.Services.GetRequiredService<CommentModeration>();
            var depth = CommentRules.ThreadDepth(await moderation.SettingsAsync(context.CancellationToken));
            if (await moderation.DepthOfAsync(submitting.Draft.ParentId, context.CancellationToken) > depth)
            {
                var translator = context.Services.GetRequiredService<IStringLocalizer>();
                submitting.Veto(translator["CommentsPlugin.ReplyNestedTooDeep"].Value);
            }
        }, id: "admission");

        // 兜底嵌套层数：若 Normalize 阶段有插件修改了 ParentId，保存前仍复验深度。
        shell.Hooks.On(CommentHooks.Saving, static async (saving, context) =>
        {
            if (saving.Before is not null || saving.IsVetoed || saving.Draft.ParentId is null)
            {
                return;
            }

            var moderation = context.Services.GetRequiredService<CommentModeration>();
            var depth = CommentRules.ThreadDepth(await moderation.SettingsAsync(context.CancellationToken));
            if (await moderation.DepthOfAsync(saving.Draft.ParentId, context.CancellationToken) > depth)
            {
                var translator = context.Services.GetRequiredService<IStringLocalizer>();
                saving.Veto(translator["CommentsPlugin.ReplyNestedTooDeep"].Value);
            }
        }, id: "thread-depth");

        // 侧栏「内容」组的「评论」：只给能审核的人；角标是待审数（Admin.Menu 钩子在组装后挂上）
        shell.Admin.Menu.Add(AdminMenuIds.Comments, I18n.Mark("Rows.Comment"), AdminPath, icon: "comments", group: AdminMenuGroups.Content, order: 600, capability: Capabilities.CommentsModerate);
        shell.Hooks.FilterAsync(AdminHooks.Menu, static async (menu, args, context) =>
        {
            if (!args.Capabilities.Contains(Capabilities.CommentsModerate) || AdminMenuEntry.Find(menu, AdminMenuIds.Comments) is not { } entry)
            {
                return menu;
            }

            var comments = context.Services.GetRequiredService<ICommentStore>();
            var pending = await comments.QueryAsync(new CommentQuery { Statuses = [CommentStatus.Pending], PageSize = 1 }, context.CancellationToken);
            if (pending.Total > 0)
            {
                entry.Badge = pending.Total;
                entry.BadgeTone = AdminBadgeTone.Alert;
            }

            return menu;
        }, id: "pending-badge");
    }
}

internal sealed class CommentThrottle(TimeProvider clock)
{
    private const int Limit = 10;
    private const long WindowSeconds = 60;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (long Window, int Count)> _buckets = new(StringComparer.Ordinal);

    public bool TryAcquire(long? userId, string? ipAddress)
    {
        var key = userId is { } id
            ? "u:" + id.ToString(global::System.Globalization.CultureInfo.InvariantCulture)
            : "ip:" + NormalizeIp(ipAddress!);
        var window = clock.GetUtcNow().ToUnixTimeSeconds() / WindowSeconds;
        lock (_gate)
        {
            if (_buckets.Count > 4096)
            {
                foreach (var entry in _buckets.Where(entry => entry.Value.Window < window).Select(static entry => entry.Key).ToArray())
                {
                    _buckets.Remove(entry);
                }
            }

            if (_buckets.TryGetValue(key, out var existing) && existing.Window == window)
            {
                if (existing.Count >= Limit)
                {
                    return false;
                }

                _buckets[key] = (window, existing.Count + 1);
                return true;
            }

            _buckets[key] = (window, 1);
            return true;
        }
    }

    private static string NormalizeIp(string raw)
    {
        var trimmed = raw.Trim();
        if (!global::System.Net.IPAddress.TryParse(trimmed, out var ip))
        {
            return trimmed;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return ip.ToString();
    }
}
