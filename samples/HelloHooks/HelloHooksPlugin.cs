using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Admin;
using NetPress.Contents;
using NetPress.Documents;
using NetPress.Shells;

namespace NetPress.Samples.HelloHooks;

/// <summary>插件文档存储里的一条问候：文章发布时记一条，不用自己建表。</summary>
public sealed class Greeting
{
    /// <summary>被问候的标题。源生成的反序列化用 <c>set</c>（<c>init</c> 会让缺省值变 <see langword="null"/>）。</summary>
    public string Name { get; set; } = "";

    /// <summary>记下的时间（UTC）。</summary>
    public DateTime At { get; set; }
}

/// <summary>
/// 最小的示例插件，也是阶段 2 的验收用例：用 Filter 给所有标题加「✦」、文章发布时用 Action 记日志、
/// Shell 就绪时记日志。停用后不重启进程，标题恢复原样。
/// </summary>
/// <remarks>
/// 文章发布时还顺手往插件文档存储里写一条 <see cref="Greeting"/>（第 3 级的「小型 JSON 表」：不建表、不写迁移，
/// 按（插件, 集合, 键）存 JSON，声明的索引字段可以查），再按索引字段查回来——插件数据能力里最轻的一档。
/// </remarks>
public sealed partial class HelloHooksPlugin : Plugin
{
    /// <summary>问候所在的集合。</summary>
    public const string GreetingCollection = "greetings";

    /// <summary>问候上声明的索引字段（<see cref="Greeting.Name"/>）。</summary>
    public const string NameIndex = "name";

    /// <summary>JS 应用页「问候」的地址。</summary>
    public const string PageUrl = "/admin/hello";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);

        // 文档存储：序列化必须用源生成的 JsonTypeInfo（插件里不走反射），最多声明三个索引字段
        _ = services.AddDocumentStore(context, HelloHooksJsonContext.Default.Greeting, static indexes => indexes.Add(NameIndex, static g => g.Name));
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);

        // 1. 同步 Filter：输出标题时加后缀。ID 自动加插件前缀，成为 netpress.samples.hello-hooks.suffix
        shell.Hooks.Filter(ContentHooks.Title, static (title, _) => title + " ✦", id: "suffix");

        // 2. Action：文章发布时记日志，并往文档存储里写一条问候再查回来；ctx 提供请求作用域的服务
        shell.Hooks.On(ContentHooks.Published.For("post"), static async (e, ctx) =>
        {
            var logger = ctx.Services.GetRequiredService<ILogger<HelloHooksPlugin>>();
            Log.Published(logger, e.Content.Id, e.Content.Title);

            var greetings = ctx.Services.GetRequiredService<IDocumentStore<Greeting>>();
            var greeting = new Greeting { Name = e.Content.Title, At = ctx.Services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime };
            await greetings.SaveAsync(GreetingCollection, KeyFor(e.Content.Id), greeting, ctx.CancellationToken);

            // 读回来：按声明的索引字段查，证明这条确实落下去了
            var found = await greetings.QueryAsync(GreetingCollection, new DocumentQuery { Field = NameIndex, EqualTo = greeting.Name }, ctx.CancellationToken);
            Log.Greeted(logger, greeting.Name, found.Count);
        }, id: "log-publish");

        // 3. Shell 生命周期
        shell.Hooks.On(ShellHooks.Ready, static (e, ctx) =>
        {
            var logger = ctx.Services.GetRequiredService<ILogger<HelloHooksPlugin>>();
            Log.Ready(logger, e.Descriptor.Version);
            return ValueTask.CompletedTask;
        }, id: "log-ready");

        // 4. JS 应用页：后台只出外壳、标题与一个挂载点，页面本体是插件 wwwroot 下的 ES 模块
        //（没登记能力，登录就能打开；react 由后台的 import map 提供）
        shell.Admin.Pages.Module(PageUrl, "问候", "admin/hello.js");
        shell.Admin.Menu.Add("hello-hooks", "问候", PageUrl, icon: "comments", group: AdminMenuGroups.Manage, order: 90);
    }

    /// <summary>一条内容对应的问候键。</summary>
    /// <param name="contentId">内容 ID。</param>
    /// <returns>键。</returns>
    public static string KeyFor(long contentId) => "post-" + contentId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>日志用 LoggerMessage 源生成，不在热点路径装箱参数。</summary>
    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "HelloHooks 已就绪，描述版本 {Version}")]
        public static partial void Ready(ILogger logger, long version);

        [LoggerMessage(Level = LogLevel.Information, Message = "HelloHooks：文章 {Id}「{Title}」已发布")]
        public static partial void Published(ILogger logger, long id, string title);

        [LoggerMessage(Level = LogLevel.Information, Message = "HelloHooks：问候「{Name}」已记下，同名共 {Count} 条")]
        public static partial void Greeted(ILogger logger, string name, int count);
    }
}

/// <summary>文档的 JSON 源生成上下文（不走反射，可裁剪、可 AOT）。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Greeting))]
internal sealed partial class HelloHooksJsonContext : JsonSerializerContext;
