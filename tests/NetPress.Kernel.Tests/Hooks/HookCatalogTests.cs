using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Kernel.Hooks;
using NetPress.Kernel.Reflection;

namespace NetPress.Kernel.Tests.Hooks;

/// <summary>
/// 钩子目录（42 第 1 周）：扫描 SDK 得到全部钩子——每个都有说明、名字不重复、种类与类型对、带键钩子算一条（槽位不另列）、
/// 「相当于 / 近似」解析出 WordPress 名；XML 注释的成员 ID 对方法、泛型方法、扩展方法都能对上。
/// </summary>
public sealed class HookCatalogTests
{
    [Fact]
    public void SDK的钩子目录齐全且类型与说明都对()
    {
        _ = ContentHooks.Saved.For("post");   // 槽位不是声明出来的钩子，不进目录
        var hooks = HookCatalog.Sdk();

        Assert.True(hooks.Count >= 60, $"只扫到 {hooks.Count} 个钩子");
        Assert.Empty(hooks.Where(static h => h.Summary.Length == 0).Select(static h => h.Name));
        Assert.Equal(hooks.Count, hooks.Select(static h => h.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(hooks.Select(static h => h.Name).Order(StringComparer.Ordinal), hooks.Select(static h => h.Name));

        var saved = Assert.Single(hooks, static h => h.Name == "content.saved");
        Assert.Equal((HookKind.Action, true, "ContentSaved", null, "ContentHooks", "Saved", "NetPress.Sdk"), (saved.Kind, saved.Keyed, saved.Args, saved.Value, saved.Owner, saved.Field, saved.Assembly));
        Assert.Equal(["save_post"], saved.WordPress);
        Assert.Same(ContentHooks.Saved, saved.Key);

        var title = Assert.Single(hooks, static h => h.Name == "content.title");
        Assert.Equal((HookKind.Filter, "string", "ContentRef"), (title.Kind, title.Value, title.Args));

        var intercept = Assert.Single(hooks, static h => h.Name == "request.intercept");
        Assert.Equal((HookKind.Takeover, false, "RequestResolved", "IResult"), (intercept.Kind, intercept.Keyed, intercept.Args, intercept.Result));
        Assert.Equal(["template_redirect"], intercept.WordPress);

        Assert.Equal(HookKind.AsyncFilter, Assert.Single(hooks, static h => h.Name == "render.head").Kind);
        Assert.Equal(["wp_loaded"], Assert.Single(hooks, static h => h.Name == "shell.ready").WordPress);   // 「近似 `wp_loaded`」
        Assert.Equal(["wp", "template_redirect"], Assert.Single(hooks, static h => h.Name == "request.resolved").WordPress);

        // 成员 ID：普通方法、泛型方法、扩展方法都对得上编译器生成的 XML
        Assert.NotEmpty(XmlDocs.Summary(typeof(IContentStore).GetMethod(nameof(IContentStore.SaveAsync))!));
        Assert.NotEmpty(XmlDocs.Summary(typeof(IShellBuilder).GetMethod(nameof(IShellBuilder.AddRegistry))!));
        Assert.NotEmpty(XmlDocs.Summary(typeof(BlockRegistryExtensions).GetMethods().First(static m => m.Name == "Add")));
        Assert.Equal("M:NetPress.IShellBuilder.AddRegistry``1(``0)", XmlDocs.Id(typeof(IShellBuilder).GetMethod(nameof(IShellBuilder.AddRegistry))!));
        Assert.Equal("IReadOnlyDictionary<string, IReadOnlyList<long>>", TypeNames.Of(typeof(IReadOnlyDictionary<string, IReadOnlyList<long>>)));
        Assert.Equal("long?", TypeNames.Of(typeof(long?)));
    }
}
