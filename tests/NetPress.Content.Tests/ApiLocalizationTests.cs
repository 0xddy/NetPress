using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Localization;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>同一个真实站点切换语言，错误协议不随译文变化。</summary>
public sealed class ApiLocalizationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 中英错误保持状态码与语义码并保留参数及原因扩展()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(VetoPlugin), typeof(ApiPlugin), new TypePluginSource.Entry(typeof(ApiLocalizationPlugin), Origin: PluginOrigin.Development)], cancellationToken: Ct);
        var pluginId = site.Services.GetRequiredService<IContentTypeRegistry>().Find("localized")!.PluginId;
        Directory.CreateDirectory(site.LanguagesDirectory!);
        // 第三方域与核心同名的键也独立，不能回落到核心的「文章 / Posts」。
        await File.WriteAllTextAsync(Path.Combine(site.LanguagesDirectory!, $"{pluginId}-zh-CN.po"),
            """
            msgid "Linkoptions.Posts"
            msgstr "插件文章"
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(site.LanguagesDirectory!, $"{pluginId}-en-US.po"),
            """
            msgid "Linkoptions.Posts"
            msgstr "Plugin posts"
            """, Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var details = new List<string>();
        var scopeDetails = new List<string>();
        foreach (var locale in new[] { "zh-CN", "en-US" })
        {
            var store = site.Services.GetRequiredService<SiteStore>();
            var current = (await store.LoadAsync(Ct))!;
            await store.SaveAsync(current.Name, current.PrimaryUrl, locale, current.TimeZone, current.Description, Ct);
            site.Services.GetRequiredService<SiteSnapshotProvider>().Refresh();

            // 同一端点、同一无效时区：占位值和字段错误扩展同时保留。
            var response = await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/site", new { timeZone = "Api/UnknownZone" }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
            var problem = ApiClient.Json(response);
            Assert.Equal(400, problem.GetProperty("status").GetInt32());
            Assert.Equal("Site.TimeZoneDoesNotExist", problem.GetProperty("code").GetString());
            Assert.Equal("timeZone", Assert.Single(problem.GetProperty("errors").EnumerateArray()).GetString());
            var detail = problem.GetProperty("detail").GetString()!;
            Assert.Contains("Api/UnknownZone", detail, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", detail, StringComparison.Ordinal);
            if (locale == "en-US")
            {
                Assert.StartsWith("Time zone", detail, StringComparison.Ordinal);
            }
            details.Add(detail);

            var invalidScope = await ApiClient.SendAsync(site, "POST", "/api/v1/oauth/applications",
                new { name = "localization", redirectUris = new[] { "https://example.com/callback" }, scopes = (string[]?)null }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status400BadRequest, invalidScope.StatusCode);
            var scopeProblem = ApiClient.Json(invalidScope);
            Assert.Equal("OAuth.ScopesMustBeArray", scopeProblem.GetProperty("code").GetString());
            scopeDetails.Add(scopeProblem.GetProperty("detail").GetString()!);

            // 插件否决的外部原文与 errors 列表保持既有形状。
            var rejected = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "禁" }, users.Author, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status422UnprocessableEntity, rejected.StatusCode);
            var rejection = ApiClient.Json(rejected);
            Assert.Equal("Errors.Rejected", rejection.GetProperty("code").GetString());
            Assert.Equal("标题含敏感词", rejection.GetProperty("detail").GetString());
            Assert.Equal("标题含敏感词", Assert.Single(rejection.GetProperty("errors").EnumerateArray()).GetString());

            // 归属模块的注册键变成展示文本；真实类型名始终不变。
            var types = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/types", users.Admin, cancellationToken: Ct));
            var post = Assert.Single(types.GetProperty("types").EnumerateArray(), item => item.GetProperty("name").GetString() == "localized");
            Assert.Equal(locale == "zh-CN" ? "插件文章" : "Plugin posts", post.GetProperty("label").GetString());
            var custom = Assert.Single(types.GetProperty("types").EnumerateArray(), item => item.GetProperty("name").GetString() == "event");
            Assert.Equal("活动", custom.GetProperty("label").GetString());
        }

        Assert.NotEqual(details[0], details[1]);
        Assert.NotEqual(scopeDetails[0], scopeDetails[1]);
    }
}

/// <summary>明确用语义键声明类型，避免测试依赖其他模块的迁移编译顺序。</summary>
public sealed class ApiLocalizationPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("localized", type => type.Label(I18n.Mark("Linkoptions.Posts")));
    }
}
