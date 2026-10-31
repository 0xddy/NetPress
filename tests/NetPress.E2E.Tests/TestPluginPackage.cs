using System.IO.Compression;
using System.Text;

namespace NetPress.E2E.Tests;

/// <summary>
/// 拼一个能真装上、真启用的插件包：<c>plugin.json</c> + <c>lib/net10.0/</c> 下的主程序集 + <c>wwwroot/</c> + nuspec（包 ID = 插件 ID）。
/// 主程序集借示例插件 HelloHooks 编译出来的真程序集，所以审计读元数据、启用时加载程序集这两步都有东西可读；
/// <c>wwwroot</c> 原样进包（安装器把 <c>lib/{tfm}/</c> 平铺到根、其余原样解开），装上后由宿主出成 <c>/_plugins/{id}/{version}/…</c>，
/// 它的 JS 应用页才加载得到。拼包的办法与 <c>tests/NetPress.Admin.Tests/PluginInstallTests.cs</c> 的夹具一样，这里自己一份，不改别人的测试。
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

    /// <summary>JS 应用页的模块在包里的路径（装上后出成 <c>/_plugins/{id}/{version}/admin/hello.js</c>）。</summary>
    public const string ModuleEntry = "wwwroot/admin/hello.js";

    /// <summary>钩子区块（42 第 4 周）：<see cref="Build(bool)"/> 要它时包里多一个 <c>blocks/like/block.json</c> 区块，声明钩在整篇正文之后，用 Liquid 渲染。</summary>
    public const string HookedBlockName = Id + "/like";

    /// <summary>钩子区块前台输出的类名。</summary>
    public const string HookedBlockClass = "hh-like";

    /// <summary>包里的全部条目名（装包前看一眼包布局用）。</summary>
    /// <returns>条目名。</returns>
    public static IReadOnlyList<string> Entries()
    {
        using var buffer = new MemoryStream(Build());
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        return [.. zip.Entries.Select(static e => e.FullName)];
    }

    /// <summary>包内容（不带钩子区块）。</summary>
    /// <returns>nupkg 的字节。</returns>
    public static byte[] Build() => Build(hookedBlock: false);

    /// <summary>包内容。</summary>
    /// <param name="hookedBlock">带上钩子区块 <see cref="HookedBlockName"/>。</param>
    /// <returns>nupkg 的字节。</returns>
    public static byte[] Build(bool hookedBlock)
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
            foreach (var (entry, file) in StaticFiles())
            {
                Add(zip, entry, File.ReadAllBytes(file));
            }

            if (hookedBlock)
            {
                Add(zip, "blocks/like/block.json", Encoding.UTF8.GetBytes($$"""
                    {
                      "name": "{{HookedBlockName}}",
                      "title": "点赞",
                      "description": "钩在整篇正文之后的示例区块。",
                      "category": "widgets",
                      "blockHooks": { "core/post-content": "after" },
                      "render": "render.liquid"
                    }
                    """));
                Add(zip, "blocks/like/render.liquid", Encoding.UTF8.GetBytes($"<p class=\"{HookedBlockClass}\">点赞这篇</p>"));
            }

            Add(zip, Id + ".nuspec", Encoding.UTF8.GetBytes(nuspec));
        }

        return buffer.ToArray();
    }

    /// <summary>示例插件产物里的 <c>wwwroot</c>（相对路径一律用 <c>/</c>，zip 里不写反斜杠）。</summary>
    private static List<(string Entry, string File)> StaticFiles()
    {
        var root = Path.Combine(RepoPaths.SampleBin, "wwwroot");
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException($"缺少示例插件的静态资源 {root}。先跑 dotnet build samples/HelloHooks。");
        }

        var files = new List<(string Entry, string File)>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            files.Add(("wwwroot/" + Path.GetRelativePath(root, file).Replace('\\', '/'), file));
        }

        files.Sort(static (a, b) => string.CompareOrdinal(a.Entry, b.Entry));
        return files;
    }

    private static void Add(ZipArchive zip, string path, byte[] content)
    {
        using var entry = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        entry.Write(content);
    }
}
