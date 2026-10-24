using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Testing;
using NetPress.Users;
using Xunit;

namespace Acme.Sample.Tests;

/// <summary>插件的冒烟测试：起一个完整站点，断言插件已装进 Shell、首页能渲染。</summary>
public sealed class SamplePluginTests
{
    /// <summary>xunit v3 给每个测试的取消令牌（超时与 Ctrl+C 时会取消）。</summary>
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 插件装进站点且首页能渲染()
    {
        await using var fixture = new ShellFixture();

        // TestSiteOptions 全部缺省：临时目录里的 SQLite 空库（释放时删除）、不加载主题（页面由核心兜底模板渲染）
        await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(SamplePlugin)], cancellationToken: Ct);

        // 插件已装进当前 Shell：Configure 里注册的钩子此时已冻结进钩子表
        Assert.Contains(site.Shell.Plugins, static plugin => plugin.Instance is SamplePlugin);

        // 首页：一个请求送进 Shell 管线，应为 200
        var response = await site.SendAsync("/", Ct);
        Assert.Equal(200, response.StatusCode);
    }

    [Fact]
    public async Task 提示框区块已登记()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(SamplePlugin)], cancellationToken: Ct);

        // 注册表是 Shell 级的单例，冻结后只读
        var definition = site.Services.GetRequiredService<IBlockRegistry>().Find(SamplePlugin.Callout);
        Assert.NotNull(definition);
        Assert.Equal("提示框", definition.Title);
        Assert.Equal(BlockCategories.Design, definition.Category);
        Assert.Equal(["text", "tone"], definition.Attributes.Select(static a => a.Name));
        Assert.Equal(["wide", "full"], definition.Supports.Align);

        // 登记时写的是相对插件 wwwroot 的路径；接口里出去才变成站内地址（见下一个测试）
        Assert.Equal("admin/callout.js", definition.Editor);
        Assert.Equal("admin/callout.css", definition.EditorStyle);
        Assert.Equal("callout.css", definition.Style);
    }

    [Fact]
    public async Task 渲染提示框得到编码后的文字与样式类()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(SamplePlugin)], cancellationToken: Ct);

        // 存储格式就是 JSON 区块树；这里只放一块。align 是 supports 的宽度对齐，class 由核心包上
        var tree = BlockTree.Parse($$"""
            { "v": 1, "blocks": [ { "id": "b1", "type": "{{SamplePlugin.Callout}}", "attrs": { "text": "小心 <script>", "tone": "warning", "align": "wide" } } ] }
            """);

        var html = await site.Services.GetRequiredService<IBlockRenderer>().RenderAsync(tree, cancellationToken: Ct);

        // 区块输出是主题样式的契约，所以逐字节核对
        Assert.Equal(
            "<div class=\"acme-callout acme-callout--warning alignwide\">小心 &lt;script&gt;</div>\n",
            html.Value);
    }

    [Fact]
    public async Task 区块接口里带着编辑模块的地址()
    {
        await using var fixture = new ShellFixture();
        await using var site = await fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(SamplePlugin)], cancellationToken: Ct);

        // GET /api/v1/blocks 要登录（编辑器要的是 schema，不是内容权限），所以先建个用户
        var saved = await site.Users.SaveAsync(new UserDraft { UserName = "editor", Email = "editor@example.com", Roles = [CoreRoles.Editor] }, "secret-pass-1", Ct);
        Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        var user = NetPressClaims.ForUser(saved.User!.Id, "editor");

        var response = await site.SendAsync(new TestRequest("/api/v1/blocks") { User = user }, Ct);
        Assert.Equal(200, response.StatusCode);

        var callout = JsonDocument.Parse(response.Body).RootElement
            .GetProperty("items").EnumerateArray()
            .Single(static item => item.GetProperty("name").GetString() == SamplePlugin.Callout);

        // 插件写的相对路径在接口里变成 /_plugins/{插件 id}/{版本}/…（版本由项目文件的 <Version> 同步进清单）
        var plugin = site.Shell.Plugins.Single(static p => p.Instance is SamplePlugin).Context;
        Assert.Equal("acme.sample", plugin.Id);
        Assert.Equal($"/_plugins/acme.sample/{plugin.Version.ToNormalizedString()}/admin/callout.js", callout.GetProperty("editor").GetString());
        Assert.Equal("acme.sample", callout.GetProperty("pluginId").GetString());
    }
}
