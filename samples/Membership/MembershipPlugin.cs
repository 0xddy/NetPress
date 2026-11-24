using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Samples.Membership;

/// <summary>以独立的私有内容类型和只读角色演示会员阅读，不改变公开文章的可见性。</summary>
public sealed class MembershipPlugin : Plugin
{
    /// <summary>会员内容类型。</summary>
    public const string ContentType = "member-article";

    /// <summary>只读会员角色。</summary>
    public const string MemberRole = "sample-member";

    /// <summary>读取会员内容的能力。</summary>
    public const string ReadCapability = "content:member-article:read_private";

    /// <summary>会员阅读入口，后接内容的 slug。</summary>
    public const string ReadingPath = "/api/netpress.samples.membership/v1/articles";

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.ContentTypes.Add(ContentType, static type => type.Label("会员文章")
            .Internal().Supports(ContentFeature.Title | ContentFeature.Body | ContentFeature.Excerpt | ContentFeature.Author | ContentFeature.Revisions)
            .Capabilities(authors: [], contributors: []).Admin(order: 40));

        // 保持非公开状态：停用插件后也不能被公开查询当成已发布文章输出。
        shell.Hooks.On(ContentHooks.Saving.For(ContentType), static (saving, _) =>
        {
            if (saving.Draft.Status is not (ContentStatus.Draft or ContentStatus.Pending or ContentStatus.Private or ContentStatus.Trashed))
            {
                saving.Veto("会员文章只能保存为草稿、待审核、私有或回收站；供会员阅读时请选择私有。");
            }

            return ValueTask.CompletedTask;
        }, id: "private-status-only");

        // 即便曾是作者，取消会员能力后也不能通过核心单条内容 API 继续读取。
        shell.Hooks.Filter(AuthHooks.RequiredCapabilities, static (required, args) =>
            args.ContentType == ContentType && args.Operation == ContentOperation.Read
                ? [.. required, ReadCapability] : required, id: "member-read");

        shell.Api.Map("v1", static api => api.MapGet("/articles/{slug}", ReadAsync));
    }

    /// <inheritdoc />
    public override async Task OnActivatedAsync(PluginLifecycleContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var roles = context.Services.GetRequiredService<IRoleDirectory>();
        if (await roles.FindAsync(MemberRole, context.CancellationToken) is null)
        {
            _ = await roles.CreateAsync(MemberRole, "示例会员", [ReadCapability], context.CancellationToken);
        }

        if (context.IsFirstActivation)
        {
            // 已有角色由管理员维护；重新启用不会恢复管理员主动撤销的能力。
            var capabilities = context.Services.GetRequiredService<ICapabilityRegistry>().ForContentType(ContentType);
            _ = await roles.GrantAsync(CoreRoles.Editor, capabilities, context.CancellationToken);
        }
    }

    private static async Task<IResult> ReadAsync(HttpContext http, string slug)
    {
        http.Response.Headers.CacheControl = "private, no-store";
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return Results.StatusCode(StatusCodes.Status401Unauthorized);
        }

        var services = http.RequestServices;
        var cancellationToken = http.RequestAborted;
        if (!await services.GetRequiredService<ICapabilityChecker>().HasAsync(http.User, ReadCapability, cancellationToken))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        var content = await services.GetRequiredService<IContentStore>().FindAsync(ContentType, slug, cancellationToken);
        if (content is null || content.Status != ContentStatus.Private
            || !await services.GetRequiredService<IContentAuthorizer>().CanAsync(http.User, ContentOperation.Read, content, cancellationToken))
        {
            return Results.NotFound();
        }

        var passwords = services.GetRequiredService<IContentPasswordGate>();
        var body = passwords.IsLocked(content) ? passwords.PasswordForm(content)
            : await services.GetRequiredService<IBlockRenderer>().RenderAsync(content.Body,
                new BlockRenderOptions { Context = new Dictionary<string, object?>(StringComparer.Ordinal) { ["contentId"] = content.Id, ["contentType"] = ContentType } }, cancellationToken);
        var title = HtmlEncoder.Default.Encode(content.Title);
        return Results.Content($"<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>{title}</title></head><body><article><h1>{title}</h1>{body.Value}</article></body></html>", "text/html; charset=utf-8");
    }
}
