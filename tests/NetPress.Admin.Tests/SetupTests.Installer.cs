using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Audit;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>安装服务本身的两条底线：开始写库之后不被请求取消打断；没装完就还是「未安装」。</summary>
public sealed partial class SetupTests
{
    [Theory]
    [InlineData("en-US", "Uncategorized")]
    [InlineData("zh-CN", "未分类")]
    public async Task 首次安装按站点语言建默认分类并保留作者改名(string locale, string expectedName)
    {
        await using var site = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        await using (var before = site.Site.CreateScope())
        {
            var terms = before.ServiceProvider.GetRequiredService<ITermStore>();
            Assert.Null(await terms.DefaultAsync("category", Ct));
            Assert.Empty((await terms.QueryAsync(TermQuery.For("category"), Ct)).Items);
            var installer = before.ServiceProvider.GetRequiredService<SiteInstaller>();
            Assert.Equal(SiteInstallOutcome.Installed, (await installer.InstallAsync(Request() with { Locale = locale }, Ct)).Outcome);
        }

        long categoryId;
        const string renamed = "Editorial desk";
        await using (var installed = site.Site.CreateScope())
        {
            var terms = installed.ServiceProvider.GetRequiredService<ITermStore>();
            var category = Assert.Single((await terms.QueryAsync(TermQuery.For("category"), Ct)).Items);
            Assert.Equal(expectedName, category.Name);
            Assert.Equal(PostsPlugin.UncategorizedSlug, category.Slug);
            categoryId = category.Id;
            var contents = installed.ServiceProvider.GetRequiredService<IContentStore>();
            var post = (await contents.SaveAsync(new ContentDraft("post") { Title = "First dispatch", Status = ContentStatus.Published }, Ct)).Content!;
            Assert.Equal([categoryId], post.Terms["category"]);
            Assert.Equal(renamed, (await terms.SaveAsync(category.ToDraft() with { Name = renamed }, Ct)).Term!.Name);
        }

        Assert.True((await site.Site.ReloadAsync([typeof(PostsPlugin)], Ct)).Succeeded);
        await using var restarted = site.Site.CreateScope();
        var defaults = restarted.ServiceProvider.GetRequiredService<ITermStore>();
        Assert.Equal(categoryId, Assert.Single((await defaults.QueryAsync(TermQuery.For("category"), Ct)).Items).Id);
        Assert.Equal(renamed, (await defaults.DefaultAsync("category", Ct))!.Name);
    }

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

        // —— 步骤：并发安装互斥序列化，只成功一次且不产生重复管理员 ——
        await using var racing = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin)], Ct);
        var first = Task.Run(async () =>
        {
            await using var s = racing.Site.CreateScope();
            return await s.ServiceProvider.GetRequiredService<SiteInstaller>().InstallAsync(Request(), Ct);
        }, Ct);
        var second = Task.Run(async () =>
        {
            await using var s = racing.Site.CreateScope();
            return await s.ServiceProvider.GetRequiredService<SiteInstaller>().InstallAsync(Request() with { AdminUserName = "other", AdminEmail = "other@shanhai.example.com" }, Ct);
        }, Ct);
        var results = await Task.WhenAll(first, second);
        Assert.Single(results, static r => r.Outcome == SiteInstallOutcome.Installed);
        Assert.Single(results, static r => r.Outcome == SiteInstallOutcome.AlreadyInstalled);
        await using var settled = racing.Site.CreateScope();
        var allUsers = await settled.ServiceProvider.GetRequiredService<IUserDirectory>().QueryAsync(new UserQuery { PageSize = 10 }, Ct);
        Assert.Equal(1, allUsers.Total);

        // —— 步骤：站点行写入失败时回滚管理员、默认设置且不留孤立审计；成功路径中保存后钩子能从独立作用域读到已提交站点行 ——
        await using var rollbackSite = await AdminSite.CreateUninstalledAsync([typeof(PostsPlugin), typeof(AuditPlugin), typeof(SetupProbePlugin)], Ct);
        var userHookSawInstalled = false;
        var settingHookSawInstalled = false;
        var userHookCalls = 0;
        var settingHookCalls = 0;
        SetupProbePlugin.OnUserSaved = async (services, token) =>
        {
            userHookCalls++;
            await using var read = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            userHookSawInstalled = await read.ServiceProvider.GetRequiredService<SiteInstaller>().IsInstalledAsync(token);
        };
        SetupProbePlugin.OnMediaSettingChanged = async (services, token) =>
        {
            settingHookCalls++;
            await using var read = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            settingHookSawInstalled = await read.ServiceProvider.GetRequiredService<SiteInstaller>().IsInstalledAsync(token);
        };
        try
        {
            await using (var triggerScope = rollbackSite.Site.CreateScope())
            {
                var db = triggerScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                await db.Database.ExecuteSqlRawAsync(
                    "CREATE TRIGGER np_test_fail_sites BEFORE INSERT ON sites BEGIN SELECT RAISE(ABORT, 'simulated-site-write-failure'); END;",
                    Ct);
                var failed = await triggerScope.ServiceProvider.GetRequiredService<SiteInstaller>().InstallAsync(Request(), Ct);
                Assert.Equal(SiteInstallOutcome.Failed, failed.Outcome);
                Assert.False(failed.Steps.Single(static s => s.Key == "settings").Ok);
            }

            Assert.Equal(0, userHookCalls);
            Assert.Equal(0, settingHookCalls);
            await using (var verifyRollback = rollbackSite.Site.CreateScope())
            {
                Assert.False(await verifyRollback.ServiceProvider.GetRequiredService<SiteInstaller>().IsInstalledAsync(Ct));
                Assert.Null(await verifyRollback.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync("zhou", Ct));
                Assert.Null(await verifyRollback.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(MediaSettings.Key, Ct));
                var audits = await verifyRollback.ServiceProvider.GetRequiredService<IAuditLog>().QueryAsync(new AuditQuery { PageSize = 20 }, Ct);
                Assert.DoesNotContain(audits.Items, static item => item.ObjectType is AuditObjectTypes.User or AuditObjectTypes.Settings);

                var db = verifyRollback.ServiceProvider.GetRequiredService<NetPressDbContext>();
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER np_test_fail_sites;", Ct);
            }

            await using (var retryScope = rollbackSite.Site.CreateScope())
            {
                var installed = await retryScope.ServiceProvider.GetRequiredService<SiteInstaller>().InstallAsync(Request(), Ct);
                Assert.Equal(SiteInstallOutcome.Installed, installed.Outcome);
            }

            Assert.Equal(1, userHookCalls);
            Assert.Equal(1, settingHookCalls);
            Assert.True(userHookSawInstalled);
            Assert.True(settingHookSawInstalled);

            await using var verifyCommitted = rollbackSite.Site.CreateScope();
            Assert.True(await verifyCommitted.ServiceProvider.GetRequiredService<SiteInstaller>().IsInstalledAsync(Ct));
            var committedAudits = await verifyCommitted.ServiceProvider.GetRequiredService<IAuditLog>().QueryAsync(new AuditQuery { PageSize = 20 }, Ct);
            Assert.Contains(committedAudits.Items, static item => item.ObjectType == AuditObjectTypes.User);
            Assert.Contains(committedAudits.Items, static item => item.ObjectType == AuditObjectTypes.Settings && item.ObjectId == MediaSettings.Key);
        }
        finally
        {
            SetupProbePlugin.OnUserSaved = null;
            SetupProbePlugin.OnMediaSettingChanged = null;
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
