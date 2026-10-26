using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Shells;

/// <summary>
/// 主题的 <c>requires.*</c>：父主题缺失与成环、宿主版本、必需插件（已启用、装着就一并启用并取最高满足版本、没装、版本不符、子主题优先）；
/// 切主题时没满足不切（Unmet）、装着的必需插件随主题启用（调用方不能启用插件时算没满足）、找不到先同步一次；当前主题链要的插件不能停用（单个与批量）。
/// </summary>
public sealed class ThemeRequirementTests
{
    private static readonly string Alpha = TestPlugin.IdOf<AlphaPlugin>();
    private static readonly string Beta = TestPlugin.IdOf<BetaPlugin>();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 父主题缺失与成环都记问题且不死循环()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var themes = new FakeThemes()
            .Add("orphan", parent: "gone")
            .Add("loop-a", parent: "loop-b")
            .Add("loop-b", parent: "loop-a");

        var orphan = ThemeRequirementResolver.Resolve(site.Shell.Descriptor, "orphan", themes, site.Catalog);
        var problem = Assert.Single(orphan.Missing);
        Assert.Equal("parent-missing", problem.Code);
        Assert.Equal("gone", problem.Subject);
        Assert.Contains("未能找到父主题", problem.Message, StringComparison.Ordinal);
        Assert.Equal(["orphan"], orphan.Chain);

        var loop = ThemeRequirementResolver.Resolve(site.Shell.Descriptor, "loop-a", themes, site.Catalog);
        Assert.Equal("parent-cycle", Assert.Single(loop.Missing).Code);
        Assert.Equal(["loop-a", "loop-b"], loop.Chain);

