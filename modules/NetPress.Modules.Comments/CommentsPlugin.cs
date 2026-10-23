using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Comments;
using NetPress.Users;

namespace NetPress.Modules.Comments;

/// <summary>
/// 评论模块：评论的存储、审核能力（<c>comments:moderate</c>）与钩子在核心内容子系统里（表由核心迁移管理，见 17）；本模块是启停开关与扩展点的落脚处——
/// 评论表单与端点随 REST API 加入，反垃圾、通知等在这里挂 <c>Comment.InitialStatus</c> / <c>Comment.Saving</c>；后台的「评论」菜单项与待审角标由这里登记。
/// </summary>
public sealed class CommentsPlugin : Plugin
{
    /// <summary>后台评论页的地址。</summary>
    public const string AdminPath = "/admin/comments";

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 侧栏「内容」组的「评论」：只给能审核的人；角标是待审数（Admin.Menu 钩子在组装后挂上）
        shell.Admin.Menu.Add(AdminMenuIds.Comments, "评论", AdminPath, icon: "comments", group: AdminMenuGroups.Content, order: 600, capability: Capabilities.CommentsModerate);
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
