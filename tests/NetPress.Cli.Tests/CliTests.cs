using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NetPress.Cli.Commands;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Data.Sqlite;
using NetPress.Users;

namespace NetPress.Cli.Tests;

/// <summary>
/// 命令行：装站后建内容 / 术语 / 媒体 / 菜单 / 评论 / 任务 / 令牌 / 用户、启停内置模块、主题的模板 / 区域 / 选项 / 变体 / 样式与切换；未安装时也能列插件与主题；
/// 插件包的校验失败、安装 / 启用 / 停用 / 卸载（指定版本、带与不带 <c>--delete-data</c>）；停用被依赖的插件要带 <c>--with-dependents</c>；
/// 本地插件源的搜索与安装、更新 / 回滚 / 自动更新 / 熔断 / 恢复与诊断。每条用例一个临时数据目录。
/// </summary>
public sealed class CliTests : IDisposable
{
    /// <summary>示例插件 HelloHooks 的插件 ID（清单里的 id）。</summary>
    private const string SampleId = "netpress.samples.hello-hooks";

    /// <summary>示例插件的 NuGet 包 ID（nuspec 里的 id）。</summary>
    private const string SamplePackageId = "NetPress.Samples.HelloHooks";

    /// <summary>依赖关系用例里依赖者借的程序集（见 <see cref="PackVariantAsync"/>）。</summary>
    private const string DependentPackageId = "NetPress.Samples.ReadingTime";

    private readonly CliTestSite _site = new();

    private string DataDirectory => _site.DataDirectory;

    private static string RepositoryRoot => CliTestSite.RepositoryRoot;

    /// <summary>示例插件的输出目录：与本测试程序集同一配置（artifacts/bin/{项目}/{debug|release}）。不需要项目引用，只要路径。</summary>
    private static string SampleDirectory => SampleDirectoryOf(SamplePackageId);

    /// <summary>某个示例插件项目的输出目录。</summary>
    /// <param name="project">项目名。</param>
    /// <returns>绝对路径。</returns>
    private static string SampleDirectoryOf(string project)
    {
        var testDirectory = Path.GetDirectoryName(typeof(CliTests).Assembly.Location)!;
        var configuration = Path.GetFileName(testDirectory);
        return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", project, configuration));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 安装创建内容启停插件切换主题()
    {
        var install = await RunAsync("install", "--name", "命令行站", "--url", "https://cli.test/", "--description", "副标题", "--admin-user", "admin", "--admin-email", "admin@cli.test", "--admin-password", "admin-pass-1");
        Assert.Equal(0, install.ExitCode);
        Assert.Matches(@"已执行 [1-9]\d* 个迁移：[^\r\n]*_ThemePackageGenerations", install.Output);
        Assert.Contains("核心角色：administrator, editor, author, contributor, subscriber", install.Output, StringComparison.Ordinal);
        Assert.Contains("管理员 admin 已创建（#1）", install.Output, StringComparison.Ordinal);
        Assert.Contains("已安装：命令行站（https://cli.test，zh-CN，Asia/Shanghai）", install.Output, StringComparison.Ordinal);
        Assert.Contains("站点描述版本 1：主题 twentytwentyfive，插件 netpress.audit, netpress.comments", install.Output, StringComparison.Ordinal);

        var again = await RunAsync("install", "--name", "另一个名字");
        Assert.Equal(0, again.ExitCode);
        Assert.Contains("站点已安装：命令行站", again.Output, StringComparison.Ordinal);

        var migrate = await RunAsync("migrate");
        Assert.Equal(0, migrate.ExitCode);
        Assert.Contains("没有待执行的迁移", migrate.Output, StringComparison.Ordinal);

        var create = await RunAsync("content", "create", "--title", "Hello World", "--status", "published", "--body", "第一段\n第二段", "--excerpt", "摘要");
        Assert.Equal(0, create.ExitCode);
        Assert.Contains("已创建 post #1「Hello World」，slug hello-world，状态 published，地址 /hello-world", create.Output, StringComparison.Ordinal);

        var page = await RunAsync("content", "create", "--type", "page", "--title", "关于", "--slug", "about", "--status", "published");
        Assert.Equal(0, page.ExitCode);
        Assert.Contains("已创建 page #2「关于」，slug about", page.Output, StringComparison.Ordinal);

        var badType = await RunAsync("content", "create", "--type", "nope", "--title", "x");
        Assert.Equal(1, badType.ExitCode);
        Assert.Contains("内容类型 nope 没有注册", badType.Error, StringComparison.Ordinal);

        var badField = await RunAsync("content", "create", "--title", "带字段", "--field", "nope=1", "--field", "x");
        Assert.Equal(1, badField.ExitCode);
        Assert.Contains("--field 要写成 name=value：x", badField.Error, StringComparison.Ordinal);
        var unknownField = await RunAsync("content", "create", "--title", "带字段", "--field", "nope=1");
        Assert.Equal(1, unknownField.ExitCode);
        Assert.Contains("保存被拒绝：内容类型 post 没有声明字段「nope」", unknownField.Error, StringComparison.Ordinal);

        var term = await RunAsync("term", "create", "--taxonomy", "category", "--name", "技术", "--slug", "tech", "--description", "技术文章");
        Assert.Equal(0, term.ExitCode);
        // #1 是默认分类「未分类」（站点装好就有，上面那篇没选分类的文章就在里面）
        Assert.Contains("已创建 category 术语 #2「技术」，slug tech，地址 /category/tech", term.Output, StringComparison.Ordinal);
        var child = await RunAsync("term", "create", "--taxonomy", "category", "--name", "dotnet", "--parent", "tech");
        Assert.Equal(0, child.ExitCode);
        Assert.Contains("术语 #3「dotnet」", child.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("term", "create", "--taxonomy", "tag", "--name", "x", "--parent", "tech")).ExitCode);
        Assert.Equal(1, (await RunAsync("term", "create", "--taxonomy", "nope", "--name", "x")).ExitCode);

        var missingTerm = await RunAsync("content", "create", "--title", "带术语", "--status", "published", "--term", "category=dotnet", "--term", "tag=nope");
        Assert.Equal(1, missingTerm.ExitCode);
        Assert.Contains("分类法 tag 里没有 slug 为 nope 的术语", missingTerm.Error, StringComparison.Ordinal);
        var tagged = await RunAsync("content", "create", "--title", "带术语", "--status", "published", "--term", "category=dotnet");
        Assert.Equal(0, tagged.ExitCode);
        Assert.Contains("已创建 post #3「带术语」", tagged.Output, StringComparison.Ordinal);

        var pixel = Path.Combine(DataDirectory, "pixel.png");
        await File.WriteAllBytesAsync(pixel, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="), Ct);
        var upload = await RunAsync("media", "upload", pixel, "--alt", "像素");
        Assert.Equal(0, upload.ExitCode);
        Assert.Contains("已上传媒体 #4「pixel」：image/png，", upload.Output, StringComparison.Ordinal);
        Assert.Contains("，1×1，地址 /media/", upload.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("media", "upload", Path.Combine(DataDirectory, "missing.png"))).ExitCode);
        Assert.Contains("媒体 1 个", (await RunAsync("media", "list")).Output, StringComparison.Ordinal);
        var withImage = await RunAsync("content", "create", "--title", "带图", "--status", "published", "--featured", "4");
        Assert.Equal(0, withImage.ExitCode);
        Assert.Contains("已创建 post #5「带图」", withImage.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("content", "create", "--title", "坏图", "--featured", "99")).ExitCode);

        var menu = await RunAsync("menu", "create", "--name", "主导航", "--location", "primary");
        Assert.Equal(0, menu.ExitCode);
        Assert.Contains("已创建菜单 #1「主导航」，slug 主导航，位置 primary", menu.Output, StringComparison.Ordinal);
        Assert.Contains("现有 1 项", (await RunAsync("menu", "add", "主导航", "--content", "page:about")).Output, StringComparison.Ordinal);
        Assert.Contains("现有 2 项", (await RunAsync("menu", "add", "主导航", "--label", "搜索", "--url", "/search")).Output, StringComparison.Ordinal);
        Assert.Contains("现有 3 项", (await RunAsync("menu", "add", "主导航", "--label", "技术", "--term", "category:tech", "--parent", "2")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("menu", "add", "主导航", "--content", "page:nope")).ExitCode);
        Assert.Equal(1, (await RunAsync("menu", "add", "nope", "--label", "x", "--url", "/x")).ExitCode);
        var menuList = await RunAsync("menu", "list");
        Assert.Contains("  #1 主导航 (主导航) 位置 primary，3 项", menuList.Output, StringComparison.Ordinal);
        Assert.Contains("    #1 （取目标标题） → content #2", menuList.Output, StringComparison.Ordinal);
        Assert.Contains("      #3 技术 → term #2", menuList.Output, StringComparison.Ordinal);