        var none = ThemeRequirementResolver.Resolve(site.Shell.Descriptor, "nope", themes, site.Catalog);
        Assert.Equal("theme-missing", Assert.Single(none.Missing).Code);
    }

    [Fact]
    public async Task 宿主版本不满足时链上每个主题都核对()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var themes = new FakeThemes()
            .Add("base", netpress: ">=99.0.0")
            .Add("child", parent: "base")
            .Add("plain");

        var child = ThemeRequirementResolver.Resolve(site.Shell.Descriptor, "child", themes, site.Catalog);
        var problem = Assert.Single(child.Missing);
        Assert.Equal("host-version", problem.Code);
        Assert.Equal("base", problem.ThemeId);
        Assert.Equal(">=99.0.0", problem.Constraint);
        Assert.Contains("此主题需要 NetPress >=99.0.0", problem.Message, StringComparison.Ordinal);
        Assert.False(child.Satisfied);

        var plain = ThemeRequirementResolver.Resolve(site.Shell.Descriptor, "plain", themes, site.Catalog);
        Assert.True(plain.Satisfied);
        Assert.Empty(plain.AutoEnabled);
        Assert.Equal("plain", plain.Next.Theme);
        Assert.Equal(site.Shell.Descriptor.Version + 1, plain.Next.Version);
        Assert.Equal(site.Shell.Descriptor.Plugins, plain.Next.Plugins);
    }

    [Fact]
    public async Task 必需插件已启用的不动装着的取最高满足版本没装或版本不符算没满足()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture, BetaAt("1.0.0"), BetaAt("1.4.0"), BetaAt("2.0.0"));
        var themes = new FakeThemes()
            .Add("enabled", plugins: Requires((Alpha, "*")))
            .Add("installed", plugins: Requires((Beta, "^1.0.0")))
            .Add("missing", plugins: Requires(("acme.nope", ">=1.0.0")))
            .Add("too-new", plugins: Requires((Beta, ">=3.0.0")))
            .Add("parent", plugins: Requires((Beta, ">=2.0.0")))
            .Add("child", parent: "parent", plugins: Requires((Beta, "~1.0.0")));
        var descriptor = site.Shell.Descriptor;

        var enabled = ThemeRequirementResolver.Resolve(descriptor, "enabled", themes, site.Catalog);
        Assert.True(enabled.Satisfied);
        Assert.Empty(enabled.AutoEnabled);

        var installed = ThemeRequirementResolver.Resolve(descriptor, "installed", themes, site.Catalog);
        Assert.True(installed.Satisfied);
        Assert.Equal([new PluginRef(Beta, SemanticVersion.Parse("1.4.0"))], installed.AutoEnabled);
        Assert.Contains(new PluginRef(Beta, SemanticVersion.Parse("1.4.0")), installed.Next.Plugins);
        Assert.Contains(installed.Next.Plugins, static p => p.Id == Alpha);

        var missing = ThemeRequirementResolver.Resolve(descriptor, "missing", themes, site.Catalog);
        var gone = Assert.Single(missing.Missing);
        Assert.Equal("plugin-missing", gone.Code);
        Assert.Equal("acme.nope", gone.Subject);
        Assert.Contains("acme.nope（>=1.0.0）", gone.Message, StringComparison.Ordinal);

        var tooNew = ThemeRequirementResolver.Resolve(descriptor, "too-new", themes, site.Catalog);
        var version = Assert.Single(tooNew.Missing);
        Assert.Equal("plugin-version", version.Code);
        Assert.Contains("要求 >=3.0.0，已安装的是 2.0.0、1.4.0、1.0.0", version.Message, StringComparison.Ordinal);

        // 子主题的约束优先于父主题：~1.0.0 → 1.0.0（父主题要的 >=2.0.0 不算）
        var child = ThemeRequirementResolver.Resolve(descriptor, "child", themes, site.Catalog);
        Assert.True(child.Satisfied);
        Assert.Equal([new PluginRef(Beta, SemanticVersion.Parse("1.0.0"))], child.AutoEnabled);
        Assert.Equal("~1.0.0", child.RequiredPlugins[Beta]);
        Assert.Equal(["child", "parent"], child.Chain);
    }

    [Fact]
    public async Task 已启用的版本不满足而装着满足的就换版本()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture, BetaAt("1.0.0"), BetaAt("2.0.0"));
        var withBeta = site.Shell.Descriptor with { Version = site.Shell.Descriptor.Version + 1, Plugins = [.. site.Shell.Descriptor.Plugins, new PluginRef(Beta, SemanticVersion.Parse("1.0.0"))] };
        var themes = new FakeThemes().Add("modern", plugins: Requires((Beta, ">=2.0.0")));

        var resolution = ThemeRequirementResolver.Resolve(withBeta, "modern", themes, site.Catalog);

        Assert.True(resolution.Satisfied);
        Assert.Equal([new PluginRef(Beta, SemanticVersion.Parse("2.0.0"))], resolution.AutoEnabled);
        Assert.Single(resolution.Next.Plugins, static p => p.Id == Beta);
        Assert.Contains(new PluginRef(Beta, SemanticVersion.Parse("2.0.0")), resolution.Next.Plugins);
    }

    [Fact]
    public async Task 切主题时要求没满足就不切()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var themes = new FakeThemes()
            .Add("needs-missing", plugins: Requires(("acme.nope", "*")))
            .Add("future", netpress: ">=99.0.0");
        var before = site.Shell.Descriptor;

        var unmet = await Changes(site, themes).ActivateThemeAsync("needs-missing", Ct);

        Assert.Equal(ShellChangeKind.Unmet, unmet.Kind);
        Assert.False(unmet.Succeeded);
        Assert.Equal("plugin-missing", Assert.Single(unmet.Missing).Code);
        Assert.Contains("无法启用主题「主题 needs-missing」", unmet.Message, StringComparison.Ordinal);
        Assert.Same(before, site.Shell.Descriptor);
        Assert.Equal(before.Version, site.Store.Current!.Version);

        var future = await Changes(site, themes).ActivateThemeAsync("future", Ct);
        Assert.Equal(ShellChangeKind.Unmet, future.Kind);
        Assert.Equal("host-version", Assert.Single(future.Missing).Code);
        Assert.Same(before, site.Shell.Descriptor);
    }

    [Fact]
    public async Task 切主题时装着的必需插件一并启用()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture, BetaAt("1.0.0"));
        var themes = new FakeThemes().Add("shop", plugins: Requires((Beta, "*")));

        var result = await Changes(site, themes).ActivateThemeAsync("shop", Ct);

        Assert.Equal(ShellChangeKind.Applied, result.Kind);
        Assert.Equal([new PluginRef(Beta, SemanticVersion.Parse("1.0.0"))], result.AutoEnabled);
        Assert.Contains(Beta, result.Message, StringComparison.Ordinal);
        Assert.Contains("一并启用", result.Message, StringComparison.Ordinal);
        Assert.Equal("shop", site.Shell.Descriptor.Theme);
        Assert.Contains(site.Shell.Plugins, static p => p.Context.Id == Beta);
        Assert.Equal("shop", site.Store.Current!.Theme);
        Assert.Contains(site.Store.Current.Plugins, static p => p.Id == Beta);

        // 已经是当前主题、要的插件也都启用了：不用改
        var again = await Changes(site, themes).ActivateThemeAsync("shop", Ct);
        Assert.Equal(ShellChangeKind.Unchanged, again.Kind);
        Assert.Empty(again.AutoEnabled);
    }

    [Fact]
    public async Task 不能随主题启用插件时装着没启用的必需插件也算没满足()
    {
        // 只有 site:themes 的人：主题清单写的 requires.plugins 不能成为启用任意已装插件的后门
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture, BetaAt("1.0.0"), BetaAt("2.0.0"));
        var themes = new FakeThemes().Add("shop", plugins: Requires((Beta, "*"))).Add("modern", plugins: Requires((Beta, ">=2.0.0")));
        var before = site.Shell.Descriptor;

        var resolution = ThemeRequirementResolver.Resolve(before, "shop", themes, site.Catalog, enablePlugins: false);
        Assert.False(resolution.Satisfied);
        Assert.Empty(resolution.AutoEnabled);
        var problem = Assert.Single(resolution.Missing);
        Assert.Equal(("plugin-inactive", Beta, "shop"), (problem.Code, problem.Subject, problem.ThemeId));
        Assert.Contains("site:plugins", problem.Message, StringComparison.Ordinal);

        var refused = await Changes(site, themes).ActivateThemeAsync("shop", enablePlugins: false, Ct);
        Assert.Equal(ShellChangeKind.Unmet, refused.Kind);
        Assert.Equal("plugin-inactive", Assert.Single(refused.Missing).Code);
        Assert.Empty(refused.AutoEnabled);
        Assert.Same(before, site.Shell.Descriptor);
        Assert.DoesNotContain(site.Shell.Plugins, static p => p.Context.Id == Beta);

        // 已启用的版本不满足、换版本也算启用插件
        var withBeta = before with { Version = before.Version + 1, Plugins = [.. before.Plugins, new PluginRef(Beta, SemanticVersion.Parse("1.0.0"))] };
        var switching = ThemeRequirementResolver.Resolve(withBeta, "modern", themes, site.Catalog, enablePlugins: false);
        Assert.Equal("plugin-inactive", Assert.Single(switching.Missing).Code);
        Assert.Contains("启用的是 1.0.0", switching.Missing[0].Message, StringComparison.Ordinal);

        // 有权限：照常一并启用
        var applied = await Changes(site, themes).ActivateThemeAsync("shop", enablePlugins: true, Ct);
        Assert.Equal(ShellChangeKind.Applied, applied.Kind);
        Assert.Contains(site.Shell.Plugins, static p => p.Context.Id == Beta);
    }

    [Fact]
    public async Task 找不到主题时先同步一次再找()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var themes = new FakeThemes();
        var calls = new List<string>();
        var sync = new RecordingSynchronizer("themes", calls, () => themes.Add("elsewhere"));

        var result = await Changes(site, themes, sync).ActivateThemeAsync("elsewhere", Ct);

        Assert.Equal(ShellChangeKind.Applied, result.Kind);
        Assert.Equal(["themes"], calls);
        Assert.Equal("elsewhere", site.Shell.Descriptor.Theme);

        // 同步了也没有：NotFound，只同步一次
        var missing = await Changes(site, themes, sync).ActivateThemeAsync("nowhere", Ct);
        Assert.Equal(ShellChangeKind.NotFound, missing.Kind);
        Assert.Equal(["themes", "themes"], calls);

        // 主题在：不同步
        await Changes(site, themes, sync).ActivateThemeAsync("elsewhere", Ct);
        Assert.Equal(["themes", "themes"], calls);
    }

    [Fact]
    public async Task 当前主题链要的插件不能停用()
    {
        await using var fixture = new ShellFixture();
        await using var site = await SiteAsync(fixture);
        var themes = new FakeThemes()
            .Add("base", plugins: Requires((Alpha, "*")))
            .Add("child", parent: "base");
        Assert.Equal(ShellChangeKind.Applied, (await Changes(site, themes).ActivateThemeAsync("base", Ct)).Kind);

        var blocked = await Changes(site, themes).DisablePluginAsync(Alpha, withDependents: true, Ct);

        Assert.Equal(ShellChangeKind.Blocked, blocked.Kind);
        Assert.Equal("base", blocked.RequiredByTheme);
        Assert.Contains("当前主题「主题 base」", blocked.Message, StringComparison.Ordinal);
        Assert.Contains(site.Shell.Plugins, static p => p.Context.Id == Alpha);

        // 子主题启用着：父主题要的也挡，说明里点出父主题
        Assert.Equal(ShellChangeKind.Applied, (await Changes(site, themes).ActivateThemeAsync("child", Ct)).Kind);
        var viaParent = await Changes(site, themes).DisablePluginAsync(Alpha, withDependents: false, Ct);
        Assert.Equal(ShellChangeKind.Blocked, viaParent.Kind);
        Assert.Equal("base", viaParent.RequiredByTheme);
        Assert.Contains("父主题「主题 base」", viaParent.Message, StringComparison.Ordinal);

        // 批量停用用的同一道检查：勾选里有当前主题链要的就挡，没有为 null
        var bulk = Changes(site, themes).BlockedByTheme(["acme.other", Alpha]);
        Assert.Equal(ShellChangeKind.Blocked, bulk!.Kind);
        Assert.Equal("base", bulk.RequiredByTheme);
        Assert.Null(Changes(site, themes).BlockedByTheme(["acme.other"]));

        // 换成不要它的主题后可以停用
        themes.Add("free");
        Assert.Equal(ShellChangeKind.Applied, (await Changes(site, themes).ActivateThemeAsync("free", Ct)).Kind);
        Assert.Equal(ShellChangeKind.Applied, (await Changes(site, themes).DisablePluginAsync(Alpha, withDependents: false, Ct)).Kind);
        Assert.DoesNotContain(site.Shell.Plugins, static p => p.Context.Id == Alpha);
    }

    /// <summary>只启用 Alpha 的内核站点；<paramref name="available"/> 是装着但没启用的插件（另一个类型来源）。描述已存进存储。</summary>
    private static async Task<TestSite> SiteAsync(ShellFixture fixture, params TypePluginSource.Entry[] available)
    {
        var site = await fixture.CreateSiteAsync(
            plugins: [typeof(AlphaPlugin)],
            configure: kernel => kernel.AddPluginSource(new TypePluginSource([.. available])),
            cancellationToken: Ct);
        try
        {
            await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
            await site.Catalog.RefreshAsync(Ct);
            return site;
        }
        catch
        {
            await site.DisposeAsync();
            throw;
        }
    }

    /// <summary>当前 Shell 的一次「请求」：内核测试的 Shell 里没有主题目录，直接 new。</summary>
    private static ShellChanges Changes(TestSite site, FakeThemes themes, NetPress.Kernel.Packages.IPackageSynchronizer? sync = null) =>
        new(site.ShellHost, site.Store, new ShellBuildContext(site.Shell.Descriptor, [], site.HostServices), site.Catalog, themes, sync);

    private static TypePluginSource.Entry BetaAt(string version) => TestPlugin.Of<BetaPlugin>(manifest => manifest.Version = version);

    private static Dictionary<string, string> Requires(params (string Id, string Constraint)[] plugins) =>
        plugins.ToDictionary(static p => p.Id, static p => p.Constraint, StringComparer.Ordinal);
}
