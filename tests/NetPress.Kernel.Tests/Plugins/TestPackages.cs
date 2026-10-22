using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 在内存里拼插件包（nupkg）：<c>plugin.json</c> + <c>lib/net10.0/</c> 下示例插件的主程序集 + nuspec。
/// 用示例插件 HelloHooks 编译出来的真程序集，审计里读元数据的那一步才有东西可读。
/// </summary>
internal static class TestPackages
{
    /// <summary>NuGet 包 ID（示例插件打出来的包名，与插件 ID 不同）。</summary>
    public const string PackageId = "NetPress.Samples.HelloHooks";

    /// <summary>主程序集文件名。</summary>
    public const string AssemblyFile = "NetPress.Samples.HelloHooks.dll";

    /// <summary>包里放主程序集的目录。</summary>
    public const string LibPrefix = "lib/net10.0/";

    /// <summary>示例插件的输出目录：与本测试程序集同一配置（artifacts/bin/{项目}/{debug|release}）。</summary>
    public static string SampleDirectory
    {
        get
        {
            var testDirectory = Path.GetDirectoryName(typeof(TestPackages).Assembly.Location)!;
            var configuration = Path.GetFileName(testDirectory);
            return Path.GetFullPath(Path.Combine(testDirectory, "..", "..", "NetPress.Samples.HelloHooks", configuration));
        }
    }

    /// <summary>示例清单里的版本（nupkg 文件名与安装目录都按它算）。</summary>
    public static string SampleVersion => VersionOf(ReadSampleManifest());

    /// <summary>读示例插件编译出来的清单。</summary>
    /// <returns>清单内容。</returns>
    public static string ReadSampleManifest() => File.ReadAllText(Path.Combine(SampleDirectory, "plugin.json"));

    /// <summary>拼一个包。</summary>
    /// <param name="manifestJson">清单内容；<see langword="null"/> 为示例插件的清单。</param>
    /// <param name="includeNuspec">是否放 nuspec（从插件源装的包必须有）。</param>
    /// <param name="extra">额外条目，如 <c>wwwroot/</c> 下的文件、共享程序集的私有副本。</param>
    /// <param name="includeMainAssembly">是否放主程序集。</param>
    /// <returns>nupkg 内容。</returns>
    public static byte[] Build(string? manifestJson = null, bool includeNuspec = true, IEnumerable<(string EntryPath, byte[] Content)>? extra = null, bool includeMainAssembly = true)
    {
        var manifest = manifestJson ?? ReadSampleManifest();
        var entries = new List<(string EntryPath, byte[] Content)> { ("plugin.json", Encoding.UTF8.GetBytes(manifest)) };
        if (includeMainAssembly)
        {
            entries.Add((LibPrefix + AssemblyFile, File.ReadAllBytes(Path.Combine(SampleDirectory, AssemblyFile))));
        }

        if (includeNuspec)
        {
            entries.Add(($"{PackageId}.nuspec", Encoding.UTF8.GetBytes(Nuspec(VersionOf(manifest)))));
        }

        if (extra is not null)
        {
            entries.AddRange(extra);
        }

        return BuildRaw(entries);
    }

    /// <summary>按给定条目原样拼一个 zip：缺清单、缺主程序集这类坏包用它。</summary>
    /// <param name="entries">条目。</param>
    /// <returns>zip 内容。</returns>
    public static byte[] BuildRaw(IEnumerable<(string EntryPath, byte[] Content)> entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries)
            {
                using var stream = zip.CreateEntry(path, CompressionLevel.NoCompression).Open();
                stream.Write(content);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>小写十六进制的 SHA-256。</summary>
    /// <param name="content">内容。</param>
    /// <returns>哈希。</returns>
    public static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    /// <summary>清单里的 version；清单故意不合法时给个占位版本（nuspec 只要能解析）。</summary>
    private static string VersionOf(string manifestJson)
    {
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String)
            {
                return version.GetString()!;
            }
        }
        catch (JsonException)
        {
            // 清单不合法是某些用例要的，nuspec 用占位版本
        }

        return "1.0.0";
    }

    /// <summary>最小可用的 nuspec：本地插件源按它认出包的身份。</summary>
    private static string Nuspec(string version) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
          <metadata>
            <id>{PackageId}</id>
            <version>{version}</version>
            <description>sample</description>
            <authors>netpress</authors>
          </metadata>
        </package>
        """;
}
