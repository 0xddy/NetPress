using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using NetPress.Blocks;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>登记一个区块与一条区块样式的插件：区块定义接口的测试数据（属性按 event → showMap 的声明顺序）。</summary>
public sealed class AcmePlugin : Plugin
{
    /// <summary>这个插件登记的区块名。</summary>
    public const string EventCard = "acme/event-card";

    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Blocks.Add(EventCard, b => b
            .Title("活动卡片")
            .Category(BlockCategories.Widgets)
            .Icon("calendar")
            .Attribute(BlockAttributeDefinition.Ref("event", "content:event", "活动"))
            .Attribute(BlockAttributeDefinition.Boolean("showMap", "显示地图"))
            .Supports(new BlockSupports { Align = ["wide", "full"], BackgroundColor = true, Anchor = true })
            .Editor("admin/event-card.js", "admin/event-card.css"));
        shell.Registry<IBlockStyleRegistry>().AddStyle(EventCard, "wide", "宽卡");
    }
}

/// <summary>
/// <c>GET /api/v1/blocks</c>（38 第 2 周）：全部区块定义，编辑器按它生成 schema 与控件。要登录；
/// 响应带内容哈希的强 ETag，带 <c>If-None-Match</c> 回来是 304；区块样式并在定义的 <c>styles</c> 里。
/// </summary>
public sealed class BlocksApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Acme 插件在当前 Shell 里的版本（合成清单给的 1.0.0，不写死）。</summary>
    private static string AcmeVersion => TypePluginSource.Describe(typeof(AcmePlugin)).Version.ToNormalizedString();

    private static JsonSerializerOptions Canonical { get; } = new(JsonSerializerOptions.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public async Task 区块定义要登录才能读并按契约序列化()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        // 匿名读不到
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/blocks", cancellationToken: Ct)).StatusCode);

        // 登录的订阅者就能读（编辑器要的是 schema，不是内容权限）
        var response = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal("private, no-cache", response.Headers.CacheControl.ToString());

        var items = ApiClient.Json(response).GetProperty("items");
        var card = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == AcmePlugin.EventCard);

        // 字段一律出现、顺序固定；属性是按声明顺序的对象；没有缺省值的属性不写 default
        Assert.Equal(
            new[]
            {
                "name", "title", "description", "category", "icon", "keywords", "version", "attributes", "content", "supports",
                "parent", "providesContext", "usesContext", "render", "editor", "editorStyle", "style", "viewModule", "styles", "variations", "pluginId",
            },
            card.EnumerateObject().Select(static p => p.Name));
        Assert.Equal(["event", "showMap"], card.GetProperty("attributes").EnumerateObject().Select(static p => p.Name));

        var expected = $$"""
            {
              "name": "acme/event-card",
              "title": "活动卡片",
              "description": null,
              "category": "widgets",
              "icon": "calendar",
              "keywords": [],
              "version": 1,
              "attributes": {
                "event": {
                  "type": "ref",
                  "title": "活动",
                  "required": false,
                  "values": [],
                  "min": null,
                  "max": null,
                  "maxLength": null,
                  "pattern": null,
                  "items": null,
                  "to": "content:event"
                },
                "showMap": {
                  "type": "boolean",
                  "title": "显示地图",
                  "default": false,
                  "required": false,
                  "values": [],
                  "min": null,
                  "max": null,
                  "maxLength": null,
                  "pattern": null,
                  "items": null,
                  "to": null
                }
              },
              "content": { "kind": "none", "attribute": null, "allowed": [] },
              "supports": {
                "align": [ "wide", "full" ],
                "backgroundColor": true,
                "textColor": false,
                "padding": false,
                "margin": [],
                "anchor": true,
                "className": true
              },
              "parent": [],
              "providesContext": [],
              "usesContext": [],
              "render": "none",
              "editor": "/_plugins/netpress.tests.acme-plugin/{{AcmeVersion}}/admin/event-card.js",
              "editorStyle": "/_plugins/netpress.tests.acme-plugin/{{AcmeVersion}}/admin/event-card.css",
              "style": null,
              "viewModule": null,
              "styles": [ { "name": "wide", "label": "宽卡" } ],
              "variations": [],
              "pluginId": "netpress.tests.acme-plugin"
            }
            """;
        Assert.Equal(Compact(JsonDocument.Parse(expected).RootElement), Compact(card));

        // plain：代码区块的 text 是「纯文本的行内内容」（不清洗、输出时整段编码），编辑器据此按纯文本编辑；
        // 普通富文本不带这个字段（只有 true 时才序列化）
        var code = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == "core/code").GetProperty("attributes").GetProperty("text");
        Assert.Equal("richtext", code.GetProperty("type").GetString());
        Assert.True(code.GetProperty("plain").GetBoolean());
        var paragraph = items.EnumerateArray().Single(static i => i.GetProperty("name").GetString() == "core/paragraph").GetProperty("attributes").GetProperty("text");
        Assert.Equal("richtext", paragraph.GetProperty("type").GetString());
        Assert.False(paragraph.TryGetProperty("plain", out _));
    }

    [Fact]
    public async Task 带IfNoneMatch回来是304()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AcmePlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);

        var first = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        var etag = first.Headers.ETag.ToString();
        Assert.StartsWith("\"", etag, StringComparison.Ordinal);
        Assert.EndsWith("\"", etag, StringComparison.Ordinal);
        Assert.DoesNotContain("W/", etag, StringComparison.Ordinal);

        var again = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, ApiClient.Headers(("If-None-Match", etag)), Ct);
        Assert.Equal(StatusCodes.Status304NotModified, again.StatusCode);
        Assert.Equal(etag, again.Headers.ETag.ToString());
        Assert.Equal("", again.Body);

        // 换一个标签就重新给正文
        var stale = await ApiClient.GetAsync(site, "/api/v1/blocks", users.Subscriber, ApiClient.Headers(("If-None-Match", "\"nope\"")), Ct);
        Assert.Equal(StatusCodes.Status200OK, stale.StatusCode);
        Assert.Equal(first.Body, stale.Body);
    }

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element, Canonical);
}
