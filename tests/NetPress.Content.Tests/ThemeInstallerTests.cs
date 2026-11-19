using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Kernel.Packages;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.Kernel.Themes;
using NetPress.Modules.Posts;
using NetPress.Shells;
using NetPress.Testing;
using NetPress.Themes;
using NetPress.Theming;
using static NetPress.Contents.Tests.ThemeInstallTestPackages;

namespace NetPress.Contents.Tests;

/// <summary>
/// 主题包安装器（第 5 周）：被拒的包（哈希、签名、保留 ID、程序集权限、不可变部署）、删除规则与遮住随部署主题、zip（包根 / 唯一顶级目录）与 nupkg、
/// 已存在时暂存再替换或丢弃、降级；更新当前主题（重建 Shell、资源地址换版本段、构建失败换回旧版本）、删数据、未启用主题的截图、主题要的插件随启用一并启用与预览时的核对、
/// 指针被读着也能换；本进程没在用的主题只把描述版本加一；两个站点经共享包存储同步；从源安装、检查更新与更新。安装根是每个站点的临时目录（不写仓库的 themes/）。
/// </summary>
public sealed class ThemeInstallerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 主题升级冲突未换上新文件时回滚_收敛成功时保留新包()
    {
        var descriptors = new UnreadableDescriptorStore();
        var source = new ObservingPluginSource();
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)],
            configure: kernel => kernel.AddPluginSource(source), theme: null, themesPath: null, install: true, cancellationToken: Ct,
            hostServices: services => services.AddSingleton<IShellDescriptorStore>(descriptors));
        await descriptors.SaveAsync(site.Shell.Descriptor, Ct);
        var installer = Installer(site);
        var v1 = Theme("live", marker: "冲突前的主题");
        var installed = await installer.InstallAsync(new MemoryStream(v1), cancellationToken: Ct);
        Assert.True(installed.Succeeded, Describe(installed));
        Assert.True((await ActivateAsync(site, "live")).Succeeded);
        var original = site.Shell;

        // 其他节点先写入下一版，冲突后暂时无法回读：本节点仍在用旧文件。
        await descriptors.SaveAsync(original.Descriptor with { Version = original.Descriptor.Version + 1 }, Ct);
        descriptors.FailRead = true;
        var v2 = Theme("live", "1.1.0", marker: "冲突后的主题");
        var failed = await installer.InstallAsync(new MemoryStream(v2), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.False(failed.Succeeded);
        Assert.Equal(ShellChangeKind.Conflict, failed.Shell!.Kind);
        Assert.Contains(failed.Errors, static finding => finding.Code == "conflict");
        Assert.Same(original, site.Shell);
        Assert.Equal(installed.Directory, Themes(site).Find("live")!.Directory);
        Assert.Contains("冲突前的主题", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(Sha256(v1), Assert.Single(await site.HostServices.GetRequiredService<IPluginPackageStore>().ListAsync(Ct)).Sha256);

        // 同一个版本冲突能够回读并重建时，新运行时已经使用新包，不应撤销文件。
        descriptors.FailRead = false;
        var updated = await installer.InstallAsync(new MemoryStream(v2), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.True(updated.Succeeded, Describe(updated));
        Assert.Equal(ShellChangeKind.Conflict, updated.Shell!.Kind);
        Assert.NotSame(original, site.Shell);
        Assert.Equal(updated.Directory, Themes(site).Find("live")!.Directory);
        Assert.Contains("冲突后的主题", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(Sha256(v2), Assert.Single(await site.HostServices.GetRequiredService<IPluginPackageStore>().ListAsync(Ct)).Sha256);

        // 并发胜者提前用旧文件构建、稍后才发布：Shell 引用虽然变了，主题升级仍未生效。
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        descriptors.BeforeSave = async () =>
        {
            saving.TrySetResult();
            await release.Task.WaitAsync(Ct);
        };
        var current = site.Shell.Descriptor;
        var winner = ShellSwitch.ApplyAsync(site.ShellHost, descriptors, current with { Version = current.Version + 1 }, Ct);
        await saving.Task.WaitAsync(Ct);
        var rebuilding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.OnDiscover = () =>
        {
            if (Themes(site).Find("live")!.Manifest.Version == "1.2.0")
                rebuilding.TrySetResult();
        };
        var v3 = Theme("live", "1.2.0", marker: "未生效的新主题");
        var upgrading = installer.InstallAsync(new MemoryStream(v3), new ThemeInstallOptions { Replace = true }, Ct);
        await rebuilding.Task.WaitAsync(Ct);
        release.SetResult();
        Assert.True((await winner).Succeeded);
        var raced = await upgrading;
        Assert.False(raced.Succeeded);
        Assert.Equal(ShellChangeKind.Conflict, raced.Shell!.Kind);
        Assert.Equal(updated.Directory, Themes(site).Find("live")!.Directory);
        Assert.Contains("冲突后的主题", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        Assert.Equal(Sha256(v2), Assert.Single(await site.HostServices.GetRequiredService<IPluginPackageStore>().ListAsync(Ct)).Sha256);
    }

    [Fact]
    public async Task 被拒的包删除规则与zip和nupkg的安装暂存替换降级()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
        var installer = Installer(site);
        var directory = Themes(site);
        Assert.True(installer.CanInstall);
        Assert.NotNull(installer.InstallRoot);

        // —— 步骤：哈希不符与要求签名时 zip 被拒，保留 ID 强制也越不过 ——
        var hash = await installer.InstallAsync(new MemoryStream(Theme("hashed")), new ThemeInstallOptions { ExpectedSha256 = new string('0', 64), Force = true }, Ct);
        Assert.False(hash.Succeeded);
        Assert.Equal("hash", Assert.Single(hash.Errors).Code);

        foreach (var reserved in new[] { "preview", "current", "installed" })
        {
            var refused = await installer.InstallAsync(new MemoryStream(Theme(reserved)), new ThemeInstallOptions { Force = true }, Ct);
            Assert.False(refused.Succeeded);
            Assert.Contains(refused.Errors, static f => f.Code == "reserved-id");
        }

        // 带程序集而调用方无权（没有 site:plugins）：强制也不行
        var withAssembly = Theme("coded", manifestExtra: """, "assembly": "Coded.dll" """, extra: [("Coded.dll", [0x4d, 0x5a])]);
        // 缺省就不许带程序集（带程序集等于执行代码，调用方按 site:plugins 显式打开）
        var noAssembly = await installer.InstallAsync(new MemoryStream(withAssembly), new ThemeInstallOptions { Force = true }, Ct);
        Assert.False(noAssembly.Succeeded);
        Assert.Contains(noAssembly.Errors, static f => f.Code == "assembly-not-allowed");
        Assert.True(noAssembly.Uploaded!.HasAssembly);
        Assert.Empty(installer.Installed());

        // 要求签名：没有签名的 zip 一律被拒
        await using var signedFactory = new SiteFactory();
        await using var signedSite = await signedFactory.CreateAsync([typeof(PostsPlugin)], kernel => kernel.ConfigurePlugins(static o => o.RequireSignedPackages = true), cancellationToken: Ct);
        var unsigned = await Installer(signedSite).InstallAsync(new MemoryStream(Theme("unsigned")), new ThemeInstallOptions { Force = true }, Ct);
        Assert.False(unsigned.Succeeded);
        Assert.Equal("signature", Assert.Single(unsigned.Errors).Code);
        Assert.Null(Themes(signedSite).Find("unsigned"));

        // 不可变部署：不能装
        await using var immutableFactory = new SiteFactory();
        await using var immutable = await immutableFactory.CreateAsync([typeof(PostsPlugin)], kernel => kernel.ConfigurePlugins(static o => o.AllowRuntimeInstall = false), cancellationToken: Ct);
        Assert.False(Installer(immutable).CanInstall);
        Assert.Equal("runtime-install-disabled", Assert.Single((await Installer(immutable).InstallAsync(new MemoryStream(Theme("frozen")), cancellationToken: Ct)).Errors).Code);
        Assert.Equal("immutable", (await Installer(immutable).DeleteAsync("frozen", cancellationToken: Ct)).Code);

        // —— 步骤：删除规则与删掉遮住随部署主题的副本 ——
        Assert.True((await installer.InstallAsync(new MemoryStream(Theme("base-a")), cancellationToken: Ct)).Succeeded);
        var child = await installer.InstallAsync(new MemoryStream(Theme("kid-a", manifestExtra: """, "parent": "base-a" """)), cancellationToken: Ct);
        Assert.True(child.Succeeded, Describe(child));
        Assert.Equal(ShellChangeKind.Applied, (await ActivateAsync(site, "kid-a")).Kind);

        Assert.Equal("active", (await installer.DeleteAsync("kid-a", cancellationToken: Ct)).Code);
        var parent = await installer.DeleteAsync("base-a", cancellationToken: Ct);
        Assert.Equal("parent-of-active", parent.Code);
        Assert.Equal("您不能删除有已启用子主题的主题。", parent.Message);
        Assert.Equal("bundled", (await installer.DeleteAsync("aurora", cancellationToken: Ct)).Code);
        Assert.Equal("not-installed", (await installer.DeleteAsync("nope", cancellationToken: Ct)).Code);

        // 换回 aurora 后都能删：父主题下有没启用的子主题也能删（同 WordPress），子主题随后显示缺父主题
        Assert.Equal(ShellChangeKind.Applied, (await ActivateAsync(site, "aurora")).Kind);
        Assert.True((await installer.DeleteAsync("base-a", cancellationToken: Ct)).Succeeded);
        Assert.Null(directory.Find("base-a"));
        Assert.False(System.IO.Directory.Exists(Path.Combine(installer.InstallRoot!, "base-a")));
        Assert.Contains(directory.Problems(), static p => p.Id == "kid-a" && p.Code == "parent-missing" && p.Message == "缺失父级主题。请安装「base-a」父级主题。");
        Assert.True((await installer.DeleteAsync("kid-a", cancellationToken: Ct)).Succeeded);
        Assert.Empty(installer.Installed());
        Assert.Empty(await site.HostServices.GetRequiredService<IPluginPackageStore>().ListAsync(Ct));

        // 遮住随部署的 starter：同 ID 要替换；装上的这份生效，删掉后随部署的那份回来
        Assert.Equal(ThemeInstallOutcome.Exists, (await installer.InstallAsync(new MemoryStream(Theme("starter", "9.0.0")), cancellationToken: Ct)).Outcome);
        var shadow = await installer.InstallAsync(new MemoryStream(Theme("starter", "9.0.0")), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.True(shadow.Succeeded, Describe(shadow));
        Assert.Equal(ThemeInstallOutcome.Updated, shadow.Outcome);
        Assert.Contains(shadow.Findings, static f => f.Code == "shadows-bundled");
        var shadowing = directory.Find("starter")!;
        Assert.Equal(ThemeOrigin.Installed, shadowing.Origin);
        Assert.True(shadowing.ShadowsBundled);
        Assert.Equal("9.0.0", shadowing.Manifest.Version);
        Assert.Single(directory.List(), static t => t.Id == "starter");
        Assert.True((await installer.DeleteAsync("starter", cancellationToken: Ct)).Succeeded);
        var bundled = directory.Find("starter")!;
        Assert.Equal(ThemeOrigin.Bundled, bundled.Origin);
        Assert.Equal("0.1.0", bundled.Manifest.Version);

        // —— 步骤：zip 在包根或唯一顶级目录下与 nupkg 都能装上 ——
        // 包根：版本目录是 {version}_{sha8}，current 指着它；资源版本段同目录名
        var flat = Theme("flat");
        var installed = await installer.InstallAsync(new MemoryStream(flat), cancellationToken: Ct);
        Assert.True(installed.Succeeded, Describe(installed));
        Assert.Equal(ThemeInstallOutcome.Installed, installed.Outcome);
        Assert.Equal("flat", installed.Id);
        var versionName = "1.0.0_" + Sha256(flat)[..8];
        Assert.Equal(Path.Combine(installer.InstallRoot!, "flat", versionName), installed.Directory);
        Assert.Equal(versionName, (await File.ReadAllTextAsync(Path.Combine(installer.InstallRoot!, "flat", ThemeDirectory.CurrentFileName), Ct)).Trim());
        var theme = directory.Find("flat");
        Assert.NotNull(theme);
        Assert.Equal(ThemeOrigin.Installed, theme.Origin);
        Assert.Equal(versionName, theme.AssetVersion);
        Assert.False(theme.ShadowsBundled);
        Assert.Contains("flat", directory.List().Select(static t => t.Id));
        var info = Assert.Single(installer.Installed());
        Assert.Equal("flat", info.Id);
        Assert.Equal(PackagePipeline.UploadSource, info.Source);
        Assert.Equal(Sha256(flat), info.Sha256);
        Assert.Null(info.PackageId);

        // 唯一顶级目录（macOS 压缩工具的 __MACOSX 跳过）：剥掉前缀解到版本目录根
        var nested = Theme("nested", prefix: "nested-theme/", extra: [("__MACOSX/nested-theme/._theme.json", [1, 2, 3])]);
        var nestedResult = await installer.InstallAsync(new MemoryStream(nested), cancellationToken: Ct);
        Assert.True(nestedResult.Succeeded, Describe(nestedResult));
        Assert.True(File.Exists(Path.Combine(nestedResult.Directory!, "templates", "index.liquid")));
        Assert.False(System.IO.Directory.Exists(Path.Combine(nestedResult.Directory!, "__MACOSX")));
        Assert.Equal(ThemeOrigin.Installed, directory.Find("nested")!.Origin);

        // nupkg：nuspec 与清单一致才行，包 ID 记进 install.json，nuspec 本身不解
        var packed = Theme("packed", nuspecId: "packed");
        var packedResult = await installer.InstallAsync(new MemoryStream(packed), cancellationToken: Ct);
        Assert.True(packedResult.Succeeded, Describe(packedResult));
        Assert.Equal("packed", installer.Installed().Single(static i => i.Id == "packed").PackageId);
        Assert.False(File.Exists(Path.Combine(packedResult.Directory!, "packed.nuspec")));

        var mismatch = await installer.InstallAsync(new MemoryStream(Theme("other", nuspecId: "acme.other", nuspecVersion: "2.0.0")), cancellationToken: Ct);
        Assert.False(mismatch.Succeeded);
        Assert.Contains(mismatch.Errors, static f => f.Code == "package-mismatch");

        // 没有 theme.json、不是 zip：布局错误
        var empty = await installer.InstallAsync(new MemoryStream(Zip([("readme.txt", Encoding.UTF8.GetBytes("x"))])), cancellationToken: Ct);
        Assert.Equal("layout", Assert.Single(empty.Errors).Code);
        var garbage = await installer.InstallAsync(new MemoryStream(Encoding.UTF8.GetBytes("not a zip")), cancellationToken: Ct);
        Assert.Equal("layout", Assert.Single(garbage.Errors).Code);
        Assert.Null(directory.Find("other"));

        // —— 步骤：已存在时暂存再替换或丢弃，且降级有提示 ——
        Assert.True((await installer.InstallAsync(new MemoryStream(Theme("acme")), cancellationToken: Ct)).Succeeded);

        // 同 ID 再传：不装，暂存；结果带「已安装 / 主题已上传」两份清单摘要
        var exists = await installer.InstallAsync(new MemoryStream(Theme("acme", "1.1.0")), cancellationToken: Ct);
        Assert.False(exists.Succeeded);
        Assert.Equal(ThemeInstallOutcome.Exists, exists.Outcome);
        Assert.Contains(exists.Errors, static f => f.Code == "exists");
        Assert.True(exists.CanReplace);
        Assert.NotNull(exists.PendingId);
        Assert.Equal("1.1.0", exists.Uploaded!.Version);
        Assert.Equal("1.0.0", exists.Current!.Version);
        Assert.Equal("测试", exists.Current.Author);
        Assert.Equal("1.0.0", directory.Find("acme")!.Manifest.Version);

        // 「使用上传的版本替换已安装版本」：升级；暂存用掉就没了
        var replaced = await installer.ReplaceAsync(exists.PendingId!, Ct);
        Assert.True(replaced.Succeeded, Describe(replaced));
        Assert.Equal(ThemeInstallOutcome.Updated, replaced.Outcome);
        Assert.Equal("1.1.0", directory.Find("acme")!.Manifest.Version);
        Assert.Equal("pending-expired", Assert.Single((await installer.ReplaceAsync(exists.PendingId!, Ct)).Errors).Code);

        // 「取消并返回」：丢掉暂存
        var again = await installer.InstallAsync(new MemoryStream(Theme("acme", "1.2.0")), cancellationToken: Ct);
        Assert.True(await installer.DiscardAsync(again.PendingId!, Ct));
        Assert.False(await installer.DiscardAsync(again.PendingId!, Ct));
        Assert.Equal("pending-expired", Assert.Single((await installer.ReplaceAsync(again.PendingId!, Ct)).Errors).Code);
        Assert.False(await installer.DiscardAsync("../../etc", Ct));

        // 两小时后过期
        var stale = await installer.InstallAsync(new MemoryStream(Theme("acme", "1.3.0")), cancellationToken: Ct);
        factory.Fixture.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal("pending-expired", Assert.Single((await installer.ReplaceAsync(stale.PendingId!, Ct)).Errors).Code);

        // 新包要求的 NetPress 版本不满足：「主题无法更新」，不给替换、不暂存
        var blocked = await installer.InstallAsync(new MemoryStream(Theme("acme", "2.0.0", manifestExtra: """, "requires": { "netpress": ">=99.0.0" } """)), cancellationToken: Ct);
        Assert.Equal(ThemeInstallOutcome.Exists, blocked.Outcome);
        Assert.False(blocked.CanReplace);
        Assert.Null(blocked.PendingId);
        Assert.Contains(blocked.Errors, static f => f.Code == "host-version");

        // 降级：直接替换（Replace），结局是降级并带提示
        var oldAgain = Theme("acme", "1.0.0", marker: "old again");
        var downgraded = await installer.InstallAsync(new MemoryStream(oldAgain), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.True(downgraded.Succeeded, Describe(downgraded));
        Assert.Equal(ThemeInstallOutcome.Downgraded, downgraded.Outcome);
        Assert.Contains(downgraded.Findings, static f => f.Code == "downgrade" && f.Severity == PluginAuditSeverity.Warning);
        Assert.Equal("1.0.0", directory.Find("acme")!.Manifest.Version);

        // 同一个包再装一次：同版本重装，文件不动
        var reinstalled = await installer.InstallAsync(new MemoryStream(oldAgain), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.Equal(ThemeInstallOutcome.Reinstalled, reinstalled.Outcome);
        Assert.Equal(downgraded.Directory, reinstalled.Directory);
    }

    [Fact]
    public async Task 更新当前主题重建Shell删数据截图主题要的插件与指针被读着()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await site.Store.SaveAsync(site.Shell.Descriptor, Ct);
        var installer = Installer(site);

        // —— 步骤：更新当前主题时重建 Shell，描述版本加一且资源地址换了 ——
        var v1 = Theme("live", marker: "live 一");
        Assert.True((await installer.InstallAsync(new MemoryStream(v1), cancellationToken: Ct)).Succeeded);
        Assert.Equal(ShellChangeKind.Applied, (await ActivateAsync(site, "live")).Kind);
        var first = await site.SendAsync("/", Ct);
        Assert.Contains("live 一", first.Body, StringComparison.Ordinal);
        Assert.Contains($"/_themes/live/1.0.0_{Sha256(v1)[..8]}/main.css", first.Body, StringComparison.Ordinal);
        var before = site.Shell.Descriptor.Version;
        var oldDirectory = Themes(site).Find("live")!.Directory;

        // 升级当前主题：重建 Shell（描述版本 + 1 并保存），前台用新文件，资源地址换版本段
        var v2 = Theme("live", "1.1.0", marker: "live 二");
        var updated = await installer.InstallAsync(new MemoryStream(v2), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.True(updated.Succeeded, Describe(updated));
        Assert.Equal(ThemeInstallOutcome.Updated, updated.Outcome);
        Assert.Equal(ShellChangeKind.Applied, updated.Shell!.Kind);
        Assert.Equal(before + 1, site.Shell.Descriptor.Version);
        Assert.Equal(before + 1, site.Store.Current!.Version);
        var second = await site.SendAsync("/", Ct);
        Assert.Contains("live 二", second.Body, StringComparison.Ordinal);
        Assert.Contains($"/_themes/live/1.1.0_{Sha256(v2)[..8]}/main.css", second.Body, StringComparison.Ordinal);

        // 同版本、内容不同：也换地址（一年 immutable 的缓存不会拿到旧文件）
        var v2b = Theme("live", "1.1.0", marker: "live 二改");
        var reinstalled = await installer.InstallAsync(new MemoryStream(v2b), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.Equal(ThemeInstallOutcome.Reinstalled, reinstalled.Outcome);
        Assert.Equal(before + 2, site.Shell.Descriptor.Version);
        var third = await site.SendAsync("/", Ct);
        Assert.Contains("live 二改", third.Body, StringComparison.Ordinal);
        Assert.Contains($"/_themes/live/1.1.0_{Sha256(v2b)[..8]}/main.css", third.Body, StringComparison.Ordinal);

        // 旧版本目录：旧 Shell 回收、再过一段宽限期（同一安装根上的其他进程轮询到新描述、排空请求）才删
        Assert.True(System.IO.Directory.Exists(oldDirectory));
        await WaitUntilAsync(() => !System.IO.Directory.Exists(oldDirectory), factory.Fixture.Clock);
        Assert.False(System.IO.Directory.Exists(oldDirectory));
        Assert.True(System.IO.Directory.Exists(reinstalled.Directory));

        // 新版本让 Shell 构建失败（程序集是坏的）：指针换回去，新目录删掉，描述不动，共享存储也是原来那份
        var broken = Theme("live", "1.2.0", manifestExtra: """, "assembly": "Broken.dll" """, extra: [("Broken.dll", Encoding.UTF8.GetBytes("not an assembly"))]);
        var failed = await installer.InstallAsync(new MemoryStream(broken), new ThemeInstallOptions { Replace = true, AllowAssembly = true }, Ct);
        Assert.False(failed.Succeeded);
        Assert.Equal(ThemeInstallOutcome.Failed, failed.Outcome);
        Assert.Equal(ShellChangeKind.BuildFailed, failed.Shell!.Kind);
        Assert.Contains(failed.Errors, static f => f.Code == "build-failed");
        Assert.Equal("1.1.0", Themes(site).Find("live")!.Manifest.Version);
        Assert.False(System.IO.Directory.Exists(Path.Combine(installer.InstallRoot!, "live", "1.2.0_" + Sha256(broken)[..8])));
        Assert.Equal(before + 2, site.Shell.Descriptor.Version);
        Assert.Contains("live 二改", (await site.SendAsync("/", Ct)).Body, StringComparison.Ordinal);
        var stored = Assert.Single(await site.HostServices.GetRequiredService<IPluginPackageStore>().ListAsync(Ct), static p => p.Id == "live");
        Assert.Equal(Sha256(v2b), stored.Sha256);

        // —— 步骤：删除时选删数据清掉设置、模板覆盖与区域 ——
        foreach (var id in new[] { "keeper", "eraser" })
        {
            Assert.True((await installer.InstallAsync(new MemoryStream(Theme(id)), cancellationToken: Ct)).Succeeded);
            await using var scope = site.HostServices.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Settings.Add(new SettingRecord { Key = ThemeSettingsStore.KeyOf(id), Value = "{}" });
            db.ThemeTemplates.Add(new ThemeTemplateRecord { ThemeId = id, Path = "templates/index.liquid", Content = "x" });
            db.ThemeRegions.Add(new ThemeRegionRecord { ThemeId = id, Region = "sidebar", Body = "[]" });
            await db.SaveChangesAsync(Ct);
        }

        // 缺省同 WordPress：只删文件，数据留着（重装同 ID 接上）
        Assert.True((await installer.DeleteAsync("keeper", cancellationToken: Ct)).Succeeded);
        Assert.Equal((1, 1, 1), await CountAsync(site, "keeper"));

        Assert.True((await installer.DeleteAsync("eraser", deleteData: true, Ct)).Succeeded);
        Assert.Equal((0, 0, 0), await CountAsync(site, "eraser"));
        Assert.Equal((1, 1, 1), await CountAsync(site, "keeper"));

        // —— 步骤：未启用主题的截图也能取到 ——
        var package = Theme("pics", screenshot: true);
        Assert.True((await installer.InstallAsync(new MemoryStream(package), cancellationToken: Ct)).Succeeded);

        var url = site.Services.GetRequiredService<IThemeScreenshots>().Url("pics");
        Assert.Equal($"/_themes/pics/1.0.0_{Sha256(package)[..8]}/screenshot.png", url);
        var screenshot = await site.SendAsync(url!, Ct);
        Assert.Equal(StatusCodes.Status200OK, screenshot.StatusCode);
        Assert.Equal("image/png", screenshot.Headers.ContentType.ToString());
        Assert.Equal("public,max-age=31536000,immutable", screenshot.Headers.CacheControl.ToString());

        // 旧的版本段与不是截图的文件都不出
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync("/_themes/pics/1.0.0/screenshot.png", Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await site.SendAsync($"/_themes/pics/1.0.0_{Sha256(package)[..8]}/main.css", Ct)).StatusCode);

        // —— 步骤：主题要的插件启用时一并启用，且预览时核对 ——
        var users = await TestUsers.CreateAsync(site, Ct);
        var recorder = TypePluginSource.Describe(typeof(RecorderPlugin));

        // 停用 Recorder：目录里还在，描述里没了
        await using (var scope = site.CreateScope())
        {
            Assert.Equal(ShellChangeKind.Applied, (await scope.ServiceProvider.GetRequiredService<ShellChanges>().DisablePluginAsync(recorder.Id, withDependents: false, Ct)).Kind);
        }

        Assert.DoesNotContain(site.Shell.Descriptor.Plugins, p => p.Id == recorder.Id);
        var needy = await installer.InstallAsync(new MemoryStream(Theme("needy", manifestExtra: $$""", "requires": { "plugins": { "{{recorder.Id}}": "*" } } """)), cancellationToken: Ct);
        Assert.True(needy.Succeeded, Describe(needy));
        Assert.DoesNotContain(needy.Findings, static f => f.Code == "requires-plugin-missing");
        var lonely = await installer.InstallAsync(new MemoryStream(Theme("lonely", manifestExtra: """, "requires": { "plugins": { "acme.missing": "*" } } """)), cancellationToken: Ct);
        Assert.True(lonely.Succeeded, Describe(lonely));
        Assert.Contains(lonely.Findings, static f => f.Code == "requires-plugin-missing" && f.Severity == PluginAuditSeverity.Warning);

        // 预览：要求不满足的不预览（422）；要的插件装着而没启用的，预览 Shell 里一并启用
        var refused = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/lonely/preview", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, refused.StatusCode);
        Assert.Contains("acme.missing", refused.Body, StringComparison.Ordinal);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", "/api/v1/admin/themes/needy/preview", null, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(1, site.ShellHost.PreviewCount);
        var preview = await site.ShellHost.GetPreviewAsync("needy", [new PluginRef(recorder.Id, recorder.Version)], Ct);
        Assert.Equal(1, site.ShellHost.PreviewCount);
        Assert.Contains(preview.Descriptor.Plugins, p => p.Id == recorder.Id);

        // 启用：一并启用 Recorder；缺插件的启用不了
        var activated = await ActivateAsync(site, "needy");
        Assert.Equal(ShellChangeKind.Applied, activated.Kind);
        Assert.Equal([recorder.Id], activated.AutoEnabled.Select(static p => p.Id));
        Assert.Contains(site.Shell.Descriptor.Plugins, p => p.Id == recorder.Id);
        Assert.Equal(ShellChangeKind.Unmet, (await ActivateAsync(site, "lonely")).Kind);

        // —— 步骤：指针被读着也能换，且一直换不上就不装 ——
        Assert.True((await installer.InstallAsync(new MemoryStream(Theme("held")), cancellationToken: Ct)).Succeeded);
        var pointer = Path.Combine(installer.InstallRoot!, "held", ThemeDirectory.CurrentFileName);

        // 别人正开着指针时照样读得出；换指针撞上正读着的（Windows 上覆盖移动会失败）就隔一会儿再试：这里的读者 150 毫秒后才放手
        var reader = new FileStream(pointer, FileMode.Open, FileAccess.Read, FileShare.Read);
        Assert.Equal(Path.GetFileName(Themes(site).Find("held")!.Directory), ThemeDirectory.ReadPointer(Path.GetDirectoryName(pointer)!));
        var release = Task.Run(
            async () =>
            {
                await Task.Delay(150, Ct);
                await reader.DisposeAsync();
            },
            Ct);
        var held = await installer.InstallAsync(new MemoryStream(Theme("held", "1.1.0")), new ThemeInstallOptions { Replace = true }, Ct);
        await release;
        Assert.True(held.Succeeded, Describe(held));
        Assert.Equal("1.1.0", Themes(site).Find("held")!.Manifest.Version);

        // 一直有人占着指针：重试几次还是换不上就不装（码 locked），新目录与临时指针文件删掉，旧版本照常（别的系统上覆盖移动不受打开的句柄影响）
        if (OperatingSystem.IsWindows())
        {
            var v3 = Theme("held", "1.2.0");
            await using (new FileStream(pointer, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var locked = await installer.InstallAsync(new MemoryStream(v3), new ThemeInstallOptions { Replace = true }, Ct);
                Assert.False(locked.Succeeded);
                Assert.Equal("locked", locked.Errors.Last().Code);
            }

            Assert.Equal("1.1.0", Themes(site).Find("held")!.Manifest.Version);
            Assert.False(System.IO.Directory.Exists(Path.Combine(installer.InstallRoot!, "held", "1.2.0_" + Sha256(v3)[..8])));
            Assert.Empty(System.IO.Directory.EnumerateFiles(Path.GetDirectoryName(pointer)!, ".current.*"));
        }
    }

    [Fact]
    public async Task 本进程没在用而库里描述在用的主题更新时只把描述版本加一()
    {
        // 命令行（或 Shell 落后的节点）：库里的描述用着 acme，本进程的 Shell 还是 aurora；更新 acme 不重建本进程，只让描述版本 + 1，别的进程据此同步、重建
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        var installer = Installer(site);
        Assert.True((await installer.InstallAsync(new MemoryStream(Theme("acme")), cancellationToken: Ct)).Succeeded);
        await site.Store.SaveAsync(site.Shell.Descriptor with { Version = 1, Theme = "acme" }, Ct);
        var serving = site.Shell.Descriptor.Version;

        var updated = await installer.InstallAsync(new MemoryStream(Theme("acme", "1.1.0")), new ThemeInstallOptions { Replace = true }, Ct);
        Assert.True(updated.Succeeded, Describe(updated));
        Assert.Equal(ShellChangeKind.Applied, updated.Shell!.Kind);
        Assert.Equal(2, site.Store.Current!.Version);
        Assert.Equal("acme", site.Store.Current.Theme);
        Assert.Equal(serving, site.Shell.Descriptor.Version);
        Assert.Equal("aurora", site.Shell.Descriptor.Theme);

        // 库里描述在用的也不能删
        Assert.Equal("active", (await installer.DeleteAsync("acme", cancellationToken: Ct)).Code);
    }

    [Fact]
    public async Task 两个站点经共享包存储同步且只删进过存储的主题()
    {
        var store = new MemoryPackageStore();
        var fixtureA = new ShellFixture();
        var fixtureB = new ShellFixture();
        await using var a = await fixtureA.CreateSiteAsync(new TestSiteOptions { ThemesPath = SiteFactory.ThemesPath, Theme = "aurora" }, [typeof(PostsPlugin)], hostServices: s => s.AddSingleton<IPluginPackageStore>(store), cancellationToken: Ct);
        await using var b = await fixtureB.CreateSiteAsync(new TestSiteOptions { ThemesPath = SiteFactory.ThemesPath, Theme = "aurora" }, [typeof(PostsPlugin)], hostServices: s => s.AddSingleton<IPluginPackageStore>(store), cancellationToken: Ct);
        var installerA = Installer(a);
        var installerB = Installer(b);
        Assert.NotEqual(installerA.InstallRoot, installerB.InstallRoot);
        static string Marker(IThemeInstaller installer, string id) => Path.Combine(installer.InstallRoot!, id, NetPress.Theming.Packages.ThemeInstaller.StoredMarkerFileName);

        // —— 步骤：A 装上、B 同步；A 升级、B 跟上；A 删掉、B 同步时也删掉 ——
        var v1 = Theme("shared");
        Assert.True((await installerA.InstallAsync(new MemoryStream(v1), cancellationToken: Ct)).Succeeded);
        Assert.Equal("1.0.0", Assert.Single(await store.ListAsync(Ct)).Version);
        Assert.Equal(["shared@1.0.0"], await installerB.SyncAsync(Ct));
        var synced = Assert.Single(installerB.Installed());
        Assert.Equal(Sha256(v1), synced.Sha256);
        Assert.Equal(installerA.Installed().Single().InstalledAt, synced.InstalledAt);
        Assert.Empty(await installerB.SyncAsync(Ct));   // 哈希相同：不动
        var firstGeneration = Assert.IsType<Guid>(await store.ObserveAsync("shared", Sha256(v1), Ct));
        Assert.Null(await store.ObserveAsync("shared", new string('0', 64), Ct));

        // A 升级：存储里只剩新版本；B 跟上
        var v2 = Theme("shared", "1.1.0");
        Assert.True((await installerA.InstallAsync(new MemoryStream(v2), new ThemeInstallOptions { Replace = true }, Ct)).Succeeded);
        Assert.Equal(["1.1.0"], (await store.ListAsync(Ct)).Select(static p => p.Version));
        Assert.Equal(["shared@1.1.0"], await installerB.SyncAsync(Ct));
        Assert.Equal("1.1.0", Themes(b).Find("shared")!.Manifest.Version);
        Assert.Equal(firstGeneration, await store.ObserveAsync("shared", Sha256(v2), Ct));
        Assert.False(await store.WasRemovedAsync("shared", firstGeneration, Ct));

        // B 换到另一库：没有包行，甚至同 ID 的其他安装已卸载，都不能删除原库的本地副本或改标记。
        var markerB = await File.ReadAllTextAsync(Marker(installerB, "shared"), Ct);
        var otherStore = new MemoryPackageStore();
        using (var switched = ActivatorUtilities.CreateInstance<NetPress.Theming.Packages.ThemeInstaller>(b.HostServices, otherStore))
        {
            Assert.Empty(await switched.SyncAsync(Ct));
            Assert.NotNull(Themes(b).Find("shared"));
            Assert.Equal(markerB, await File.ReadAllTextAsync(Marker(installerB, "shared"), Ct));
            await otherStore.SaveAsync(Assert.Single(await store.ListAsync(Ct)), new MemoryStream(v2), Ct);
            var otherGeneration = Assert.IsType<Guid>(await otherStore.ObserveAsync("shared", Sha256(v2), Ct));
            Assert.NotEqual(firstGeneration, otherGeneration);
            Assert.True(await otherStore.RemoveAsync("shared", cancellationToken: Ct));
            Assert.True(await otherStore.WasRemovedAsync("shared", otherGeneration, Ct));
            Assert.Empty(await switched.SyncAsync(Ct));
            Assert.NotNull(Themes(b).Find("shared"));
            Assert.Equal(markerB, await File.ReadAllTextAsync(Marker(installerB, "shared"), Ct));
        }

        // 旧格式标记不能证明卸载：即使原库明确删过，B 仍保留本地包与旧标记。
        Assert.True((await installerA.DeleteAsync("shared", cancellationToken: Ct)).Succeeded);
        Assert.Empty(await store.ListAsync(Ct));
        Assert.True(await store.WasRemovedAsync("shared", firstGeneration, Ct));
        var legacyMarker = "1.1.0_" + Sha256(v2)[..8];
        await File.WriteAllTextAsync(Marker(installerB, "shared"), legacyMarker, Ct);
        Assert.Empty(await installerB.SyncAsync(Ct));
        Assert.NotNull(Themes(b).Find("shared"));
        Assert.Equal(legacyMarker, await File.ReadAllTextAsync(Marker(installerB, "shared"), Ct));

        // 同 ID、同内容重装是新一代；正向同步升级旧标记，旧卸载记录不得传播到新一代。
        Assert.True((await installerA.InstallAsync(new MemoryStream(v2), cancellationToken: Ct)).Succeeded);
        var reinstalledGeneration = Assert.IsType<Guid>(await store.ObserveAsync("shared", Sha256(v2), Ct));
        Assert.NotEqual(firstGeneration, reinstalledGeneration);
        Assert.False(await store.WasRemovedAsync("shared", firstGeneration, Ct));
        Assert.Empty(await installerB.SyncAsync(Ct));
        Assert.Equal($"{reinstalledGeneration:N} {Sha256(v2)}", await File.ReadAllTextAsync(Marker(installerB, "shared"), Ct));
        Assert.NotNull(Themes(b).Find("shared"));

        // 只有新一代也明确卸载时，B 才移除不在当前主题链上的本地副本。
        Assert.True((await installerA.DeleteAsync("shared", cancellationToken: Ct)).Succeeded);
        Assert.Empty(await installerB.SyncAsync(Ct));
        Assert.Null(Themes(b).Find("shared"));
        Assert.Empty(installerB.Installed());

        // —— 步骤：同步只删进过共享存储的主题 ——
        // 存包失败时装上的：存储里本来就没有它，同步不能当成「别的节点删了」
        store.FailSaves = true;
        Assert.True((await installerA.InstallAsync(new MemoryStream(Theme("unsaved")), cancellationToken: Ct)).Succeeded);
        store.FailSaves = false;
        Assert.Empty(await store.ListAsync(Ct));
        Assert.False(File.Exists(Marker(installerA, "unsaved")));
        await installerA.SyncAsync(Ct);
        Assert.NotNull(Themes(a).Find("unsaved"));

        // 恢复到安装前的快照没有任何卸载证据：两站点均保留原有包和标记。
        var saved = Theme("saved");
        Assert.True((await installerA.InstallAsync(new MemoryStream(saved), cancellationToken: Ct)).Succeeded);
        Assert.Equal(["saved@1.0.0"], await installerB.SyncAsync(Ct));
        var savedMarkerA = await File.ReadAllTextAsync(Marker(installerA, "saved"), Ct);
        var savedMarkerB = await File.ReadAllTextAsync(Marker(installerB, "saved"), Ct);
        var savedGeneration = Assert.IsType<Guid>(await store.ObserveAsync("saved", Sha256(saved), Ct));
        store.RestoreEmptySnapshot();
        Assert.Empty(await store.ListAsync(Ct));
        Assert.Null(await store.ObserveAsync("saved", Sha256(saved), Ct));
        Assert.False(await store.WasRemovedAsync("saved", savedGeneration, Ct));
        Assert.False(await store.RemoveAsync("saved", cancellationToken: Ct));
        Assert.False(await store.WasRemovedAsync("saved", savedGeneration, Ct));
        Assert.Empty(await installerA.SyncAsync(Ct));
        Assert.Empty(await installerB.SyncAsync(Ct));
        Assert.NotNull(Themes(a).Find("saved"));
        Assert.NotNull(Themes(b).Find("saved"));
        Assert.Equal(savedMarkerA, await File.ReadAllTextAsync(Marker(installerA, "saved"), Ct));
        Assert.Equal(savedMarkerB, await File.ReadAllTextAsync(Marker(installerB, "saved"), Ct));

        // 重新存包、观察到新一代后，该代的明确卸载才继续传播。
        Assert.True((await installerA.InstallAsync(new MemoryStream(saved), new ThemeInstallOptions { Replace = true }, Ct)).Succeeded);
        await installerA.SyncAsync(Ct);
        await installerB.SyncAsync(Ct);
        var restoredGeneration = Assert.IsType<Guid>(await store.ObserveAsync("saved", Sha256(saved), Ct));
        Assert.NotEqual(savedGeneration, restoredGeneration);
        Assert.NotNull(Themes(a).Find("saved"));
        Assert.True(await store.RemoveAsync("saved", cancellationToken: Ct));
        await installerA.SyncAsync(Ct);
        await installerB.SyncAsync(Ct);
        Assert.Null(Themes(a).Find("saved"));
        Assert.Null(Themes(b).Find("saved"));
        Assert.NotNull(Themes(a).Find("unsaved"));
    }

    [Fact]
    public async Task 从源安装检查更新与更新()
    {
        var feed = Path.Combine(Path.GetTempPath(), "netpress-tests", $"theme-feed-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(feed);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(feed, "srcthm.1.0.0.nupkg"), Theme("srcthm", nuspecId: "srcthm"), Ct);
            await File.WriteAllBytesAsync(Path.Combine(feed, "wrongid.1.0.0.nupkg"), Theme("otherid", nuspecId: "wrongid"), Ct);
            await using var factory = new SiteFactory();
            await using var site = await factory.CreateAsync([typeof(PostsPlugin)], kernel => kernel.ConfigurePlugins(o => o.Sources.Add(new PluginSourceOptions { Name = "local", Url = feed })), cancellationToken: Ct);
            var installer = Installer(site);

            // 搜索（packageType NetPressTheme / 标签 netpress-theme）与按包 ID 装：来源记成源名，包 ID 记进 install.json
            Assert.Contains(await installer.SearchAsync("srcthm", cancellationToken: Ct), static p => p.Id == "srcthm" && p.Source == "local");
            var installed = await installer.InstallAsync("srcthm", cancellationToken: Ct);
            Assert.True(installed.Succeeded, Describe(installed));
            var info = Assert.Single(installer.Installed());
            Assert.Equal("local", info.Source);
            Assert.Equal("srcthm", info.PackageId);
            Assert.Equal("not-found", Assert.Single((await installer.InstallAsync("acme.nope", cancellationToken: Ct)).Errors).Code);
            Assert.Contains((await installer.InstallAsync("wrongid", cancellationToken: Ct)).Errors, static f => f.Code == "package-mismatch");

            // 源上出了新版本：检查到，更新后从可用更新里消失
            Assert.Empty(await installer.CheckAsync(Ct));
            await File.WriteAllBytesAsync(Path.Combine(feed, "srcthm.1.1.0.nupkg"), Theme("srcthm", "1.1.0", nuspecId: "srcthm"), Ct);
            // 定时检查（插件那一个计划任务）顺带查主题
            Assert.Equal(0, await site.HostServices.GetRequiredService<PluginUpdateChecker>().RunOnceAsync(Ct));
            var available = Assert.Single(installer.Available);
            Assert.Equal(("srcthm", "1.0.0", "1.1.0", "local"), (available.Id, available.Current.ToNormalizedString(), available.Latest.ToNormalizedString(), available.Source));
            var updated = await installer.UpdateAsync("srcthm", cancellationToken: Ct);
            Assert.True(updated.Succeeded, Describe(updated));
            Assert.Equal(ThemeInstallOutcome.Updated, updated.Outcome);
            Assert.Equal("1.1.0", Themes(site).Find("srcthm")!.Manifest.Version);
            Assert.Empty(installer.Available);

            // 批量表单在检查和执行之间可能已过期；重送不重装，包版本与清单不符也不换指针。
            var pinned = new ThemeInstallOptions { Source = available.Source, UpgradeTarget = available.Latest };
            Assert.Equal("not-newer", Assert.Single((await installer.UpdateAsync("srcthm", null, pinned, Ct)).Errors).Code);
            await File.WriteAllBytesAsync(Path.Combine(feed, "srcthm.1.2.0.nupkg"), Theme("srcthm", "0.9.0", nuspecId: "srcthm", nuspecVersion: "1.2.0"), Ct);
            pinned.UpgradeTarget = NuGet.Versioning.SemanticVersion.Parse("1.2.0");
            Assert.Equal("update-changed", Assert.Single((await installer.UpdateAsync("srcthm", null, pinned, Ct)).Errors).Code);
            Assert.Equal("1.1.0", Themes(site).Find("srcthm")!.Manifest.Version);

            // 上传装的没有来源；随部署的随程序升级
            Assert.True((await installer.InstallAsync(new MemoryStream(Theme("uploaded")), cancellationToken: Ct)).Succeeded);
            Assert.Equal("no-source", Assert.Single((await installer.UpdateAsync("uploaded", cancellationToken: Ct)).Errors).Code);
            Assert.Equal("not-installed", Assert.Single((await installer.UpdateAsync("aurora", cancellationToken: Ct)).Errors).Code);
        }
        finally
        {
            try
            {
                System.IO.Directory.Delete(feed, recursive: true);
            }
            catch (IOException)
            {
                // 留给系统临时目录清理
            }
        }
    }

    private static IThemeInstaller Installer(TestSite site) => site.HostServices.GetRequiredService<IThemeInstaller>();

    private sealed class UnreadableDescriptorStore : IShellDescriptorStore
    {
        private readonly InMemoryShellDescriptorStore _inner = new();
        public bool FailRead { get; set; }
        public Func<Task>? BeforeSave { get; set; }

        public Task<ShellDescriptor?> LoadAsync(CancellationToken cancellationToken = default) =>
            FailRead ? throw new IOException("冲突后读取失败") : _inner.LoadAsync(cancellationToken);

        public Task<long?> GetVersionAsync(CancellationToken cancellationToken = default) =>
            _inner.GetVersionAsync(cancellationToken);

        public async Task SaveAsync(ShellDescriptor descriptor, CancellationToken cancellationToken = default)
        {
            if (BeforeSave is not null)
                await BeforeSave();
            await _inner.SaveAsync(descriptor, cancellationToken);
        }
    }

    private sealed class ObservingPluginSource : IPluginSource
    {
        public string Name => "theme-update-observer";
        public Action? OnDiscover { get; set; }

        public ValueTask<IReadOnlyList<PluginDescriptor>> DiscoverAsync(ICollection<PluginDiscoveryProblem> problems, CancellationToken cancellationToken)
        {
            OnDiscover?.Invoke();
            return ValueTask.FromResult<IReadOnlyList<PluginDescriptor>>([]);
        }
    }

    private static ThemeDirectory Themes(TestSite site) => site.HostServices.GetRequiredService<ThemeDirectory>();

    private static async Task<ShellChangeResult> ActivateAsync(TestSite site, string themeId)
    {
        await using var scope = site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ShellChanges>().ActivateThemeAsync(themeId, Ct);
    }

    private static async Task<(int Settings, int Templates, int Regions)> CountAsync(TestSite site, string themeId)
    {
        await using var scope = site.HostServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var key = ThemeSettingsStore.KeyOf(themeId);
        return (
            await db.Settings.CountAsync(s => s.Key == key, Ct),
            await db.ThemeTemplates.CountAsync(t => t.ThemeId == themeId, Ct),
            await db.ThemeRegions.CountAsync(r => r.ThemeId == themeId, Ct));
    }

    /// <summary>后台善后（旧 Shell 回收、宽限期过后删旧目录）是异步的：一边拨可控时钟一边等。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, Microsoft.Extensions.Time.Testing.FakeTimeProvider clock)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            clock.Advance(TimeSpan.FromSeconds(30));
            await Task.Delay(100, Ct);
        }
    }

    private static string Describe(ThemeInstallResult result) => string.Join("；", result.Findings.Select(static f => $"{f.Severity}:{f.Code}:{f.Message}"));
}
