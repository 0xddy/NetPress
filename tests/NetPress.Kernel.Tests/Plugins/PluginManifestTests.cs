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
    public async Task 从流读取()
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(Example));

        var manifest = await PluginManifest.LoadAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal("acme.events", manifest.Id);
        Assert.Equal(["sdk:http.outbound", "sdk:db.schema", "sdk:jobs", "sdk:files.write"], manifest.Permissions);
    }
}
