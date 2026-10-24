using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>安装服务本身的两条底线：开始写库之后不被请求取消打断；没装完就还是「未安装」。</summary>
public sealed partial class SetupTests
{
    [Fact]
    public async Task 安装开始写库之后请求取消也会装完()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin), typeof(SetupProbePlugin)], Ct);
        using var cts = new CancellationTokenSource();
        // 真宿主上出过这事：向导的 POST 在站点行写好之后被页面导航打断，留下有站点行没管理员的半装站点
        SetupProbePlugin.OnActivated = cts.Cancel;
        try
        {
            await using var scope = site.Site.CreateScope();
            var installer = scope.ServiceProvider.GetRequiredService<SiteInstaller>();
            var result = await installer.InstallAsync(Request(), cts.Token);

            Assert.True(cts.IsCancellationRequested);
            Assert.True(result.Outcome == SiteInstallOutcome.Installed, string.Join(" | ", result.Steps.Select(static s => $"{s.Key}:{(s.Ok ? "ok" : s.Error)}")) + " ; " + string.Join("；", result.Messages));
            Assert.Equal(["database", "migrate", "shell", "roles", "admin", "settings"], result.Steps.Select(static s => s.Key));
            // 站点已换成新 Shell：装完之后的判断要从新作用域拿服务（旧作用域的服务已随旧 Shell 回收）
            await using var after = site.Site.CreateScope();
            Assert.True(await after.ServiceProvider.GetRequiredService<SiteInstaller>().IsInstalledAsync(Ct));
            Assert.NotNull(await after.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync("zhou", Ct));
        }
        finally
        {
            SetupProbePlugin.OnActivated = null;
        }
    }

    [Fact]
    public async Task 管理员建不成就不算装好向导还开着()
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin), typeof(SetupProbePlugin)], Ct);
        SetupProbePlugin.VetoUsers = "今天不建人";
        try
        {
            await using var scope = site.Site.CreateScope();
            var installer = scope.ServiceProvider.GetRequiredService<SiteInstaller>();
            var result = await installer.InstallAsync(Request(), Ct);

            Assert.Equal(SiteInstallOutcome.Failed, result.Outcome);
            Assert.Contains("今天不建人", result.Messages);
            Assert.False(result.Steps.Single(static s => s.Key == "admin").Ok);
            // 站点行最后才写：管理员没建成就没有站点行，还是「未安装」，后台继续跳向导
            Assert.DoesNotContain(result.Steps, static s => s.Key == "settings");
            await using var after = site.Site.CreateScope();
            Assert.False(await after.ServiceProvider.GetRequiredService<SiteInstaller>().IsInstalledAsync(Ct));
            var redirected = await site.GetAsync(AdminPaths.Root, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status302Found, redirected.StatusCode);
            Assert.EndsWith(Path, redirected.Headers.Location.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            SetupProbePlugin.VetoUsers = null;
        }
    }

    private static SiteInstallRequest Request() => new()
    {
        Name = "山海笔记",
        Url = "https://shanhai.example.com",
        TimeZone = "Asia/Shanghai",
        AdminUserName = "zhou",
        AdminEmail = "zhou@shanhai.example.com",
        AdminPassword = "shanhai-pass-1",
    };
}
