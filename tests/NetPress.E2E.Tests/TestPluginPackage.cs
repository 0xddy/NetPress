using System.IO.Compression;
using System.Text;

namespace NetPress.E2E.Tests;

/// <summary>
/// 拼一个能真装上、真启用的插件包：<c>plugin.json</c> + <c>lib/net10.0/</c> 下的主程序集 + nuspec（包 ID = 插件 ID）。
/// 主程序集借示例插件 HelloHooks 编译出来的真程序集，所以审计读元数据、启用时加载程序集这两步都有东西可读。
/// 拼包的办法与 <c>tests/NetPress.Admin.Tests/PluginInstallTests.cs</c> 的夹具一样，这里自己一份，不改别人的测试。
/// </summary>
internal static class TestPluginPackage
{
    /// <summary>插件 ID（= 包 ID），就是 HelloHooks 自己的 ID，启用时能找到入口类型。</summary>
    public const string Id = "netpress.samples.hello-hooks";

    /// <summary>包版本。</summary>
    public const string Version = "1.0.0";

    /// <summary>清单里的显示名。</summary>
    public const string Name = "HelloHooks 示例";

    private const string AssemblyFile = "NetPress.Samples.HelloHooks.dll";

    /// <summary>包内容。</summary>
    /// <returns>nupkg 的字节。</returns>
    public static byte[] Build()
    {
        var assembly = Path.Combine(RepoPaths.SampleBin, AssemblyFile);
        if (!File.Exists(assembly))
        {
            throw new InvalidOperationException($"缺少示例插件的产物 {assembly}。先跑 dotnet build samples/HelloHooks。");
        }

        var manifest = $$"""
            {
              "id": "{{Id}}",
              "name": "{{Name}}",
              "version": "{{Version}}",
              "description": "端到端测试用的插件包：订阅 Shell 生命周期、给文章标题加后缀。",
              "authors": [ "NetPress" ],
              "license": "Apache-2.0",
              "requires": { "netpress": ">=0.1.0" },
              "assembly": "{{AssemblyFile}}",
              "category": "sample"
            }
            """;
        var nuspec = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{Id}</id>
                <version>{Version}</version>
                <description>端到端测试用的插件包</description>
                <authors>netpress</authors>
              </metadata>
            </package>
            """;

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "plugin.json", Encoding.UTF8.GetBytes(manifest));
            Add(zip, "lib/net10.0/" + AssemblyFile, File.ReadAllBytes(assembly));
            Add(zip, Id + ".nuspec", Encoding.UTF8.GetBytes(nuspec));
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string path, byte[] content)
    {
        using var entry = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        entry.Write(content);
    }
}
