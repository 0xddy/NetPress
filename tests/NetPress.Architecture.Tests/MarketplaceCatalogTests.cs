using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Architecture.Tests;

/// <summary>官方插件市场台账强约束：登记完整、MSBuild 生成映射同步、随附列表一致、独立版本号与内嵌清单一致。</summary>
public sealed class MarketplaceCatalogTests
{
    private static readonly string Root = FindRepoRoot();

    [Fact]
    public void 官方插件台账_版本映射与随附列表完全一致()
    {
        var jsonPath = Path.Combine(Root, "plugins", "marketplace.json");
        var propsPath = Path.Combine(Root, "plugins", "Marketplace.Versions.g.props");
        var bundledTargetsPath = Path.Combine(Root, "build", "NetPress.BundledPlugins.targets");

        Assert.True(File.Exists(jsonPath), "缺少官方插件台账 plugins/marketplace.json");
        Assert.True(File.Exists(propsPath), "缺少生成的版本映射 plugins/Marketplace.Versions.g.props");

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement;
        Assert.Equal("netpress-official-plugins/v1", root.GetProperty("schema").GetString());

        var categories = root.GetProperty("categories").EnumerateArray()
            .Select(static c => c.GetProperty("id").GetString() ?? "")
            .Where(static id => id.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(categories);

        var actualProjects = Directory.EnumerateFiles(Path.Combine(Root, "plugins"), "*.csproj", SearchOption.AllDirectories)
            .Where(IsPluginProject)
            .Select(p => Path.GetRelativePath(Root, p).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        var entries = root.GetProperty("plugins").EnumerateArray().ToList();
        var declaredProjects = entries
            .Select(static e => (e.GetProperty("project").GetString() ?? "").Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(actualProjects, declaredProjects);

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var declaredBundled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            var id = entry.GetProperty("id").GetString() ?? "";
            var project = (entry.GetProperty("project").GetString() ?? "").Replace('\\', '/');
            var channel = entry.GetProperty("channel").GetString() ?? "";
            var bundled = entry.GetProperty("bundled").GetBoolean();

            Assert.True(PluginId.IsValid(id), $"台账中的插件 ID 不合法：{id}");
            Assert.True(seenIds.Add(id), $"台账中存在重复插件 ID：{id}");
            Assert.True(channel is "marketplace" or "internal-dev", $"插件 {id} 的 channel 不合法：{channel}");

            var manifestPath = Path.Combine(Root, Path.GetDirectoryName(project)!, "plugin.json");
            Assert.True(File.Exists(manifestPath), $"插件 {id} 缺少清单：{manifestPath}");
            var manifest = PluginManifest.Parse(File.ReadAllText(manifestPath));
            Assert.Equal(manifest.Id, id);

            if (bundled)
            {
                declaredBundled.Add(id);
            }

            if (channel == "marketplace")
            {
                var versionText = entry.GetProperty("version").GetString() ?? "";
                Assert.True(SemanticVersion.TryParse(versionText, out var parsed) && parsed is not null, $"插件 {id} 的版本号不合法：{versionText}");
                Assert.NotEqual("0.0.0", parsed.ToNormalizedString());
                Assert.False(string.IsNullOrWhiteSpace(manifest.Description), $"上架插件 {id} 的 plugin.json 缺少 description");
                Assert.True(manifest.Requires.TryGetValue("netpress", out var req) && !string.IsNullOrWhiteSpace(req) && VersionConstraint.TryParse(req, out _),
                    $"上架插件 {id} 的 plugin.json 缺少合法的 requires.netpress");

                var category = entry.GetProperty("category").GetString() ?? "";
                Assert.True(categories.Contains(category), $"上架插件 {id} 的市场分类 {category} 未在 categories 中定义");

                var watchPaths = entry.GetProperty("watchPaths").EnumerateArray().Select(static w => w.GetString() ?? "").ToList();
                Assert.NotEmpty(watchPaths);
                foreach (var watch in watchPaths)
                {
                    var fullWatch = Path.Combine(Root, watch.Replace('/', Path.DirectorySeparatorChar));
                    Assert.True(Directory.Exists(fullWatch) || File.Exists(fullWatch), $"插件 {id} 的 watchPaths 不存在：{watch}");
                }

                if (entry.TryGetProperty("icon", out var iconElement) && iconElement.ValueKind == JsonValueKind.String)
                {
                    var iconRel = iconElement.GetString() ?? "";
                    Assert.False(string.IsNullOrWhiteSpace(iconRel), $"插件 {id} 的 icon 字段不能为空");
                    var iconPath = Path.Combine(Root, iconRel.Replace('/', Path.DirectorySeparatorChar));
                    Assert.True(File.Exists(iconPath), $"插件 {id} 声明的图标不存在：{iconRel}");
                    var raw = File.ReadAllBytes(iconPath);
                    Assert.True(raw.Length is >= 24 and <= 65536, $"插件 {id} 的 PNG 图标体积超出 64 KB 上限：{raw.Length} 字节");
                    ReadOnlySpan<byte> pngSig = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
                    Assert.True(raw.AsSpan(0, 8).SequenceEqual(pngSig) && raw.AsSpan(12, 4).SequenceEqual("IHDR"u8),
                        $"插件 {id} 的市场图标必须为合法 PNG：{iconRel}");
                    var width = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(16, 4));
                    var height = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(20, 4));
                    Assert.True(width is > 0 and <= 512 && height is > 0 and <= 512,
                        $"插件 {id} 的 PNG 图标尺寸超出 512x512 限制：{width}x{height}");
                }

                // 验证当前已编译的插件程序集内嵌 plugin.json 已注入对应独立版本号。
                var assemblyName = Path.GetFileNameWithoutExtension(project);
                var embeddedVersion = ReadEmbeddedManifestVersion(Catalog.Get(assemblyName));
                Assert.Equal(parsed.ToNormalizedString(), embeddedVersion);
            }
            else
            {
                Assert.False(bundled, $"internal-dev 插件 {id} 不允许设为 bundled=true");
                var reason = entry.TryGetProperty("reason", out var reasonElement) ? reasonElement.GetString() : null;
                Assert.False(string.IsNullOrWhiteSpace(reason), $"internal-dev 插件 {id} 必须填写 reason");
            }
        }

        // 校验 Bundled 集合与 build/NetPress.BundledPlugins.targets 完全一致。
        var bundledTargets = XDocument.Load(bundledTargetsPath);
        var actualBundled = bundledTargets.Descendants()
            .Where(static e => e.Name.LocalName == "ProjectReference")
            .Select(static e => e.Attribute("BundleId")?.Value)
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(static id => id!)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(actualBundled, declaredBundled);

        // 校验 plugins/Marketplace.Versions.g.props 与 plugins/marketplace.json 完全同步。
        var expectedProps = RenderExpectedProps(entries);
        var actualProps = File.ReadAllText(propsPath).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(expectedProps, actualProps);
    }

