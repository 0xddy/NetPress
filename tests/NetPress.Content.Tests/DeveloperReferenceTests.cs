using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Posts;
using NetPress.Theming.Liquid;

namespace NetPress.Contents.Tests;

/// <summary>
/// 开发者参考（42 第 1 周）：Liquid 参考表里的每个过滤器、标签都真的登记在主题运行时里，视图类型齐全；
/// <c>GET /api/v1/admin/diagnostics/hook-catalog</c> 给出全部钩子与订阅数，只有能看诊断的人能取。
/// </summary>
public sealed class DeveloperReferenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Liquid参考表与登记一致且钩子目录端点给出订阅数()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // —— 步骤：Liquid 参考表 ——
        var runtime = site.Shell.Services.GetRequiredService<ThemeRuntime>();
        var tags = runtime.Options.Parser.RegisteredTags;
        Assert.Empty(LiquidReference.Tags.Where(t => !tags.ContainsKey(t.Name)).Select(static t => t.Name));
        var filters = runtime.Options.TemplateOptions.Filters;
        Assert.Empty(LiquidReference.Filters.Where(f => !filters.TryGetValue(f.Name, out _)).Select(static f => f.Name));
        Assert.Equal(LiquidReference.Filters.Count, LiquidReference.Filters.Select(static f => f.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(typeof(Theming.Views.DateArchiveView), LiquidReference.ViewTypes);
        Assert.All(LiquidReference.Variables.Where(static v => v.View is not null), v => Assert.Contains(v.View!, LiquidReference.ViewTypes));

        // —— 步骤：钩子目录端点 ——
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/hook-catalog", users.Editor, cancellationToken: Ct)).StatusCode);
        var catalog = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/diagnostics/hook-catalog", users.Admin, cancellationToken: Ct));
        var entries = catalog.EnumerateArray().ToList();
        Assert.True(entries.Count >= 60);
        var saved = entries.Single(static e => e.GetProperty("name").GetString() == "content.saved");
        Assert.Equal(("Action", true, "ContentHooks.Saved", "save_post"), (saved.GetProperty("kind").GetString(), saved.GetProperty("keyed").GetBoolean(), saved.GetProperty("field").GetString(), saved.GetProperty("wordPress")[0].GetString()));
        Assert.True(saved.GetProperty("handlers").GetInt32() >= 1);   // 记录器插件订阅了它
        Assert.Contains(entries, static e => e.GetProperty("handlers").GetInt32() == 0);   // 没人订阅的也在目录里
    }
}
