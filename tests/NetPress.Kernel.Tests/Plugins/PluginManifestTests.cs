using NetPress.Plugins;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 插件清单：方案文档里的示例清单按快照解析；合法清单允许注释与尾随逗号、导出与替换声明通过、可从流读取；
/// 不合法的 ID 被拒绝；清单错误一次全部报出（自依赖、缺必填、exports 必须是程序集简单名且不能导出主程序集与宿主共享程序集、replaces 必须是类型全名）。
/// </summary>
public sealed class PluginManifestTests
{
    private const string Example = """
        {
          "$schema": "https://netpress.dev/schemas/plugin.v1.json",
          "id": "acme.events",
          "name": "活动",
          "version": "1.2.0",
          "description": "发布和管理线下活动，支持报名。",
          "authors": [ "Acme" ],
          "license": "MIT",
          "homepage": "https://acme.example/events",
          "requires": { "netpress": ">=1.0.0 <2.0.0" },
          "dependencies": { "netpress.seo": "^1.2.0" },
          "optionalDependencies": { "netpress.search": "^1.0.0" },
          "conflicts": { "other.events": "*" },
          "assembly": "Acme.Events.dll",
          "exports": [ "Acme.Events.Contracts" ],
          "replaces": [],
          "permissions": [ "sdk:http.outbound", "sdk:db.schema", "sdk:jobs", "sdk:files.write" ],
          "textDomain": "acme.events",
          "category": "content"
        }
        """;

    [Fact]
    public async Task 解析方案文档里的示例清单()
    {
        var manifest = PluginManifest.Parse(Example);

        await Verify(manifest);
    }

    [Fact]
    public async Task 合法清单允许注释尾随逗号导出与替换并可从流读取()
    {
        // —— 步骤：允许注释与尾随逗号 ——
        var manifest = PluginManifest.Parse("""
            {
              // 注释
              "id": "acme.sample",
              "name": "示例",
              "version": "0.1.0",
              "assembly": "Acme.Sample.dll",
            }
            """);

        Assert.Equal("acme.sample", manifest.Id);
        Assert.Empty(manifest.Dependencies);
        Assert.Empty(manifest.Permissions);

        // —— 步骤：合法的导出与替换通过 ——
        var exporting = PluginManifest.Parse("""
            {
              "id": "acme.events",
              "name": "x",
              "version": "1.0.0",
              "assembly": "Acme.Events.dll",
              "exports": [ "Acme.Events.Contracts" ],
              "replaces": [ "NetPress.Contents.IContentStore" ]
            }
            """);

        Assert.Equal(["Acme.Events.Contracts"], exporting.Exports);
        Assert.Equal(["NetPress.Contents.IContentStore"], exporting.Replaces);

        // —— 步骤：从流读取 ——
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Example));

        var loaded = await PluginManifest.LoadAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal("acme.events", loaded.Id);
        Assert.Equal(["sdk:http.outbound", "sdk:db.schema", "sdk:jobs", "sdk:files.write"], loaded.Permissions);
    }

    [Theory]
    [InlineData("Acme.Sample")]
    [InlineData("acme")]
    [InlineData("acme..sample")]
    [InlineData("acme.1sample")]
    [InlineData("acme sample")]
    public void 不合法的ID被拒绝(string id)
    {
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse($$"""
            { "id": "{{id}}", "name": "x", "version": "1.0.0", "assembly": "x.dll" }
            """));

        Assert.Contains(ex.Errors, static e => e.Contains("id", StringComparison.Ordinal));
    }

    [Fact]
    public void 清单错误一次报出并各有说法()
    {
        // —— 步骤：全部问题一次报出 ——
        var all = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "bad", "name": " ", "version": "not-a-version", "assembly": "x.exe", "dependencies": { "also-bad": "*" } }
            """));

        Assert.Equal(5, all.Errors.Count);

        // —— 步骤：不能依赖（冲突）自己 ——
        var self = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.sample", "name": "x", "version": "1.0.0", "assembly": "x.dll", "conflicts": { "acme.sample": "*" } }
            """));

        Assert.Single(self.Errors);

        // —— 步骤：缺少必填字段是清单错误 ——
        var incomplete = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "id": "acme.sample" }"""));

        Assert.Contains("JSON", incomplete.Message, StringComparison.Ordinal);

        // —— 步骤：exports 写的是程序集名，不是文件名：带 .dll 就说明把包里的条目名抄过来了 ——
        var fileName = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "exports": [ "Acme.Events.Contracts.dll" ] }
            """));

        Assert.Contains(fileName.Errors, static e => e.Contains("exports", StringComparison.Ordinal));

        // —— 步骤：导出主程序集等于把整个插件暴露给依赖方，契约要放到单独的程序集里 ——
        var main = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "exports": [ "Acme.Events" ] }
            """));

        Assert.Contains("主程序集", Assert.Single(main.Errors), StringComparison.Ordinal);

        // —— 步骤：宿主的共享程序集不能导出 ——
        var shared = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "exports": [ "NetPress.Sdk" ] }
            """));

        Assert.Contains("共享程序集", Assert.Single(shared.Errors), StringComparison.Ordinal);

        // —— 步骤：替换声明必须是类型全名 ——
        var replaces = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "replaces": [ "Foo" ] }
            """));

        Assert.Contains("replaces", Assert.Single(replaces.Errors), StringComparison.Ordinal);
    }
}
