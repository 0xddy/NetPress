using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Data;
using NetPress.Data.Sqlite;

namespace NetPress.Cli.Tests;

public sealed class CliTests : IDisposable
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "netpress-tests", $"cli-{Guid.NewGuid():N}");

    /// <summary>仓库根：themes/ 与 appsettings 的起点（测试进程的工作目录是 artifacts/bin/…）。</summary>
    private static string RepositoryRoot { get; } = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(CliTests).Assembly.Location)!, "..", "..", "..", ".."));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 安装创建内容启停插件切换主题()
    {
        var install = await RunAsync("install", "--name", "命令行站", "--url", "https://cli.test/", "--description", "副标题", "--admin-user", "admin", "--admin-email", "admin@cli.test", "--admin-password", "admin-pass-1");
        Assert.Equal(0, install.ExitCode);
        Assert.Contains("已执行 9 个迁移", install.Output, StringComparison.Ordinal);
        Assert.Contains("核心角色：administrator, editor, author, contributor, subscriber", install.Output, StringComparison.Ordinal);
        Assert.Contains("管理员 admin 已创建（#1）", install.Output, StringComparison.Ordinal);
        Assert.Contains("已安装：命令行站（https://cli.test，zh-CN，Asia/Shanghai）", install.Output, StringComparison.Ordinal);
        Assert.Contains("站点描述版本 1：主题 aurora，插件 netpress.comments", install.Output, StringComparison.Ordinal);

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
        Assert.Contains("已创建 category 术语 #1「技术」，slug tech，地址 /category/tech", term.Output, StringComparison.Ordinal);
        var child = await RunAsync("term", "create", "--taxonomy", "category", "--name", "dotnet", "--parent", "tech");
        Assert.Equal(0, child.ExitCode);
        Assert.Contains("术语 #2「dotnet」", child.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("term", "create", "--taxonomy", "tag", "--name", "x", "--parent", "tech")).ExitCode);
        Assert.Equal(1, (await RunAsync("term", "create", "--taxonomy", "nope", "--name", "x")).ExitCode);

        var missingTerm = await RunAsync("content", "create", "--title", "带术语", "--status", "published", "--term", "category=dotnet", "--term", "tag=nope");
        Assert.Equal(1, missingTerm.ExitCode);
        Assert.Contains("分类法 tag 里没有 slug 为 nope 的术语", missingTerm.Error, StringComparison.Ordinal);
        var tagged = await RunAsync("content", "create", "--title", "带术语", "--status", "published", "--term", "category=dotnet");
        Assert.Equal(0, tagged.ExitCode);
        Assert.Contains("已创建 post #3「带术语」", tagged.Output, StringComparison.Ordinal);

        var pixel = Path.Combine(_dataDirectory, "pixel.png");
        await File.WriteAllBytesAsync(pixel, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="), Ct);
        var upload = await RunAsync("media", "upload", pixel, "--alt", "像素");
        Assert.Equal(0, upload.ExitCode);
        Assert.Contains("已上传媒体 #4「pixel」：image/png，", upload.Output, StringComparison.Ordinal);
        Assert.Contains("，1×1，地址 /media/", upload.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("media", "upload", Path.Combine(_dataDirectory, "missing.png"))).ExitCode);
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
        Assert.Contains("      #3 技术 → term #1", menuList.Output, StringComparison.Ordinal);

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
        Assert.Contains("入队了 1 个周期任务，执行了 2 个任务", run.Output, StringComparison.Ordinal);
        var reindexed = await RunAsync("job", "list", "--type", "content.reindex-fields");
        Assert.Contains("#1 content.reindex-fields succeeded 尝试 1/3", reindexed.Output, StringComparison.Ordinal);
        Assert.Contains("任务 #1（content.reindex-fields）状态：pending", (await RunAsync("job", "retry", "1")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("job", "retry", "99")).ExitCode);
        Assert.Equal(1, (await RunAsync("job", "list", "--status", "weird")).ExitCode);

        var token = await RunAsync("token", "create", "--user", "admin", "--name", "ci", "--scope", "content:post:create");
        Assert.Equal(0, token.ExitCode);
        Assert.Contains("已为 admin 创建令牌 #1「ci」，能力：content:post:create", token.Output, StringComparison.Ordinal);
        Assert.Contains("np_", token.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("token", "create", "--user", "nobody", "--name", "x")).ExitCode);
        Assert.Contains("admin 的令牌 1 个", (await RunAsync("token", "list", "--user", "admin")).Output, StringComparison.Ordinal);
        Assert.Contains("已吊销令牌 #1", (await RunAsync("token", "revoke", "1")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("token", "revoke", "1")).ExitCode);

        var terms = await RunAsync("term", "list", "--taxonomy", "category");
        Assert.Equal(0, terms.ExitCode);
        Assert.Contains("category（分类，分层，2 个）", terms.Output, StringComparison.Ordinal);
        Assert.Contains("  #2 dotnet (dotnet) 内容 1，父 #1", terms.Output, StringComparison.Ordinal);
        Assert.Contains("  #1 技术 (tech) 内容 0", terms.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("term", "list", "--taxonomy", "nope")).ExitCode);

        var list = await RunAsync("plugin", "list");
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("描述版本 1，主题 aurora，插件 8 个", list.Output, StringComparison.Ordinal);
        Assert.Contains("[启用] netpress.seo", list.Output, StringComparison.Ordinal);

        var disable = await RunAsync("plugin", "disable", "netpress.seo");
        Assert.Equal(0, disable.ExitCode);
        Assert.Contains("已停用 netpress.seo；描述版本 2，主题 aurora，插件 7 个", disable.Output, StringComparison.Ordinal);

        var dependency = await RunAsync("plugin", "disable", "netpress.posts");
        Assert.Equal(1, dependency.ExitCode);
        Assert.Contains("插件 netpress.comments", dependency.Error, StringComparison.Ordinal);
        Assert.Contains("站点描述未改动", dependency.Error, StringComparison.Ordinal);

        var unknown = await RunAsync("plugin", "enable", "acme.missing");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("没有安装", unknown.Error, StringComparison.Ordinal);

        var enable = await RunAsync("plugin", "enable", "netpress.seo");
        Assert.Equal(0, enable.ExitCode);
        Assert.Contains("描述版本 3", enable.Output, StringComparison.Ordinal);

        var themes = await RunAsync("theme", "list");
        Assert.Equal(0, themes.ExitCode);
        Assert.Contains("[当前] aurora", themes.Output, StringComparison.Ordinal);
        Assert.Contains("[    ] starter", themes.Output, StringComparison.Ordinal);

        var setTemplate = await RunAsync("theme", "template", "set", "--theme", "aurora", "--path", "templates/single.liquid", "--content", "{% layout 'base' %}<p class=\"cli-override\">{{ content.title | raw }}</p>");
        Assert.Equal(0, setTemplate.ExitCode);
        Assert.Contains("已保存 aurora 的覆盖 templates/single.liquid；提示：用了 raw 过滤器", setTemplate.Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "template", "set", "--theme", "aurora", "--path", "templates/bad.liquid", "--content", "{% if %}")).ExitCode);
        Assert.Equal(1, (await RunAsync("theme", "template", "set", "--theme", "aurora", "--path", "../etc/x.liquid", "--content", "x")).ExitCode);
        Assert.Contains("主题 aurora 的模板覆盖 1 个", (await RunAsync("theme", "template", "list", "--theme", "aurora")).Output, StringComparison.Ordinal);
        Assert.Contains("cli-override", (await RunAsync("theme", "template", "get", "--theme", "aurora", "--path", "templates/single.liquid")).Output, StringComparison.Ordinal);
        Assert.Contains("已删除覆盖 templates/single.liquid", (await RunAsync("theme", "template", "reset", "--theme", "aurora", "--path", "templates/single.liquid")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "template", "reset", "--theme", "aurora", "--path", "templates/single.liquid")).ExitCode);
        var setRegion = await RunAsync("theme", "region", "set", "--theme", "aurora", "--region", "footer-widgets", "--text", "页脚小工具");
        Assert.Equal(0, setRegion.ExitCode);
        Assert.Contains("已保存 aurora 的区域 footer-widgets（1 个区块）", setRegion.Output, StringComparison.Ordinal);
        Assert.Contains("core/paragraph", (await RunAsync("theme", "region", "get", "--theme", "aurora", "--region", "footer-widgets")).Output, StringComparison.Ordinal);
        Assert.Contains("已清空区域 footer-widgets", (await RunAsync("theme", "region", "reset", "--theme", "aurora", "--region", "footer-widgets")).Output, StringComparison.Ordinal);

        var optionList = await RunAsync("theme", "option", "list", "--theme", "aurora");
        Assert.Equal(0, optionList.ExitCode);
        Assert.Contains("主题 aurora 的选项 7 项", optionList.Output, StringComparison.Ordinal);
        Assert.Contains("showAuthorBox（boolean，文章底部显示作者，分组 文章）= true", optionList.Output, StringComparison.Ordinal);
        Assert.Contains("已设置 aurora 的选项 showAuthorBox = false", (await RunAsync("theme", "option", "set", "--theme", "aurora", "--name", "showAuthorBox", "--value", "false")).Output, StringComparison.Ordinal);
        Assert.Contains("已设置 aurora 的选项 heroText = \"你好\"", (await RunAsync("theme", "option", "set", "--theme", "aurora", "--name", "heroText", "--value", "你好")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "option", "set", "--theme", "aurora", "--name", "listStyle", "--value", "grid")).ExitCode);
        Assert.Equal(1, (await RunAsync("theme", "option", "set", "--theme", "aurora", "--name", "nope", "--value", "1")).ExitCode);
        var variations = await RunAsync("theme", "variation", "list", "--theme", "aurora");
        Assert.Contains("主题 aurora 的风格变体 1 个", variations.Output, StringComparison.Ordinal);
        Assert.Contains("[    ] dark 深色", variations.Output, StringComparison.Ordinal);
        Assert.Contains("已切换 aurora 的风格变体为 dark", (await RunAsync("theme", "variation", "use", "--theme", "aurora", "--id", "dark")).Output, StringComparison.Ordinal);
        Assert.Contains("[当前] dark 深色", (await RunAsync("theme", "variation", "list", "--theme", "aurora")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "variation", "use", "--theme", "aurora", "--id", "nope")).ExitCode);
        Assert.Contains("已切换 aurora 的风格变体为 （默认）", (await RunAsync("theme", "variation", "use", "--theme", "aurora")).Output, StringComparison.Ordinal);
        var stylesFile = Path.Combine(_dataDirectory, "styles.json");
        await File.WriteAllTextAsync(stylesFile, """{ "settings": { "color": { "palette": [ { "slug": "primary", "value": "#ff0000" } ] } } }""", Ct);
        Assert.Contains("已保存 aurora 的用户全局样式", (await RunAsync("theme", "styles", "set", "--theme", "aurora", "--file", stylesFile)).Output, StringComparison.Ordinal);
        Assert.Contains("#ff0000", (await RunAsync("theme", "styles", "get", "--theme", "aurora")).Output, StringComparison.Ordinal);
        Assert.Contains("已清除 aurora 的用户全局样式", (await RunAsync("theme", "styles", "reset", "--theme", "aurora")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RunAsync("theme", "styles", "get", "--theme", "aurora")).ExitCode);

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
        Assert.Equal(3, await db.MenuItems.CountAsync(Ct));
        Assert.Equal(2, await db.Terms.CountAsync(Ct));
        Assert.Equal(2, await db.Users.CountAsync(Ct));
        Assert.Equal(5, await db.Roles.CountAsync(Ct));
        Assert.Equal("命令行站", (await db.Sites.SingleAsync(Ct)).Name);
    }

    [Fact]
    public async Task 未安装时也能列插件与主题()
    {
        var list = await RunAsync("plugin", "list");
        Assert.Equal(0, list.ExitCode);
        Assert.Contains("站点尚未安装", list.Output, StringComparison.Ordinal);
        Assert.Contains("[启用] netpress.posts", list.Output, StringComparison.Ordinal);

        var help = await RunAsync("--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("install", help.Output, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_dataDirectory))
            {
                Directory.Delete(_dataDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // 留给系统临时目录清理
        }
    }

    private string ConnectionString => $"Data Source={Path.Combine(_dataDirectory, "netpress.db")}";

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await CliApp.RunAsync(["--data-directory", _dataDirectory, .. args], output, error, RepositoryRoot, Ct);
        return (exitCode, output.ToString(), error.ToString());
    }
}