        // 高级属性：加项时给，list 附在后面（CSS 类与 XFN 已清洗）
        Assert.Contains(
            "现有 4 项",
            (await RunAsync("menu", "add", "主导航", "--label", "投稿", "--url", "https://forms.example.com/", "--title-attr", "去投稿", "--new-tab", "--classes", "cta bad!", "--rel", "nofollow", "--description", "填表")).Output,
            StringComparison.Ordinal);
        Assert.Contains("    #4 投稿 → https://forms.example.com/（title「去投稿」，新标签页，类 cta bad，rel nofollow，描述「填表」）", (await RunAsync("menu", "list")).Output, StringComparison.Ordinal);

        // 位置：挂、摘；菜单不存在报错
        var footer = await RunAsync("menu", "location", "footer", "主导航");
        Assert.Equal(0, footer.ExitCode);
        Assert.Contains("位置 footer 现在挂着菜单 #1「主导航」", footer.Output, StringComparison.Ordinal);
        Assert.Contains("位置 primary, footer", (await RunAsync("menu", "list")).Output, StringComparison.Ordinal);
        Assert.Contains("位置 primary 已摘下菜单", (await RunAsync("menu", "location", "primary", "none")).Output, StringComparison.Ordinal);
        Assert.Contains("  #1 主导航 (主导航) 位置 footer，4 项", (await RunAsync("menu", "list")).Output, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("menu", "location", "primary", "1")).ExitCode);
        Assert.Equal(1, (await RunAsync("menu", "location", "primary", "nope")).ExitCode);
        Assert.Equal(1, (await RunAsync("menu", "location", "Bad Loc", "主导航")).ExitCode);

        var comment = await RunAsync("comment", "create", "--content", "post:hello-world", "--name", "访客", "--email", "guest@cli.test", "--body", "你好");
        Assert.Equal(0, comment.ExitCode);
        Assert.Contains("已发表评论 #1（内容 #1，访客），状态 approved", comment.Output, StringComparison.Ordinal);
        var reply = await RunAsync("comment", "create", "--content", "1", "--user", "admin", "--body", "回复", "--parent", "1");
        Assert.Equal(0, reply.ExitCode);
        Assert.Contains("已发表评论 #2（内容 #1，admin），状态 approved", reply.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("comment", "create", "--content", "1", "--user", "nobody", "--body", "x")).ExitCode);
        Assert.Equal(1, (await RunAsync("comment", "create", "--content", "page:about", "--name", "访客", "--email", "guest@cli.test", "--body", "x")).ExitCode);
        Assert.Contains("评论 #1 的状态：pending", (await RunAsync("comment", "status", "1", "pending")).Output, StringComparison.Ordinal);
        Assert.Contains("评论 1 条", (await RunAsync("comment", "list", "--status", "pending")).Output, StringComparison.Ordinal);
        Assert.Contains("评论 2 条", (await RunAsync("comment", "list", "--content", "post:hello-world")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("comment", "status", "99", "spam")).ExitCode);

        var jobs = await RunAsync("job", "list");
        Assert.Equal(0, jobs.ExitCode);
        Assert.Contains("任务 0 条", jobs.Output, StringComparison.Ordinal);
        var enqueue = await RunAsync("job", "enqueue", "content.reindex-fields", "--payload", "{\"type\":\"post\"}");
        Assert.Equal(0, enqueue.ExitCode);
        Assert.Contains("已入队任务 #1（content.reindex-fields）", enqueue.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("job", "enqueue", "content.reindex-fields", "--payload", "{\"type\":1}")).ExitCode);
        Assert.Equal(1, (await RunAsync("job", "enqueue", "acme.nope")).ExitCode);
        var run = await RunAsync("job", "run");
        Assert.Equal(0, run.ExitCode);
        // UTC 03:00 后的回看窗口还会补跑每日回收站清理。
        Assert.Matches(@"入队了 (?:1 个周期任务，执行了 2 个任务|2 个周期任务，执行了 3 个任务)", run.Output);
        var scheduled = await RunAsync("job", "list", "--type", "content.publish-scheduled");
        Assert.Equal(0, scheduled.ExitCode);
        Assert.Contains("content.publish-scheduled succeeded", scheduled.Output, StringComparison.Ordinal);
        var reindexed = await RunAsync("job", "list", "--type", "content.reindex-fields");
        Assert.Contains("#1 content.reindex-fields succeeded 尝试 1/3", reindexed.Output, StringComparison.Ordinal);
        Assert.Contains("任务 #1（content.reindex-fields）状态：pending", (await RunAsync("job", "retry", "1")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("job", "retry", "99")).ExitCode);
        Assert.Equal(1, (await RunAsync("job", "list", "--status", "weird")).ExitCode);

        var searchStatus = await RunAsync("search", "status");
        Assert.Equal(0, searchStatus.ExitCode);
        Assert.Contains("引擎：database，状态：正常", searchStatus.Output, StringComparison.Ordinal);
        var searchRebuild = await RunAsync("search", "rebuild");
        Assert.Equal(0, searchRebuild.ExitCode);
        Assert.Contains("重建完成：引擎 database", searchRebuild.Output, StringComparison.Ordinal);
        var searchQuery = await RunAsync("search", "query", "你好");
        Assert.Equal(0, searchQuery.ExitCode);
        Assert.Contains("引擎：database", searchQuery.Output, StringComparison.Ordinal);

        var token = await RunAsync("token", "create", "--user", "admin", "--name", "ci", "--scope", "content:post:create");
        Assert.Equal(0, token.ExitCode);
        Assert.Contains("已为 admin 创建令牌 #1「ci」，能力：content:post:create", token.Output, StringComparison.Ordinal);
        Assert.Contains("np_", token.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("token", "create", "--user", "nobody", "--name", "x")).ExitCode);
        Assert.Contains("admin 的令牌 1 个", (await RunAsync("token", "list", "--user", "admin")).Output, StringComparison.Ordinal);
        Assert.Contains("已吊销令牌 #1", (await RunAsync("token", "revoke", "1")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("token", "revoke", "1")).ExitCode);

        // 每次调用各建一个 runtime，验证应用持久化及重复参数经 SDK 服务生效（同一应用保持同类 Web 回调，禁止与 Native 回环混登）。
        var oauth = await RunAsync("oauth", "create", "--name", "编辑器", "--redirect-uri", "https://editor.example/callback", "--redirect-uri", "https://editor.example/mobile-callback", "--scope", "content:post:create", "--scope", "content:post:edit");
        Assert.Equal(0, oauth.ExitCode);
        Assert.Empty(oauth.Error);
        var oauthLines = oauth.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, oauthLines.Length);
        Assert.Equal("已创建 OAuth 应用「编辑器」", oauthLines[0]);
        var clientId = oauthLines[1];
        Assert.Matches("^[0-9a-f]{32}$", clientId);

        var noScopes = await RunAsync("oauth", "create", "--name", "无能力应用", "--redirect-uri", "https://viewer.example/callback");
        Assert.Equal(0, noScopes.ExitCode);
        Assert.Empty(noScopes.Error);
        var noScopesId = noScopes.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)[1];
        Assert.Matches("^[0-9a-f]{32}$", noScopesId);
        Assert.NotEqual(clientId, noScopesId);

        var oauthList = await RunAsync("oauth", "list");
        Assert.Equal(0, oauthList.ExitCode);
        Assert.Empty(oauthList.Error);
        Assert.Contains("OAuth 应用 2 个", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains($"  {clientId}「编辑器」", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains("https://editor.example/callback", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains("https://editor.example/mobile-callback", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains("允许能力 content:post:create、content:post:edit", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains($"  {noScopesId}「无能力应用」", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains("回调地址 https://viewer.example/callback", oauthList.Output, StringComparison.Ordinal);
        Assert.Contains("允许能力 （无）", oauthList.Output, StringComparison.Ordinal);

        var badScope = await RunAsync("oauth", "create", "--name", "坏能力", "--redirect-uri", "https://editor.example/callback", "--scope", "content:post:create", "--scope", "acme:nope");
        Assert.Equal(1, badScope.ExitCode);
        Assert.Empty(badScope.Output);
        Assert.Contains("能力 acme:nope 不存在", badScope.Error, StringComparison.Ordinal);
        var badRedirect = await RunAsync("oauth", "create", "--name", "坏回调", "--redirect-uri", "https://editor.example/callback", "--redirect-uri", "http://editor.example/callback");
        Assert.Equal(1, badRedirect.ExitCode);
        Assert.Empty(badRedirect.Output);
        Assert.Contains("回调地址须使用 HTTPS", badRedirect.Error, StringComparison.Ordinal);

        var mixedRedirect = await RunAsync("oauth", "create", "--name", "混登回调", "--redirect-uri", "https://editor.example/callback", "--redirect-uri", "http://127.0.0.1:8123/callback");
        Assert.Equal(1, mixedRedirect.ExitCode);
        Assert.Empty(mixedRedirect.Output);
        Assert.Contains("不能同时登记", mixedRedirect.Error, StringComparison.Ordinal);

        // RFC 8252 严格回调校验：拒绝双斜杠私有协议、危险协议、通配符、用户信息、片段与非 IP 回环 HTTP。
        foreach (var invalidUri in new[]
        {
            "com.example.app://callback",
            "javascript:alert(1)",
            "data:text/html,hi",
            "file:///etc/passwd",
            "https://*.example.com/callback",
            "https://user:pass@example.com/callback",
            "https://example.com/callback#frag",
            "http://localhost:8123/callback",
        })
        {
            var rejected = await RunAsync("oauth", "create", "--name", "非法回调", "--redirect-uri", invalidUri);
            Assert.Equal(1, rejected.ExitCode);
            Assert.Empty(rejected.Output);
            Assert.Contains("回调地址须使用 HTTPS", rejected.Error, StringComparison.Ordinal);
        }

        var afterInvalidOAuth = await RunAsync("oauth", "list");
        Assert.Equal(0, afterInvalidOAuth.ExitCode);
        Assert.Empty(afterInvalidOAuth.Error);
        Assert.Equal(oauthList.Output, afterInvalidOAuth.Output);

        // 支持离线刷新（含零能力应用）与 RFC 8252 单斜杠反向域名私有协议及 IPv6 回环回调。
        var nativeOffline = await RunAsync(
            "oauth", "create",
            "--name", "原生离线应用",
            "--redirect-uri", "com.example.app:/callback",
            "--redirect-uri", "http://[::1]/callback",
            "--scope", "offline_access");
        Assert.Equal(0, nativeOffline.ExitCode);
        Assert.Empty(nativeOffline.Error);
        var nativeOfflineId = nativeOffline.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)[1];
        Assert.Matches("^[0-9a-f]{32}$", nativeOfflineId);
        var listWithOffline = await RunAsync("oauth", "list");
        Assert.Equal(0, listWithOffline.ExitCode);
        Assert.Contains("OAuth 应用 3 个", listWithOffline.Output, StringComparison.Ordinal);
        Assert.Contains($"  {nativeOfflineId}「原生离线应用」", listWithOffline.Output, StringComparison.Ordinal);
        Assert.Contains("com.example.app:/callback、http://[::1]/callback", listWithOffline.Output, StringComparison.Ordinal);
        Assert.Contains("离线刷新 允许（offline_access）", listWithOffline.Output, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("oauth", "delete", nativeOfflineId)).ExitCode);

        var deletedOAuth = await RunAsync("oauth", "delete", clientId);
        Assert.Equal(0, deletedOAuth.ExitCode);
        Assert.Empty(deletedOAuth.Error);
        Assert.Contains($"已删除 OAuth 应用 {clientId}", deletedOAuth.Output, StringComparison.Ordinal);
        var remainingOAuth = await RunAsync("oauth", "list");
        Assert.Equal(0, remainingOAuth.ExitCode);
        Assert.Contains("OAuth 应用 1 个", remainingOAuth.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(clientId, remainingOAuth.Output, StringComparison.Ordinal);
        Assert.Contains(noScopesId, remainingOAuth.Output, StringComparison.Ordinal);
        var missingOAuth = await RunAsync("oauth", "delete", clientId);
        Assert.Equal(1, missingOAuth.ExitCode);
        Assert.Empty(missingOAuth.Output);
        Assert.Contains($"OAuth 应用 {clientId} 不存在", missingOAuth.Error, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("oauth", "delete", noScopesId)).ExitCode);
        Assert.Contains("OAuth 应用 0 个", (await RunAsync("oauth", "list")).Output, StringComparison.Ordinal);

        var terms = await RunAsync("term", "list", "--taxonomy", "category");
        Assert.Equal(0, terms.ExitCode);
        Assert.Contains("category（分类目录，分层，3 个）", terms.Output, StringComparison.Ordinal);
        Assert.Contains("  #3 dotnet (dotnet) 内容 1，父 #2", terms.Output, StringComparison.Ordinal);
        Assert.Contains("  #2 技术 (tech) 内容 0", terms.Output, StringComparison.Ordinal);
        Assert.Contains("  #1 未分类 (uncategorized) 内容 ", terms.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("term", "list", "--taxonomy", "nope")).ExitCode);

        var list = await RunAsync("plugin", "list");
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("描述版本 1，主题 twentytwentyfive，插件 11 个", list.Output, StringComparison.Ordinal);
        Assert.Contains("[启用] netpress.seo", list.Output, StringComparison.Ordinal);
        Assert.Contains("[启用] netpress.mcp", list.Output, StringComparison.Ordinal);

        var disable = await RunAsync("plugin", "disable", "netpress.seo");
        Assert.Equal(0, disable.ExitCode);
        Assert.Contains("已停用 netpress.seo；描述版本 2，主题 twentytwentyfive，插件 10 个", disable.Output, StringComparison.Ordinal);

        // 评论模块依赖文章模块：停用前就拦下来（不加 --with-dependents 连候选 Shell 都不构建），描述不动
        var dependency = await RunAsync("plugin", "disable", "netpress.posts");
        Assert.Equal(1, dependency.ExitCode);
        Assert.Contains("停用 netpress.posts 会让依赖它的插件启动失败：netpress.comments", dependency.Error, StringComparison.Ordinal);
        Assert.Contains("加 --with-dependents 一并停用", dependency.Error, StringComparison.Ordinal);
        Assert.Contains("描述版本 2，主题 twentytwentyfive，插件 10 个", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);

        var unknown = await RunAsync("plugin", "enable", "acme.missing");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("插件 acme.missing 不在目录中", unknown.Error, StringComparison.Ordinal);
        Assert.Contains("随附插件", unknown.Error, StringComparison.Ordinal);

        var enable = await RunAsync("plugin", "enable", "netpress.seo");
        Assert.Equal(0, enable.ExitCode);
        Assert.Contains("描述版本 3", enable.Output, StringComparison.Ordinal);

        var themes = await RunAsync("theme", "list");
        Assert.Equal(0, themes.ExitCode);
        Assert.Contains("[当前] twentytwentyfive", themes.Output, StringComparison.Ordinal);
        Assert.Contains("[    ] starter", themes.Output, StringComparison.Ordinal);

        var setTemplate = await RunAsync("theme", "template", "set", "--theme", "twentytwentyfive", "--path", "templates/single.liquid", "--content", "{% layout 'base' %}<p class=\"cli-override\">{{ content.title | raw }}</p>");
        Assert.Equal(0, setTemplate.ExitCode);
        Assert.Contains("已保存 twentytwentyfive 的覆盖 templates/single.liquid；提示：用了 raw 过滤器", setTemplate.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "template", "set", "--theme", "twentytwentyfive", "--path", "templates/bad.liquid", "--content", "{% if %}")).ExitCode);
        Assert.Equal(1, (await RunAsync("theme", "template", "set", "--theme", "twentytwentyfive", "--path", "../etc/x.liquid", "--content", "x")).ExitCode);
        Assert.Contains("主题 twentytwentyfive 的模板覆盖 1 个", (await RunAsync("theme", "template", "list", "--theme", "twentytwentyfive")).Output, StringComparison.Ordinal);
        Assert.Contains("cli-override", (await RunAsync("theme", "template", "get", "--theme", "twentytwentyfive", "--path", "templates/single.liquid")).Output, StringComparison.Ordinal);
        Assert.Contains("已删除覆盖 templates/single.liquid", (await RunAsync("theme", "template", "reset", "--theme", "twentytwentyfive", "--path", "templates/single.liquid")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "template", "reset", "--theme", "twentytwentyfive", "--path", "templates/single.liquid")).ExitCode);
        var setRegion = await RunAsync("theme", "region", "set", "--theme", "twentytwentyfive", "--region", "footer", "--text", "页脚小工具");
        Assert.Equal(0, setRegion.ExitCode);
        Assert.Contains("已保存 twentytwentyfive 的区域 footer（1 个区块）", setRegion.Output, StringComparison.Ordinal);
        Assert.Contains("core/paragraph", (await RunAsync("theme", "region", "get", "--theme", "twentytwentyfive", "--region", "footer")).Output, StringComparison.Ordinal);
        Assert.Contains("已清空区域 footer", (await RunAsync("theme", "region", "reset", "--theme", "twentytwentyfive", "--region", "footer")).Output, StringComparison.Ordinal);

        var optionList = await RunAsync("theme", "option", "list", "--theme", "twentytwentyfive");
        Assert.Equal(0, optionList.ExitCode);
        Assert.Contains("主题 twentytwentyfive 的选项 5 项", optionList.Output, StringComparison.Ordinal);
        Assert.Contains("showSidebar（boolean，默认文章显示侧栏，分组 布局）= false", optionList.Output, StringComparison.Ordinal);
        Assert.Contains("已设置 twentytwentyfive 的选项 showSidebar = true", (await RunAsync("theme", "option", "set", "--theme", "twentytwentyfive", "--name", "showSidebar", "--value", "true")).Output, StringComparison.Ordinal);
        Assert.Contains("已设置 twentytwentyfive 的选项 blogLayout = \"photo\"", (await RunAsync("theme", "option", "set", "--theme", "twentytwentyfive", "--name", "blogLayout", "--value", "photo")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "option", "set", "--theme", "twentytwentyfive", "--name", "blogLayout", "--value", "grid")).ExitCode);
        Assert.Equal(1, (await RunAsync("theme", "option", "set", "--theme", "twentytwentyfive", "--name", "nope", "--value", "1")).ExitCode);
        var variations = await RunAsync("theme", "variation", "list", "--theme", "twentytwentyfive");
        Assert.Contains("主题 twentytwentyfive 的风格变体 23 个", variations.Output, StringComparison.Ordinal);
        Assert.Contains("[    ] global-08-midnight 整体 · Midnight", variations.Output, StringComparison.Ordinal);
        Assert.Contains("已切换 twentytwentyfive 的风格变体为 global-08-midnight", (await RunAsync("theme", "variation", "use", "--theme", "twentytwentyfive", "--id", "global-08-midnight")).Output, StringComparison.Ordinal);
        Assert.Contains("[当前] global-08-midnight 整体 · Midnight", (await RunAsync("theme", "variation", "list", "--theme", "twentytwentyfive")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "variation", "use", "--theme", "twentytwentyfive", "--id", "nope")).ExitCode);
        Assert.Contains("已切换 twentytwentyfive 的风格变体为 （默认）", (await RunAsync("theme", "variation", "use", "--theme", "twentytwentyfive")).Output, StringComparison.Ordinal);
        var stylesFile = Path.Combine(DataDirectory, "styles.json");
        await File.WriteAllTextAsync(stylesFile, """{ "settings": { "color": { "palette": [ { "slug": "primary", "value": "#ff0000" } ] } } }""", Ct);
        Assert.Contains("已保存 twentytwentyfive 的用户全局样式", (await RunAsync("theme", "styles", "set", "--theme", "twentytwentyfive", "--file", stylesFile)).Output, StringComparison.Ordinal);
        Assert.Contains("#ff0000", (await RunAsync("theme", "styles", "get", "--theme", "twentytwentyfive")).Output, StringComparison.Ordinal);
        Assert.Contains("已清除 twentytwentyfive 的用户全局样式", (await RunAsync("theme", "styles", "reset", "--theme", "twentytwentyfive")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "styles", "get", "--theme", "twentytwentyfive")).ExitCode);

        var use = await RunAsync("theme", "use", "starter");
        Assert.Equal(0, use.ExitCode);
        Assert.Contains("已切换到主题 starter；描述版本 4", use.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "use", "nope")).ExitCode);

        var user = await RunAsync("user", "create", "--name", "bob", "--email", "bob@cli.test", "--password", "bob-pass-12", "--display-name", "鲍勃", "--role", "author");
        Assert.Equal(0, user.ExitCode);
        Assert.Contains("已创建用户 #2「鲍勃」（bob，bob@cli.test），角色 author，作者页 /author/%E9%B2%8D%E5%8B%83", user.Output, StringComparison.Ordinal);
        var weak = await RunAsync("user", "create", "--name", "carol", "--email", "carol@cli.test", "--password", "short");
        Assert.Equal(1, weak.ExitCode);
        Assert.Contains("创建被拒绝", weak.Error, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("user", "create", "--name", "bob", "--email", "bob2@cli.test", "--password", "bob-pass-12")).ExitCode);
        var roles = await RunAsync("user", "roles", "bob", "editor", "author");
        Assert.Equal(0, roles.ExitCode);
        Assert.Contains("用户 bob 的角色：author, editor", roles.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("user", "roles", "nobody", "editor")).ExitCode);
        var userList = await RunAsync("user", "list");
        Assert.Equal(0, userList.ExitCode);
        Assert.Contains("用户 2 个", userList.Output, StringComparison.Ordinal);
        Assert.Contains("  #1 admin (admin, admin@cli.test) 角色 administrator", userList.Output, StringComparison.Ordinal);
        Assert.Contains("  #2 鲍勃 (bob, bob@cli.test) 角色 author, editor", userList.Output, StringComparison.Ordinal);
        Assert.Contains("用户 1 个", (await RunAsync("user", "list", "--role", "administrator")).Output, StringComparison.Ordinal);

        // 库里的状态与命令输出一致
        await using var services = new ServiceCollection().AddNetPressData(new SqliteDatabaseProvider(), ConnectionString).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var descriptor = await db.ShellDescriptors.SingleAsync(Ct);
        Assert.Equal(4, descriptor.Version);
        Assert.Equal("starter", descriptor.Theme);
        Assert.Equal(5, await db.Contents.CountAsync(Ct));
        Assert.Equal(1, await db.MediaFiles.CountAsync(Ct));
        Assert.Equal(2, await db.Comments.CountAsync(Ct));
        Assert.Equal(4, await db.MenuItems.CountAsync(Ct));
        Assert.Equal(3, await db.Terms.CountAsync(Ct));
        Assert.Equal(2, await db.Users.CountAsync(Ct));
        Assert.Equal(5, await db.Roles.CountAsync(Ct));
        Assert.Equal("命令行站", (await db.Sites.SingleAsync(Ct)).Name);

        // 本地 CLI STDIO MCP 服务：未知用户拒绝、显式空 --scope 拒绝、管理员 --scope 真收窄、稳定 userId 防改名接管、跨进程降权与锁定实时生效、真实子进程 stdout 零污染
        var mcpMissingUser = await RunAsync("mcp", "serve", "--user", "no-such-user");
        Assert.Equal(1, mcpMissingUser.ExitCode);
        Assert.Contains("不存在或已被锁定", mcpMissingUser.Error, StringComparison.Ordinal);

        var mcpEmptyScope = await RunAsync("mcp", "serve", "--user", "admin", "--scope", "   ");
        Assert.Equal(1, mcpEmptyScope.ExitCode);
        Assert.Contains("能力范围不能为空", mcpEmptyScope.Error, StringComparison.Ordinal);

        var authorAdd = await RunAsync("user", "create", "--name", "mcpauthor", "--email", "mcpauthor@example.com", "--password", "Author-Pass-2026!", "--role", "author");
        Assert.Equal(0, authorAdd.ExitCode);

        // 在内容根放置开启 AuthCacheSeconds=60 的 appsettings，验证 mcp serve 强制禁缓存以实时感知跨进程降权
        var stdioConfigRoot = Path.Combine(DataDirectory, "stdio-config");
        Directory.CreateDirectory(stdioConfigRoot);
        await File.WriteAllTextAsync(Path.Combine(stdioConfigRoot, "appsettings.json"), """{"Identity":{"AuthCacheSeconds":60}}""", Ct);

        // 1) 管理员身份 + --scope 收窄：真实证明 admin 本身拥有的 site:settings（core.site.get）被裁掉且 core.user.me 精确匹配交集
        {
            var adminC2s = new Pipe();
            var adminS2c = new Pipe();
            using var adminCts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var adminCliSettings = new CliSettings(_site.DataDirectory, null, null, Verbose: false, stdioConfigRoot);
            var adminServe = McpCommands.ServeAsync(
                adminCliSettings,
                TextWriter.Null,
                TextWriter.Null,
                "admin",
                ["content:post:create", "content:post:edit"],
                adminC2s.Reader.AsStream(),
                adminS2c.Writer.AsStream(),
                adminCts.Token);

            var adminTransport = new StreamClientTransport(adminC2s.Writer.AsStream(), adminS2c.Reader.AsStream());
            await using (var adminClient = await McpClient.CreateAsync(adminTransport, cancellationToken: Ct))
            {
                var adminToolNames = (await adminClient.ListToolsAsync(cancellationToken: Ct)).Select(static t => t.Name).ToArray();
                Assert.Contains("core.post.create-draft", adminToolNames);
                Assert.DoesNotContain("core.site.get", adminToolNames);

                var meRes = await adminClient.CallToolAsync("core.user.me", new Dictionary<string, object?>(), cancellationToken: Ct);
                Assert.False(meRes.IsError == true);
                var meCaps = meRes.StructuredContent!.Value.GetProperty("capabilities").EnumerateArray().Select(static c => c.GetString()!).ToArray();
                Assert.Equal(["content:post:create", "content:post:edit"], meCaps);

                var deniedSiteGet = await adminClient.CallToolAsync("core.site.get", new Dictionary<string, object?>(), cancellationToken: Ct);
                Assert.True(deniedSiteGet.IsError == true);
            }

            await adminC2s.Writer.CompleteAsync();
            await adminCts.CancelAsync();
            Assert.Equal(0, await adminServe);
        }

        // 2) 长连接身份稳定性：改名并由新管理员占原用户名后不切换身份；即使开启 AuthCacheSeconds=60 降权也实时生效；锁定后立即失败
        var c2s = new Pipe();
        var s2c = new Pipe();
        using var serverOut = new StringWriter(CultureInfo.InvariantCulture);
        using var serverErr = new StringWriter(CultureInfo.InvariantCulture);
        using var stdioCts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cliSettings = new CliSettings(_site.DataDirectory, null, null, Verbose: false, stdioConfigRoot);
        var serveTask = McpCommands.ServeAsync(
            cliSettings,
            serverOut,
            serverErr,
            "mcpauthor",
            [],
            c2s.Reader.AsStream(),
            s2c.Writer.AsStream(),
            stdioCts.Token);

        var transport = new StreamClientTransport(c2s.Writer.AsStream(), s2c.Reader.AsStream());
        await using (var client = await McpClient.CreateAsync(transport, cancellationToken: Ct))
        {
            var stdioTools = await client.ListToolsAsync(cancellationToken: Ct);
            var toolNames = stdioTools.Select(static t => t.Name).ToArray();
            Assert.Contains("core.post.create-draft", toolNames);
            Assert.Contains("core.content.list", toolNames);
            Assert.DoesNotContain("core.site.get", toolNames);

            var createdDraft = await client.CallToolAsync("core.post.create-draft", new Dictionary<string, object?> { ["title"] = "STDIO 草稿" }, cancellationToken: Ct);
            Assert.False(createdDraft.IsError == true);
            var draftId = createdDraft.StructuredContent!.Value.GetProperty("id").GetInt64();

            var stdioResources = await client.ListResourcesAsync(cancellationToken: Ct);
            Assert.Contains(stdioResources, static r => r.Uri == "netpress://site/content-types");
            var readDraft = await client.ReadResourceAsync($"netpress://content/post/{draftId}", cancellationToken: Ct);
            var textContent = Assert.IsType<TextResourceContents>(Assert.Single(readDraft.Contents));
            Assert.Contains("STDIO 草稿", textContent.Text, StringComparison.Ordinal);

            var stdioPrompts = await client.ListPromptsAsync(cancellationToken: Ct);
            Assert.Contains(stdioPrompts, static p => p.Name == "core.post.draft-review");
            var promptResult = await client.GetPromptAsync("core.post.draft-review", new Dictionary<string, object?> { ["id"] = draftId.ToString(CultureInfo.InvariantCulture) }, cancellationToken: Ct);
            Assert.NotEmpty(promptResult.Messages);

            // 改名 mcpauthor -> mcpauthor_moved，并创建同名管理员 mcpauthor：现有 STDIO 会话须按不可变 userId 继续绑定 mcpauthor_moved，不得被同名管理员接管
            long originalAuthorId;
            await using (var mutateRuntime = CliRuntime.Create(cliSettings, TextWriter.Null, TextWriter.Null))
            {
                Assert.True(await mutateRuntime.EnsureShellAsync(Ct));
                await using var mutateScope = mutateRuntime.ShellHost.Current.Services.CreateAsyncScope();
                var mutateDb = mutateScope.ServiceProvider.GetRequiredService<NetPressDbContext>();
                var userDir = mutateScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                originalAuthorId = (await userDir.FindByNameAsync("mcpauthor", Ct))!.Id;
                await mutateDb.Users.Where(u => u.Id == originalAuthorId)
                    .ExecuteUpdateAsync(s => s.SetProperty(static u => u.UserName, "mcpauthor_moved").SetProperty(static u => u.NormalizedUserName, "MCPAUTHOR_MOVED"), Ct);
            }

            Assert.Equal(0, (await RunAsync("user", "create", "--name", "mcpauthor", "--email", "hijack@example.com", "--password", "Admin-Pass-2026!", "--role", "administrator")).ExitCode);

            var meAfterRename = await client.CallToolAsync("core.user.me", new Dictionary<string, object?>(), cancellationToken: Ct);
            Assert.False(meAfterRename.IsError == true);
            Assert.Equal("mcpauthor_moved", meAfterRename.StructuredContent!.Value.GetProperty("userName").GetString());
            Assert.DoesNotContain("core.site.get", (await client.ListToolsAsync(cancellationToken: Ct)).Select(static t => t.Name));

            // 跨进程将 mcpauthor_moved 降权为 subscriber：即便配置了 AuthCacheSeconds=60 也须立即生效
            Assert.Equal(0, (await RunAsync("user", "roles", "mcpauthor_moved", "subscriber")).ExitCode);
            Assert.DoesNotContain("core.post.create-draft", (await client.ListToolsAsync(cancellationToken: Ct)).Select(static t => t.Name));

            // 会话中途锁定用户：下一次 STDIO 请求必须实时失效
            await using (var lockRuntime = CliRuntime.Create(cliSettings, TextWriter.Null, TextWriter.Null))
            {
                Assert.True(await lockRuntime.EnsureShellAsync(Ct));
                await using var lockScope = lockRuntime.ShellHost.Current.Services.CreateAsyncScope();
                var userDir = lockScope.ServiceProvider.GetRequiredService<IUserDirectory>();
                var clock = lockScope.ServiceProvider.GetRequiredService<TimeProvider>();
                await userDir.LockAsync(originalAuthorId, clock.GetUtcNow().AddHours(1), Ct);
            }

            await Assert.ThrowsAsync<ModelContextProtocol.McpProtocolException>(() => client.ListToolsAsync(cancellationToken: Ct).AsTask());
        }

        await c2s.Writer.CompleteAsync();
        await stdioCts.CancelAsync();
        var serveExit = await serveTask;
        Assert.Equal(0, serveExit);
        Assert.Empty(serverOut.ToString());

        // 3) 真实子进程冒烟（--verbose）：直接捕获 OS 级 stdout/stderr，确认 stdout 仅含合法 JSON-RPC 帧且零日志污染
        var cliAssemblyPath = typeof(CliApp).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = CliTestSite.RepositoryRoot,
        };
        psi.ArgumentList.Add(cliAssemblyPath);
        psi.ArgumentList.Add("--data-directory");
        psi.ArgumentList.Add(_site.DataDirectory);
        psi.ArgumentList.Add("--verbose");
        psi.ArgumentList.Add("mcp");
        psi.ArgumentList.Add("serve");
        psi.ArgumentList.Add("--user");
        psi.ArgumentList.Add("admin");
        psi.ArgumentList.Add("--scope");
        psi.ArgumentList.Add("content:post:create");

        using var proc = Process.Start(psi)!;
        var stderrTask = proc.StandardError.ReadToEndAsync(Ct);
        await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"cli-smoke","version":"1.0"}}}""");
        await proc.StandardInput.FlushAsync(Ct);
        var initLine = await proc.StandardOutput.ReadLineAsync(Ct);
        Assert.NotNull(initLine);
        using (var initDoc = JsonDocument.Parse(initLine!))
        {
            Assert.Equal("2.0", initDoc.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(1, initDoc.RootElement.GetProperty("id").GetInt32());
            Assert.True(initDoc.RootElement.TryGetProperty("result", out _));
        }

        await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        await proc.StandardInput.FlushAsync(Ct);
        var toolsLine = await proc.StandardOutput.ReadLineAsync(Ct);
        Assert.NotNull(toolsLine);
        using (var toolsDoc = JsonDocument.Parse(toolsLine!))
        {
            Assert.Equal("2.0", toolsDoc.RootElement.GetProperty("jsonrpc").GetString());
            Assert.Equal(2, toolsDoc.RootElement.GetProperty("id").GetInt32());
        }

        Assert.Contains("core.post.create-draft", toolsLine!, StringComparison.Ordinal);
        Assert.DoesNotContain("core.site.get", toolsLine!, StringComparison.Ordinal);

        proc.StandardInput.Close();
        var trailingStdout = await proc.StandardOutput.ReadToEndAsync(Ct);
        await proc.WaitForExitAsync(Ct);
        var procStderr = await stderrTask;
        Assert.Equal(0, proc.ExitCode);
        Assert.True(string.IsNullOrWhiteSpace(trailingStdout), $"关闭阶段 stdout 出现多余输出：{trailingStdout}");
        Assert.False(string.IsNullOrWhiteSpace(procStderr), "--verbose 模式下日志应写入 stderr");
    }

    [Fact]
    public async Task 未安装时也能列插件与主题()
    {
        var list = await RunAsync("plugin", "list");
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("站点尚未安装", list.Output, StringComparison.Ordinal);
        Assert.Contains("[启用] netpress.posts", list.Output, StringComparison.Ordinal);

        // 命令行与宿主都要识别随附的内置模块。经典编辑器初始停用。
        foreach (var manifest in Directory.EnumerateFiles(Path.Combine(RepositoryRoot, "modules"), "plugin.json", SearchOption.AllDirectories))
        {
            var id = JsonNode.Parse(await File.ReadAllTextAsync(manifest, Ct))!["id"]!.GetValue<string>();
            var state = id == "netpress.classic-editor" ? "停用" : "启用";
            Assert.Contains($"[{state}] {id} ", list.Output, StringComparison.Ordinal);
        }

        var help = await RunAsync("--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("install", help.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 插件包校验失败_安装启用停用卸载_卸载时删除数据()
    {
        Assert.Equal(0, (await RunAsync("install", "--name", "插件包站")).ExitCode);
        var packages = Path.Combine(DataDirectory, "packages");
        var (nupkg, version) = await PackSampleAsync(packages);

        // —— 步骤：校验失败——哈希不符不落盘、不是插件包的 zip、文件不存在、地址是本机 ——
        var hash = await RunAsync("plugin", "install", nupkg, "--sha256", "deadbeef");
        Assert.Equal(1, hash.ExitCode);
        Assert.Contains("[错误] hash", hash.Error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(DataDirectory, "plugins", SampleId)), "校验失败却落盘了");

        var bare = Path.Combine(packages, "bare.nupkg");
        using (var zip = ZipFile.Open(bare, ZipArchiveMode.Create))
        {
            zip.CreateEntry("readme.txt");
        }

        var layout = await RunAsync("plugin", "install", bare);
        Assert.Equal(1, layout.ExitCode);
        Assert.Contains("[错误] layout", layout.Error, StringComparison.Ordinal);

        var missing = await RunAsync("plugin", "install", Path.Combine(packages, "nope.nupkg"));
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("不存在", missing.Error, StringComparison.Ordinal);

        // http(s) 开头的参数是地址：从地址安装（本机地址缺省不下载）
        var fromUrl = await RunAsync("plugin", "install", "http://127.0.0.1:9/hello-hooks.nupkg");
        Assert.Equal(1, fromUrl.ExitCode);
        Assert.Contains("[错误] private-address", fromUrl.Error, StringComparison.Ordinal);

        // —— 步骤：安装——解包、留元数据、installed 列出来 ——
        var install = await RunAsync("plugin", "install", nupkg);
        Assert.Equal(0, install.ExitCode);
        Assert.Contains($"已安装 {SampleId}", install.Output, StringComparison.Ordinal);
        Assert.Contains($"用 plugin enable {SampleId} 启用", install.Output, StringComparison.Ordinal);
        var directory = Path.Combine(DataDirectory, "plugins", SampleId, version);
        Assert.True(File.Exists(Path.Combine(directory, "plugin.json")), $"没有解包 plugin.json：{directory}");
        Assert.True(File.Exists(Path.Combine(directory, "install.json")), $"没有写 install.json：{directory}");
        Assert.True(File.Exists(Path.Combine(directory, $"{SamplePackageId}.dll")), $"没有平铺主程序集：{directory}");

        var installed = await RunAsync("plugin", "installed");
        Assert.Equal(0, installed.ExitCode);
        Assert.Contains("已安装的插件包 1 个", installed.Output, StringComparison.Ordinal);
        Assert.Contains($"  {SampleId} {version}  安装于 ", installed.Output, StringComparison.Ordinal);
        Assert.Contains("来源 upload  签名 无", installed.Output, StringComparison.Ordinal);

        // —— 步骤：启用；启用着的不能卸载；停用后按版本卸载 ——
        var enable = await RunAsync("plugin", "enable", SampleId);
        Assert.Equal(0, enable.ExitCode);
        Assert.Contains($"已启用 {SampleId}", enable.Output, StringComparison.Ordinal);
        Assert.Contains($"[启用] {SampleId} {version} (Installed)", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);

        var enabled = await RunAsync("plugin", "uninstall", SampleId);
        Assert.Equal(1, enabled.ExitCode);
        Assert.Contains("已启用，先停用再卸载", enabled.Error, StringComparison.Ordinal);
        Assert.Contains($"plugin disable {SampleId}", enabled.Error, StringComparison.Ordinal);

        Assert.Contains($"已停用 {SampleId}", (await RunAsync("plugin", "disable", SampleId)).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("plugin", "uninstall", SampleId, "--version", "坏版本")).ExitCode);

        var uninstall = await RunAsync("plugin", "uninstall", SampleId, "--version", version);
        Assert.Equal(0, uninstall.ExitCode);
        Assert.Contains($"已删除插件包 {SampleId} {version}", uninstall.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(DataDirectory, "plugins", SampleId)), "卸载后目录仍在");
        Assert.Contains("已安装的插件包 0 个", (await RunAsync("plugin", "installed")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("plugin", "uninstall", SampleId, "--version", version)).ExitCode);

        // —— 步骤：插件名下的一份文档（卸载回调删插件自己的表，文档存储、设置与激活状态由核心删） ——
        Assert.Equal(0, (await RunAsync("plugin", "install", nupkg)).ExitCode);
        await using (var services = new ServiceCollection().AddNetPressData(new SqliteDatabaseProvider(), ConnectionString).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            db.Documents.Add(new DocumentRecord { PluginId = SampleId, Collection = "notes", Key = "k", Json = """{"a":1}""" });
            _ = await db.SaveChangesAsync(Ct);
        }

        // —— 步骤：不带 --delete-data：包删了，数据留着 ——
        Assert.Equal(0, (await RunAsync("plugin", "install", nupkg)).ExitCode);
        var kept = await RunAsync("plugin", "uninstall", SampleId, "--version", version);
        Assert.Equal(0, kept.ExitCode);
        Assert.DoesNotContain("数据已删除", kept.Output, StringComparison.Ordinal);
        Assert.Equal(1, await CountDocumentsAsync());

        // —— 步骤：带 --delete-data：输出里说明数据已删除，文档也真的没了 ——
        Assert.Equal(0, (await RunAsync("plugin", "install", nupkg)).ExitCode);
        var erased = await RunAsync("plugin", "uninstall", SampleId, "--version", version, "--delete-data");
        Assert.Equal(0, erased.ExitCode);
        Assert.Contains($"已删除插件包 {SampleId} {version}，数据已删除", erased.Output, StringComparison.Ordinal);
        Assert.Equal(0, await CountDocumentsAsync());
    }

    [Fact]
    public async Task 停用被依赖的插件要带一并停用()
    {
        const string BaseId = "netpress.tests.dep-base";
        const string DependentId = "netpress.tests.dep-user";
        Assert.Equal(0, (await RunAsync("install", "--name", "依赖站")).ExitCode);
        var packages = Path.Combine(DataDirectory, "packages");
        var (basePackage, baseVersion) = await PackVariantAsync(packages, BaseId, null);
        var (dependentPackage, dependentVersion) = await PackVariantAsync(packages, DependentId, BaseId);

        // 依赖者的包要在被依赖者装好之后才通过审计（dependency-missing）
        var tooEarly = await RunAsync("plugin", "install", dependentPackage);
        Assert.Equal(1, tooEarly.ExitCode);
        Assert.Contains("dependency-missing", tooEarly.Error, StringComparison.Ordinal);

        Assert.Equal(0, (await RunAsync("plugin", "install", basePackage, "--enable")).ExitCode);
        Assert.Equal(0, (await RunAsync("plugin", "install", dependentPackage, "--enable")).ExitCode);
        var list = await RunAsync("plugin", "list");
        Assert.Contains($"[启用] {BaseId} {baseVersion}", list.Output, StringComparison.Ordinal);
        Assert.Contains($"[启用] {DependentId} {dependentVersion}", list.Output, StringComparison.Ordinal);

        // 只停被依赖者：拒绝，站点描述不动
        var refused = await RunAsync("plugin", "disable", BaseId);
        Assert.Equal(1, refused.ExitCode);
        Assert.Contains($"停用 {BaseId} 会让依赖它的插件启动失败：{DependentId}；加 --with-dependents 一并停用", refused.Error, StringComparison.Ordinal);
        Assert.Contains($"[启用] {BaseId} {baseVersion}", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);

        // 带 --with-dependents：两个都从描述里去掉，输出里列出一并停用的 ID
        var disabled = await RunAsync("plugin", "disable", BaseId, "--with-dependents");
        Assert.Equal(0, disabled.ExitCode);
        Assert.Contains($"已停用 {BaseId}，一并停用 {DependentId}", disabled.Output, StringComparison.Ordinal);
        var after = await RunAsync("plugin", "list");
        Assert.Contains($"[停用] {BaseId} {baseVersion}", after.Output, StringComparison.Ordinal);
        Assert.Contains($"[停用] {DependentId} {dependentVersion}", after.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 从本地插件源安装_更新回滚自动更新熔断与诊断()
    {
        const string UpdatableId = "netpress.tests.cli-updatable";
        const string Older = "1.0.0";
        const string Newer = "1.1.0";
        Assert.Contains("没有配置插件源（Plugins:Sources）", (await RunAsync("plugin", "sources")).Output, StringComparison.Ordinal);
        Assert.Equal(0, (await RunAsync("install", "--name", "插件源站")).ExitCode);
        var feed = Path.Combine(DataDirectory, "feed");
        var (_, version) = await PackSampleAsync(feed);
        await PackUpdatableAsync(feed, UpdatableId, Older);
        await PackUpdatableAsync(feed, UpdatableId, Newer);

        // CliRuntime.Create 的配置里有环境变量，Plugins 节就是从那里绑定的
        Environment.SetEnvironmentVariable("Plugins__Sources__0__Name", "local");
        Environment.SetEnvironmentVariable("Plugins__Sources__0__Url", feed);
        try
        {
            // —— 步骤：一个目录就是一个插件源：列源、搜索、按包 ID 安装并启用、重装覆盖、不存在的包 ——
            Assert.Contains($"  local  {feed}", (await RunAsync("plugin", "sources")).Output, StringComparison.Ordinal);

            var search = await RunAsync("plugin", "search", "hello");
            Assert.Equal(0, search.ExitCode);
            Assert.Contains($"  {SamplePackageId} {version}", search.Output, StringComparison.Ordinal);
            Assert.Contains("(local)", search.Output, StringComparison.Ordinal);
            Assert.Contains("没有找到", (await RunAsync("plugin", "search", "不存在的关键词")).Output, StringComparison.Ordinal);

            var install = await RunAsync("plugin", "install", SamplePackageId, "--enable");
            Assert.Equal(0, install.ExitCode);
            Assert.Contains($"已安装 {SampleId} {version}", install.Output, StringComparison.Ordinal);
            Assert.Contains($"已启用 {SampleId}", install.Output, StringComparison.Ordinal);
            Assert.Contains("来源 local", (await RunAsync("plugin", "installed")).Output, StringComparison.Ordinal);

            var again = await RunAsync("plugin", "install", SamplePackageId);
            Assert.Equal(0, again.ExitCode);
            Assert.Contains("（覆盖了已有插件）", again.Output, StringComparison.Ordinal);
            Assert.Contains("继续保持启用", again.Output, StringComparison.Ordinal);

            var unknown = await RunAsync("plugin", "install", "Acme.Missing");
            Assert.Equal(1, unknown.ExitCode);
            Assert.Contains("[错误] not-found", unknown.Error, StringComparison.Ordinal);

            // —— 步骤：停用示例插件：可更新的测试插件借的是同一个程序集（同一个 JS 应用页地址 /admin/hello），两个不能同时启用 ——
            Assert.Contains($"已停用 {SampleId}", (await RunAsync("plugin", "disable", SampleId)).Output, StringComparison.Ordinal);

            // —— 步骤：装旧版本并启用（--version 指定，否则取最新稳定版）；没查过源时没有更新 ——
            var installed = await RunAsync("plugin", "install", UpdatableId, "--version", Older, "--enable");
            Assert.Equal(0, installed.ExitCode);
            Assert.Contains($"已启用 {UpdatableId}", installed.Output, StringComparison.Ordinal);

            Assert.Contains("没有记录到可用的更新", (await RunAsync("plugin", "updates")).Output, StringComparison.Ordinal);

            // —— 步骤：--check 查一遍源：列出 1.0.0 → 1.1.0 ——
            var checkedUpdates = await RunAsync("plugin", "updates", "--check");
            Assert.Equal(0, checkedUpdates.ExitCode);
            Assert.Contains("可用更新 1 个：", checkedUpdates.Output, StringComparison.Ordinal);
            Assert.Contains($"  {UpdatableId} {Older} → {Newer}  （local）", checkedUpdates.Output, StringComparison.Ordinal);

            // —— 步骤：更新（不给 --version 取源上最新），再回滚 ——
            var updated = await RunAsync("plugin", "update", UpdatableId);
            Assert.Equal(0, updated.ExitCode);
            Assert.Contains($"已更新 {UpdatableId}：{Older} → {Newer}", updated.Output, StringComparison.Ordinal);
            Assert.Contains($"[启用] {UpdatableId} {Newer}", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);

            var rolled = await RunAsync("plugin", "rollback", UpdatableId);
            Assert.Equal(0, rolled.ExitCode);
            Assert.Contains($"已回滚 {UpdatableId}：{Newer} → {Older}", rolled.Output, StringComparison.Ordinal);
            Assert.Contains($"[启用] {UpdatableId} {Older}", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);

            // —— 步骤：版本不合法先挡下来 ——
            var badVersion = await RunAsync("plugin", "update", UpdatableId, "--version", "一点零");
            Assert.Equal(1, badVersion.ExitCode);
            Assert.Contains("不是合法的语义化版本", badVersion.Error, StringComparison.Ordinal);

            // —— 步骤：自动更新：要给 --on 或 --off ——
            var neither = await RunAsync("plugin", "auto-update", UpdatableId);
            Assert.Equal(1, neither.ExitCode);
            Assert.Contains("要给 --on 或 --off 之一", neither.Error, StringComparison.Ordinal);
            Assert.Contains($"插件 {UpdatableId} 的自动更新已开启", (await RunAsync("plugin", "auto-update", UpdatableId, "--on")).Output, StringComparison.Ordinal);
            Assert.Contains($"插件 {UpdatableId} 的自动更新已关闭", (await RunAsync("plugin", "auto-update", UpdatableId, "--off")).Output, StringComparison.Ordinal);
            Assert.Equal(1, (await RunAsync("plugin", "auto-update", "netpress.tests.nope", "--on")).ExitCode);

            // —— 步骤：手动熔断：从描述里拿掉；diagnostics 里看得到暂停记录 ——
            var suspended = await RunAsync("plugin", "suspend", UpdatableId, "--reason", "冒烟时出错");
            Assert.Equal(0, suspended.ExitCode);
            Assert.Contains($"已熔断 {UpdatableId}：冒烟时出错", suspended.Output, StringComparison.Ordinal);
            Assert.Contains($"[停用] {UpdatableId} {Older}", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);

            var diagnostics = await RunAsync("diagnostics");
            Assert.Equal(0, diagnostics.ExitCode);
            Assert.Contains("Shell 版本 ", diagnostics.Output, StringComparison.Ordinal);
            Assert.Contains("构建步骤：", diagnostics.Output, StringComparison.Ordinal);
            Assert.Contains("钩子处理器 ", diagnostics.Output, StringComparison.Ordinal);
            Assert.Contains($"  [暂停] {UpdatableId} {Older}", diagnostics.Output, StringComparison.Ordinal);
            Assert.Contains("冒烟时出错", diagnostics.Output, StringComparison.Ordinal);
            Assert.Contains("加载器：已加载 ", diagnostics.Output, StringComparison.Ordinal);
            Assert.Contains("可用更新 ", diagnostics.Output, StringComparison.Ordinal);

            // —— 步骤：恢复：加回描述；再恢复一次就没有暂停记录了 ——
            var resumed = await RunAsync("plugin", "resume", UpdatableId);
            Assert.Equal(0, resumed.ExitCode);
            Assert.Contains($"已恢复 {UpdatableId}", resumed.Output, StringComparison.Ordinal);
            Assert.Contains($"[启用] {UpdatableId} {Older}", (await RunAsync("plugin", "list")).Output, StringComparison.Ordinal);
            var notSuspended = await RunAsync("plugin", "resume", UpdatableId);
            Assert.Equal(1, notSuspended.ExitCode);
            Assert.Contains("没有被熔断", notSuspended.Error, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Plugins__Sources__0__Name", null);
            Environment.SetEnvironmentVariable("Plugins__Sources__0__Url", null);
        }
    }

    public void Dispose() => _site.Dispose();

    private string ConnectionString => $"Data Source={Path.Combine(DataDirectory, "netpress.db")}";

    /// <summary>示例插件的清单（构建时版本号会被改写，不能写死）。</summary>
    private static async Task<string> ReadSampleManifestAsync()
    {
        var sample = SampleDirectory;
        Assert.True(File.Exists(Path.Combine(sample, "plugin.json")), $"示例插件尚未编译：{sample}");
        return await File.ReadAllTextAsync(Path.Combine(sample, "plugin.json"), Ct);
    }

    /// <summary>
    /// 用示例插件的程序集拼一个换了 ID（可带一条必需依赖）的包：依赖检查只看清单，不看代码。
    /// 被依赖者用 HelloHooks，依赖者换另一个示例插件——同一个入口类当两个插件同时启用会撞上全站唯一的登记
    /// （HelloHooks 的 JS 应用页地址 <c>/admin/hello</c>）。
    /// </summary>
    /// <param name="directory">放包的目录。</param>
    /// <param name="pluginId">清单里的插件 ID。</param>
    /// <param name="dependsOn">必需依赖的插件 ID；<see langword="null"/> 为不依赖别人。</param>
    /// <returns>包路径与版本。</returns>
    private static async Task<(string Path, string Version)> PackVariantAsync(string directory, string pluginId, string? dependsOn)
    {
        var source = SampleDirectoryOf(dependsOn is null ? SamplePackageId : DependentPackageId);
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(source, "plugin.json"), Ct))!.AsObject();
        manifest["id"] = pluginId;
        manifest["name"] = pluginId;
        if (dependsOn is not null)
        {
            manifest["dependencies"] = new JsonObject { [dependsOn] = ">=0.1.0" };
        }

        var version = manifest["version"]!.GetValue<string>();
        var assemblyFile = manifest["assembly"]!.GetValue<string>();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{pluginId}.{version}.nupkg");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            await WriteEntryAsync(zip, "plugin.json", manifest.ToJsonString());
            zip.CreateEntryFromFile(Path.Combine(source, assemblyFile), $"lib/net10.0/{assemblyFile}");
        }

        return (path, version);
    }

    private async Task<int> CountDocumentsAsync()
    {
        await using var services = new ServiceCollection().AddNetPressData(new SqliteDatabaseProvider(), ConnectionString).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        // 只数示例插件的：审计模块也往文档存储里存它自己的快照
        return await scope.ServiceProvider.GetRequiredService<NetPressDbContext>().Documents.CountAsync(d => d.PluginId == SampleId, Ct);
    }

    private static async Task<(string Path, string Version)> PackSampleAsync(string directory)
    {
        var manifest = await ReadSampleManifestAsync();
        using var document = JsonDocument.Parse(manifest);
        var version = document.RootElement.GetProperty("version").GetString()!;

        // 最小的 nupkg：根 plugin.json（安装器要的）+ nuspec（本地目录当插件源时 NuGet 要的）+ lib/{tfm}/主程序集
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{SamplePackageId}.{version}.nupkg");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            await WriteEntryAsync(zip, "plugin.json", manifest);
            await WriteEntryAsync(zip, $"{SamplePackageId}.nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
                  <metadata>
                    <id>{SamplePackageId}</id>
                    <version>{version}</version>
                    <description>HelloHooks 示例插件</description>
                    <authors>NetPress</authors>
                  </metadata>
                </package>
                """);
            zip.CreateEntryFromFile(Path.Combine(SampleDirectory, $"{SamplePackageId}.dll"), $"lib/net10.0/{SamplePackageId}.dll");
        }

        return (path, version);
    }

    /// <summary>
    /// 把示例插件的程序集打成「插件 ID = 包 ID」的某个版本（清单与 nuspec 的 ID、版本都按参数写），放进本地目录插件源：
    /// 内核查新版本时拿插件 ID 当包 ID 去源上找，所以两者必须一致。
    /// </summary>
    /// <param name="directory">插件源目录。</param>
    /// <param name="pluginId">插件 ID（也是包 ID）。</param>
    /// <param name="version">版本。</param>
    /// <returns>包路径。</returns>
    private static async Task<string> PackUpdatableAsync(string directory, string pluginId, string version)
    {
        var manifest = JsonNode.Parse(await ReadSampleManifestAsync())!.AsObject();
        manifest["id"] = pluginId;
        manifest["name"] = "可更新的测试插件";
        manifest["version"] = version;

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{pluginId}.{version}.nupkg");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            await WriteEntryAsync(zip, "plugin.json", manifest.ToJsonString());
            await WriteEntryAsync(zip, $"{pluginId}.nuspec", $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd">
                  <metadata>
                    <id>{pluginId}</id>
                    <version>{version}</version>
                    <description>可更新的测试插件</description>
                    <authors>NetPress</authors>
                  </metadata>
                </package>
                """);
            zip.CreateEntryFromFile(Path.Combine(SampleDirectory, $"{SamplePackageId}.dll"), $"lib/net10.0/{SamplePackageId}.dll");
        }

        return path;
    }

    private static async Task WriteEntryAsync(ZipArchive zip, string name, string content)
    {
        await using var stream = zip.CreateEntry(name).Open();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(content);
    }

    private Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args) => _site.RunAsync(args);
}
