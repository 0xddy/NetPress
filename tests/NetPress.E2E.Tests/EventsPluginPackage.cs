using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace NetPress.E2E.Tests;

/// <summary>
/// 拼 Events 示例插件的 nupkg：<c>plugin.json</c>（产物里那一份原样进包，版本也从它读）+
/// <c>lib/net10.0/</c> 下的主程序集与清单 <c>exports</c> 声明的契约程序集 + <c>wwwroot/</c> 全部 + nuspec（包 ID = 插件 ID）。
/// </summary>
/// <remarks>
/// 与 <see cref="TestPluginPackage"/> 分开一份：那边是 HelloHooks（验装包与 JS 应用页），这边要的是区块——
/// 零 JS 的「活动卡片」与带编辑模块的「近期活动」，所以 <c>wwwroot/admin/upcoming-block.js</c> 必须进包，
/// 装上后由宿主出成 <c>/_plugins/{id}/{version}/admin/upcoming-block.js</c>，画布才 import 得到；
/// 清单声明了 <c>exports</c>，安装器会校验那个程序集在不在包里（在不在 <c>lib/</c>），少一个就报 <c>exports-missing</c>。
/// </remarks>
internal static class EventsPluginPackage
{
    /// <summary>插件 ID（= 包 ID）。</summary>
    public const string Id = "netpress.samples.events";

    /// <summary>清单里的显示名。</summary>
    public const string Name = "Events 示例";

    /// <summary>活动卡片区块名（零 JS：自动检查器 + 服务端预览）。</summary>
    public const string EventCardBlock = "netpress.samples.events/event-card";

    /// <summary>近期活动区块名（带 JS 编辑模块）。</summary>
    public const string UpcomingBlock = "netpress.samples.events/upcoming";

    private const string AssemblyFile = "NetPress.Samples.Events.dll";

    /// <summary>编辑模块在包里的路径。</summary>
    public const string EditorModuleEntry = "wwwroot/admin/upcoming-block.js";

    private static readonly Lazy<string> ManifestText = new(ReadManifest);

    /// <summary>包版本：产物 <c>plugin.json</c> 里的版本（构建时盖的章，如 <c>1.0.0-preview.0.52</c>）。</summary>
    public static string Version => Field("version");

    /// <summary>包里的全部条目名（排查包布局用）。</summary>
    /// <returns>条目名。</returns>
    public static IReadOnlyList<string> Entries()
    {
        using var buffer = new MemoryStream(Build());
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        return [.. zip.Entries.Select(static e => e.FullName)];
    }

    /// <summary>包内容。</summary>
    /// <returns>nupkg 的字节。</returns>
    public static byte[] Build()
    {
        var manifest = ManifestText.Value;
        var version = Field("version");
        var nuspec = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{Id}</id>
                <version>{version}</version>
                <description>端到端测试用的 Events 示例插件包</description>
                <authors>netpress</authors>
              </metadata>
            </package>
            """;

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "plugin.json", Encoding.UTF8.GetBytes(manifest));
            foreach (var assembly in Assemblies())
            {
                Add(zip, "lib/net10.0/" + Path.GetFileName(assembly), File.ReadAllBytes(assembly));
            }

            foreach (var (entry, file) in StaticFiles())
            {
                Add(zip, entry, File.ReadAllBytes(file));
            }

            Add(zip, Id + ".nuspec", Encoding.UTF8.GetBytes(nuspec));
        }

        return buffer.ToArray();
    }

    /// <summary>主程序集 + 清单 <c>exports</c> 里的每个契约程序集。</summary>
    private static List<string> Assemblies()
    {
        var files = new List<string> { Require(AssemblyFile) };
        using var document = JsonDocument.Parse(ManifestText.Value);
        if (document.RootElement.TryGetProperty("exports", out var exports) && exports.ValueKind == JsonValueKind.Array)
        {
            foreach (var export in exports.EnumerateArray())
            {
                if (export.GetString() is { Length: > 0 } name)
                {
                    files.Add(Require(name + ".dll"));
                }
            }
        }

        return files;
    }

    /// <summary>产物里的 <c>wwwroot</c>（相对路径一律用 <c>/</c>，zip 里不写反斜杠）。</summary>
    private static List<(string Entry, string File)> StaticFiles()
    {
        var root = Path.Combine(RepoPaths.EventsBin, "wwwroot");
        if (!Directory.Exists(root))
        {
            throw new InvalidOperationException($"缺少 Events 示例的静态资源 {root}。先跑 dotnet build samples/Events。");
        }

        var files = new List<(string Entry, string File)>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            files.Add(("wwwroot/" + Path.GetRelativePath(root, file).Replace('\\', '/'), file));
        }

        files.Sort(static (a, b) => string.CompareOrdinal(a.Entry, b.Entry));
        return files;
    }

    private static string ReadManifest()
    {
        var manifest = Path.Combine(RepoPaths.EventsBin, "plugin.json");
        if (!File.Exists(manifest))
        {
            throw new InvalidOperationException($"缺少 Events 示例的产物 {manifest}。先跑 dotnet build samples/Events。");
        }

        return File.ReadAllText(manifest);
    }

    private static string Field(string name)
    {
        using var document = JsonDocument.Parse(ManifestText.Value);
        return document.RootElement.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException($"Events 的 plugin.json 里没有 {name}。");
    }

    private static string Require(string file)
    {
        var path = Path.Combine(RepoPaths.EventsBin, file);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"缺少 Events 示例的产物 {path}。先跑 dotnet build samples/Events。");
        }

        return path;
    }

    private static void Add(ZipArchive zip, string path, byte[] content)
    {
        using var entry = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
        entry.Write(content);
    }
}
