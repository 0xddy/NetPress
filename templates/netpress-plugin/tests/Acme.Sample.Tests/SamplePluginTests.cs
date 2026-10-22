using NetPress.Testing;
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
}