    private static string RenderExpectedProps(List<JsonElement> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!-- 由 build/marketplace/marketplace.py sync-props 自动生成，请勿手工编辑。 -->");
        sb.AppendLine("<Project>");
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine("    <_NetPressPluginRelProject>$([MSBuild]::MakeRelative('$(MSBuildThisFileDirectory)', '$(MSBuildProjectFullPath)').Replace('\\', '/'))</_NetPressPluginRelProject>");
        sb.AppendLine("    <NetPressMarketplaceRegistered>false</NetPressMarketplaceRegistered>");
        sb.AppendLine("    <IsPackable>false</IsPackable>");
        sb.AppendLine("  </PropertyGroup>");
        sb.AppendLine();

        foreach (var entry in entries.OrderBy(static e => e.GetProperty("id").GetString(), StringComparer.Ordinal))
        {
            var project = (entry.GetProperty("project").GetString() ?? "").Replace('\\', '/');
            var rel = project["plugins/".Length..];
            var channel = entry.GetProperty("channel").GetString()!;
            sb.AppendLine(CultureInfo.InvariantCulture, $"  <PropertyGroup Condition=\"'$(_NetPressPluginRelProject)' == '{rel}'\">");
            sb.AppendLine("    <NetPressMarketplaceRegistered>true</NetPressMarketplaceRegistered>");
            sb.AppendLine(CultureInfo.InvariantCulture, $"    <NetPressPluginChannel>{channel}</NetPressPluginChannel>");
            if (channel == "marketplace")
            {
                var version = SemanticVersion.Parse(entry.GetProperty("version").GetString()!).ToNormalizedString();
                sb.AppendLine(CultureInfo.InvariantCulture, $"    <NetPressMarketplaceVersion>{version}</NetPressMarketplaceVersion>");
                sb.AppendLine("    <IsPackable>true</IsPackable>");
                sb.AppendLine("    <MinVerVersionOverride Condition=\"'$(MinVerVersionOverride)' == ''\">$(NetPressMarketplaceVersion)</MinVerVersionOverride>");
            }
            else
            {
                sb.AppendLine("    <IsPackable>false</IsPackable>");
            }

            sb.AppendLine("  </PropertyGroup>");
            sb.AppendLine();
        }

        sb.AppendLine("</Project>");
        return sb.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string ReadEmbeddedManifestVersion(Assembly assembly)
    {
        using var stream = assembly.GetManifestResourceStream("plugin.json");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var manifest = PluginManifest.Parse(reader.ReadToEnd());
        return SemanticVersion.Parse(manifest.Version).ToNormalizedString();
    }

    private static bool IsPluginProject(string path) =>
        path.EndsWith(".csproj", StringComparison.Ordinal)
        && !path.EndsWith(".Contracts.csproj", StringComparison.Ordinal)
        && !Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal);

    private static string FindRepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NetPress.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new FileNotFoundException($"从 {AppContext.BaseDirectory} 向上找不到 NetPress.slnx");
    }
}
