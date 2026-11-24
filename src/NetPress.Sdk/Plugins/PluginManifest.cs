using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace NetPress.Plugins;

/// <summary>
/// 插件清单 <c>plugin.json</c> 的模型。版本约束写 <c>^</c>、<c>~</c>、<c>&gt;=a &lt;b</c> 这类常见写法，
/// 也接受 NuGet 的 <c>[1.0,2.0)</c> 记法；由内核翻译成 <see cref="VersionRange"/>。
/// </summary>
/// <remarks>
/// 这是反序列化 DTO，属性用 <c>set</c> 而不是 <c>init</c>：System.Text.Json 源生成器对 <c>init</c> 属性走
/// 参数化构造路径，JSON 里缺省的集合会被赋成 <see langword="null"/> 而不是保留初始化器给的空集合。
/// 通过 <see cref="Parse"/> 或 <see cref="LoadAsync"/> 读取即可得到校验过的清单。
/// </remarks>
public sealed partial record PluginManifest
{
    /// <summary>JSON Schema 地址，可选。</summary>
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    /// <summary>插件 ID，见 <see cref="PluginId"/>。</summary>
    [JsonRequired]
    public string Id { get; set; } = "";

    /// <summary>显示名。</summary>
    [JsonRequired]
    public string Name { get; set; } = "";

    /// <summary>语义化版本。打包时以项目文件的版本号为准。</summary>
    [JsonRequired]
    public string Version { get; set; } = "";

    /// <summary>一句话说明。</summary>
    public string? Description { get; set; }

    /// <summary>作者。</summary>
    public IReadOnlyList<string> Authors { get; set; } = [];

    /// <summary>许可证（SPDX 表达式）。</summary>
    public string? License { get; set; }

    /// <summary>主页地址。</summary>
    public string? Homepage { get; set; }

