using NetPress.Plugins;

namespace NetPress.Kernel.Tests.Plugins;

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
    public void 允许注释与尾随逗号()
    {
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
    public void 全部问题一次报出()
    {
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "bad", "name": " ", "version": "not-a-version", "assembly": "x.exe", "dependencies": { "also-bad": "*" } }
            """));

        Assert.Equal(5, ex.Errors.Count);
    }

    [Fact]
    public void 不能依赖自己()
    {
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.sample", "name": "x", "version": "1.0.0", "assembly": "x.dll", "conflicts": { "acme.sample": "*" } }
            """));

        Assert.Single(ex.Errors);
    }

    [Fact]
    public void 缺少必填字段是清单错误()
    {
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "id": "acme.sample" }"""));

        Assert.Contains("JSON", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 导出的必须是程序集简单名()
    {
        // exports 写的是程序集名，不是文件名：带 .dll 就说明把包里的条目名抄过来了
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "exports": [ "Acme.Events.Contracts.dll" ] }
            """));

        Assert.Contains(ex.Errors, static e => e.Contains("exports", StringComparison.Ordinal));
    }

    [Fact]
    public void 主程序集不能导出()
    {
        // 导出主程序集等于把整个插件暴露给依赖方，契约要放到单独的程序集里
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "exports": [ "Acme.Events" ] }
            """));

        Assert.Contains("主程序集", Assert.Single(ex.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void 宿主的共享程序集不能导出()
    {
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "exports": [ "NetPress.Sdk" ] }
            """));

        Assert.Contains("共享程序集", Assert.Single(ex.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void 替换声明必须是类型全名()
    {
        var ex = Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""
            { "id": "acme.events", "name": "x", "version": "1.0.0", "assembly": "Acme.Events.dll", "replaces": [ "Foo" ] }
            """));

        Assert.Contains("replaces", Assert.Single(ex.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public void 合法的导出与替换通过()
    {
        var manifest = PluginManifest.Parse("""
            {
              "id": "acme.events",
              "name": "x",
              "version": "1.0.0",
              "assembly": "Acme.Events.dll",
              "exports": [ "Acme.Events.Contracts" ],
              "replaces": [ "NetPress.Contents.IContentStore" ]
            }
            """);

        Assert.Equal(["Acme.Events.Contracts"], manifest.Exports);
        Assert.Equal(["NetPress.Contents.IContentStore"], manifest.Replaces);
    }

    [Fact]
    public async Task 从流读取()
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Example));

        var manifest = await PluginManifest.LoadAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal("acme.events", manifest.Id);
        Assert.Equal(["sdk:http.outbound", "sdk:db.schema", "sdk:jobs", "sdk:files.write"], manifest.Permissions);
    }
}
