using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Admin;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;

namespace NetPress.Contents.Tests;

/// <summary>声明式设置页的 REST（35 P23 / 附录 C）：<c>GET / PUT /api/v1/settings/{key}</c>。</summary>
public sealed class SettingsApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 设置字段支持JSON属性名_内容字段仍要求小写()
    {
        var page = new AdminSettingsBuilder("acme.settings", "acme")
            .Fields(static fields => fields.Boolean("openGraph", "Open Graph"))
            .Build();
        Assert.Equal("openGraph", Assert.Single(page.Fields).Name);
        Assert.Throws<ArgumentException>(() => new AdminSettingsBuilder("acme.settings", "acme").Fields(static fields => fields.Text("bad.name", "错误")));
        var types = new ContentTypeRegistry(NullLogger<ContentTypeRegistry>.Instance);
        Assert.Throws<ArgumentException>(() => types.Add("post", static type => type.Fields(static fields => fields.Boolean("openGraph", "Open Graph"))));
    }

    [Fact]
    public async Task 读声明与缺省值_保存后按类型校验并保留没声明的属性()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(ApiPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var described = ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/settings/netpress.seo", users.Admin, cancellationToken: Ct));
        Assert.Equal("搜索引擎", described.GetProperty("title").GetString());
        Assert.Contains(described.GetProperty("fields").EnumerateArray(), static f => f.GetProperty("name").GetString() == "twitterSite" && f.GetProperty("type").GetString() == "text");
        Assert.True(described.GetProperty("values").GetProperty("openGraph").GetBoolean());

        // 模块自己存过的属性要保留
        await using (var scope = site.CreateScope())
        {
            using var document = JsonDocument.Parse("{\"extra\":\"keep\"}");
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync(SeoSettings.Key, document.RootElement.Clone(), null, Ct);
        }

        var saved = await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/netpress.seo", new { twitterSite = "@netpress", openGraph = false, noIndexPaged = true }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        var values = ApiClient.Json(saved).GetProperty("values");
        Assert.Equal("@netpress", values.GetProperty("twitterSite").GetString());
        Assert.False(values.GetProperty("openGraph").GetBoolean());
        Assert.Equal("keep", values.GetProperty("extra").GetString());

        await using (var scope = site.CreateScope())
        {
            var stored = await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(SeoSettings.Key, Ct);
            var settings = stored!.Value.Deserialize<SeoSettings>(JsonSerializerOptions.Web);
            Assert.NotNull(settings);
            Assert.Equal("@netpress", settings.TwitterSite);
            Assert.True(settings.NoIndexPaged);
        }

        // 类型不对 422；没权限 403；匿名 401；不存在 404
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/netpress.seo", new { openGraph = "也许" }, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/settings/netpress.seo", users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/settings/netpress.seo", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, "/api/v1/settings/nope", users.Admin, cancellationToken: Ct)).StatusCode);
    }
}