    /// <summary>对宿主的要求，键为 <c>netpress</c>，值为版本约束。</summary>
    public IReadOnlyDictionary<string, string> Requires { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>必需依赖的插件：ID → 版本约束。</summary>
    public IReadOnlyDictionary<string, string> Dependencies { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>可选依赖：存在时排在其后加载并可使用其契约，不存在也能启用。</summary>
    public IReadOnlyDictionary<string, string> OptionalDependencies { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>冲突的插件：ID → 版本约束，<c>*</c> 表示全部版本。</summary>
    public IReadOnlyDictionary<string, string> Conflicts { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>插件主程序集文件名，如 <c>Acme.Events.dll</c>。</summary>
    [JsonRequired]
    public string Assembly { get; set; } = "";

    /// <summary>允许其他插件引用的契约程序集名（不含扩展名）。</summary>
    public IReadOnlyList<string> Exports { get; set; } = [];

    /// <summary>声明要替换的核心服务接口，冲突在启用前就能检查。</summary>
    public IReadOnlyList<string> Replaces { get; set; } = [];

    /// <summary>插件权限（<c>sdk:*</c>），安装时展示给管理员。</summary>
    public IReadOnlyList<string> Permissions { get; set; } = [];

    /// <summary>翻译域，默认等于 <see cref="Id"/>。</summary>
    public string? TextDomain { get; set; }

    /// <summary>分类，用于插件页展示。</summary>
    public string? Category { get; set; }

    /// <summary>在已有后台设置分组中展示的标签：成员页的规范地址 → 简短标题。插件停用时仅显示启用提示。</summary>
    public IReadOnlyDictionary<string, string> SettingsTabs { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>解析清单并校验。</summary>
    /// <param name="json">清单内容。</param>
    /// <returns>清单。</returns>
    /// <exception cref="PluginManifestException">清单不合法。</exception>
    public static PluginManifest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        PluginManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, PluginManifestJsonContext.Default.PluginManifest);
        }
        catch (JsonException ex)
        {
            throw new PluginManifestException([$"清单不是合法的 JSON：{ex.Message}"], ex);
        }

        if (manifest is null)
        {
            throw new PluginManifestException(["清单为空。"]);
        }

        manifest.Validate();
        return manifest;
    }

    /// <summary>从流读取清单并校验。</summary>
    /// <param name="stream">UTF-8 编码的清单内容。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>清单。</returns>
    /// <exception cref="PluginManifestException">清单不合法。</exception>
    public static async ValueTask<PluginManifest> LoadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        PluginManifest? manifest;
        try
        {
            manifest = await JsonSerializer.DeserializeAsync(stream, PluginManifestJsonContext.Default.PluginManifest, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new PluginManifestException([$"清单不是合法的 JSON：{ex.Message}"], ex);
        }

        if (manifest is null)
        {
            throw new PluginManifestException(["清单为空。"]);
        }

        manifest.Validate();
        return manifest;
    }

    /// <summary>校验清单；不合法时抛出包含全部问题的异常。</summary>
    /// <exception cref="PluginManifestException">清单不合法。</exception>
    public void Validate()
    {
        var errors = new List<string>();

        if (!PluginId.IsValid(Id))
        {
            errors.Add($"id「{Id}」不合法：应为反向域名风格的小写标识，如 acme.events。");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("name 不能为空。");
        }

        if (!SemanticVersion.TryParse(Version, out _))
        {
            errors.Add($"version「{Version}」不是合法的语义化版本。");
        }

        if (string.IsNullOrWhiteSpace(Assembly)
            || !Assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || Path.IsPathRooted(Assembly)
            || Assembly.Contains("..", StringComparison.Ordinal)
            || Assembly.IndexOfAny(['/', '\\', ':']) >= 0
            || Path.GetFileName(Assembly) != Assembly)
        {
            errors.Add($"assembly「{Assembly}」应为插件目录内的主程序集文件名，以 .dll 结尾。");
        }

        if (SettingsTabs is null || SettingsTabs.Any(static tab => !SettingsTabUrl().IsMatch(tab.Key) || string.IsNullOrWhiteSpace(tab.Value)))
        {
            errors.Add("settingsTabs 应将 /admin/ 下的分组成员地址映射到非空的标签名称。");
        }

        var dependencies = Dependencies;
        var optionalDependencies = OptionalDependencies;
        var conflicts = Conflicts;
        var requires = Requires;
        var exports = Exports;
        var replaces = Replaces;

        if (dependencies is null || optionalDependencies is null || conflicts is null || requires is null || exports is null || replaces is null)
        {
            errors.Add("dependencies、optionalDependencies、conflicts、requires、exports、replaces 不能为 null。");
        }

        foreach (var (name, map) in new[] { ("dependencies", dependencies), ("optionalDependencies", optionalDependencies), ("conflicts", conflicts) })
        {
            if (map is null)
            {
                continue;
            }

            foreach (var (key, constraint) in map)
            {
                if (!PluginId.IsValid(key))
                {
                    errors.Add($"{name} 里的「{key}」不是合法的插件 ID。");
                }

                if (!VersionConstraint.TryParse(constraint, out _))
                {
                    errors.Add($"{name} 里「{key}」的版本约束「{constraint}」不合法。");
                }
            }
        }

        if (requires is not null)
        {
            foreach (var (key, constraint) in requires)
            {
                if (!VersionConstraint.TryParse(constraint, out _))
                {
                    errors.Add($"requires 里「{key}」的版本约束「{constraint}」不合法。");
                }
            }
        }

        if ((dependencies?.ContainsKey(Id) == true) || (optionalDependencies?.ContainsKey(Id) == true) || (conflicts?.ContainsKey(Id) == true))
        {
            errors.Add("插件不能依赖或冲突于自己。");
        }

        if (exports is not null)
        {
            foreach (var export in exports)
            {
                // 导出的是程序集简单名（Acme.Events.Contracts），不是文件名，也不能是宿主共享的程序集
                if (string.IsNullOrWhiteSpace(export) || export.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || export.IndexOfAny(['/', '\\', ' ']) >= 0)
                {
                    errors.Add($"exports 里的「{export}」应为程序集简单名（如 Acme.Events.Contracts），不带 .dll 与路径。");
                }
                else if (export.StartsWith("NetPress.Sdk", StringComparison.OrdinalIgnoreCase) || export.StartsWith("System.", StringComparison.OrdinalIgnoreCase) || export.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"exports 里的「{export}」是宿主的共享程序集，不能由插件导出。");
                }
            }

            if (exports.Count > 0 && exports.Contains(Path.GetFileNameWithoutExtension(Assembly), StringComparer.OrdinalIgnoreCase))
            {
                errors.Add("主程序集不能导出：把契约放到单独的程序集里再导出。");
            }
        }

        if (replaces is not null)
        {
            foreach (var replaced in replaces)
            {
                if (string.IsNullOrWhiteSpace(replaced) || !replaced.Contains('.', StringComparison.Ordinal))
                {
                    errors.Add($"replaces 里的「{replaced}」应为要替换的服务接口全名（如 NetPress.Contents.IContentStore）。");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new PluginManifestException(errors);
        }
    }

    [GeneratedRegex(@"\A/admin/(?:[a-z0-9_-]+/)+[a-z0-9_-]+\z")]
    private static partial Regex SettingsTabUrl();
}

/// <summary><see cref="PluginManifest"/> 的 JSON 源生成上下文。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PluginManifest))]
public sealed partial class PluginManifestJsonContext : JsonSerializerContext;
