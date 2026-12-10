using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Documents;
using NetPress.Media;
using NetPress.Settings;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Modules.Audit;

/// <summary>
/// 审计日志模块（35 P26）：订阅各子系统的 Action 钩子，把「谁在什么时候改了什么」写进 <c>audit_log</c>。
/// 日志的存储与查询（<c>IAuditLog</c>）在核心数据层，所以停用本模块只是不再记新记录，已有记录照样能看与导出。
/// </summary>
/// <remarks>
/// 对一次操作只记一行：内容的 <c>Saved</c> 记新建 / 修改，只改状态的那次交给 <c>StatusChanged</c> / <c>Published</c>；
/// 媒体由 <c>Media.Uploaded</c> / <c>Media.Deleted</c> 记，内容钩子里跳过 <c>media</c> 类型，免得上传一次记两行。
/// 装包与卸包没有钩子（阶段 6 缺），所以只记启用 / 停用与主题切换——它们由 <c>Shell.Activated</c> 与上次见过的描述比对得出。
/// </remarks>
public sealed class AuditPlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        services.AddScoped<AuditTrail>();
        services.AddSingleton<AuditSettingRedactionPolicy>();
        services.AddDocumentStore(context, AuditJsonContext.Default.AuditShellSnapshot);
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 内容：新建 / 修改 / 状态 / 发布 / 彻底删除 / 从修订恢复
        shell.Hooks.On(ContentHooks.Saved, AuditWriter.ContentSavedAsync, id: "content-saved");
        shell.Hooks.On(ContentHooks.StatusChanged, AuditWriter.ContentStatusAsync, id: "content-status");
        shell.Hooks.On(ContentHooks.Published, AuditWriter.ContentPublishedAsync, id: "content-published");
        shell.Hooks.On(ContentHooks.Deleted, AuditWriter.ContentDeletedAsync, id: "content-deleted");
        shell.Hooks.On(ContentHooks.Restored, AuditWriter.ContentRestoredAsync, id: "content-restored");

        // 术语
        shell.Hooks.On(TermHooks.Saved, AuditWriter.TermSavedAsync, id: "term-saved");
        shell.Hooks.On(TermHooks.Deleted, AuditWriter.TermDeletedAsync, id: "term-deleted");

        // 用户：资料、角色、删除、登录
        shell.Hooks.On(UserHooks.Saved, AuditWriter.UserSavedAsync, id: "user-saved");
        shell.Hooks.On(UserHooks.RolesChanged, AuditWriter.UserRolesAsync, id: "user-roles");
        shell.Hooks.On(UserHooks.Deleted, AuditWriter.UserDeletedAsync, id: "user-deleted");
        shell.Hooks.On(UserHooks.SignedIn, AuditWriter.SignedInAsync, id: "user-signed-in");

        // 媒体
        shell.Hooks.On(MediaHooks.Uploaded, AuditWriter.MediaUploadedAsync, id: "media-uploaded");
        shell.Hooks.On(MediaHooks.Deleted, AuditWriter.MediaDeletedAsync, id: "media-deleted");

        // 评论
        shell.Hooks.On(CommentHooks.Saved, AuditWriter.CommentSavedAsync, id: "comment-saved");
        shell.Hooks.On(CommentHooks.StatusChanged, AuditWriter.CommentStatusAsync, id: "comment-status");
        shell.Hooks.On(CommentHooks.Deleted, AuditWriter.CommentDeletedAsync, id: "comment-deleted");

        // 设置（整体订阅，任何键都记；密码类属性只记「已改动」）
        shell.Hooks.On(SettingsHooks.Changed, AuditWriter.SettingsChangedAsync, id: "settings-changed");

        // 插件启停与主题切换
        shell.Hooks.On(ShellHooks.Activated, AuditWriter.ShellActivatedAsync, id: "shell-activated");
    }
}
