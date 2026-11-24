using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using NetPress.Plugins;
using NuGet.Versioning;

namespace NetPress.Themes;

/// <summary>
/// 主题清单 <c>theme.json</c> 的模型（16「theme.json」）：清单、设计令牌、菜单位置、区域、自定义模板与选项放在同一个文件里。
/// 反序列化 DTO，属性用 <c>set</c>。设计令牌（<see cref="Settings"/>）、默认样式（<see cref="Styles"/>）与选项（<see cref="Options"/>）
/// 保留为 JSON，由主题子系统按需解释。
/// </summary>
public sealed record ThemeManifest
{
    /// <summary>JSON Schema 地址，可选。</summary>
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    /// <summary>主题 ID：小写字母开头，只含小写字母、数字、连字符。</summary>
    [JsonRequired]
    public string Id { get; set; } = "";

    /// <summary>显示名。</summary>
    [JsonRequired]
    public string Name { get; set; } = "";

    /// <summary>语义化版本。</summary>
    [JsonRequired]
    public string Version { get; set; } = "";

    /// <summary>一句话说明。</summary>
    public string? Description { get; set; }

    /// <summary>作者（主题卡片与详情「作者：X」、安装覆盖页的比较表）。</summary>
    public string? Author { get; set; }

    /// <summary>作者主页；有就把作者名做成链接。</summary>
    public string? AuthorUri { get; set; }

    /// <summary>父主题 ID；没有为 <see langword="null"/>。</summary>
    public string? Parent { get; set; }

    /// <summary>主题程序集（相对主题目录，如 <c>Aurora.Theme.dll</c>）；没有就是纯文件主题。入口是其中唯一的 <c>Theme</c> 非抽象子类。</summary>
    public string? Assembly { get; set; }

    /// <summary>对宿主与插件的要求。</summary>
    public ThemeRequirements Requires { get; set; } = new();

    /// <summary>推荐的插件。</summary>
    public ThemeRecommendations Recommends { get; set; } = new();

    /// <summary>支持的特性，如 <c>featured-image</c>、<c>custom-logo</c>。</summary>
    public IReadOnlyList<string> Supports { get; set; } = [];

    /// <summary>编辑器可选的非标准文章形式；缺省继承父主题，空数组关闭形式选择。</summary>
    public IReadOnlyList<string>? PostFormats { get; set; }

    /// <summary>菜单位置：位置名 → 显示名。</summary>
    public IReadOnlyDictionary<string, string> Menus { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>区域：区域名 → 显示名。</summary>
    public IReadOnlyDictionary<string, string> Regions { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>区域的缺省内容：区域名 → 主题样板名（<c>patterns/</c> 下的）；区域还没在后台存过内容时前台与编辑器用它（同 WordPress 主题的 <c>parts/*.html</c>）。</summary>
    public IReadOnlyDictionary<string, string> RegionDefaults { get; set; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>样板分类：分类标识 → 可翻译的显示名。</summary>
    public IReadOnlyDictionary<string, string>? PatternCategories { get; set; }

    /// <summary>模板声明：<c>custom</c> 是内容可选的自定义模板（16「theme.json」；同 WordPress 的页面模板）。</summary>
    public ThemeTemplates Templates { get; set; } = new();

    /// <summary>设计令牌（调色板、字体、字号、布局、间距）。</summary>
    public JsonElement? Settings { get; set; }

    /// <summary>默认样式。</summary>
    public JsonElement? Styles { get; set; }

    /// <summary>主题声明的可选区块样式：区块名对应包含 name、label 的数组，CSS由主题样式表提供。</summary>
    public JsonElement? BlockStyles { get; set; }

    /// <summary>主题选项的声明：选项名 → 类型、默认值、标签、分组。</summary>
    public JsonElement? Options { get; set; }

    /// <summary>解析并校验。</summary>
    /// <param name="json">清单内容。</param>
    /// <returns>清单。</returns>
    /// <exception cref="PluginManifestException">清单不合法。</exception>
    public static ThemeManifest Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        ThemeManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, ThemeManifestJsonContext.Default.ThemeManifest);
        }
        catch (JsonException ex)
        {
            throw new PluginManifestException([$"主题清单不是合法的 JSON：{ex.Message}"], ex);
        }

        if (manifest is null)
        {
            throw new PluginManifestException(["主题清单为空。"]);
        }

        manifest.Validate();
        return manifest;
    }

    /// <summary>校验；不合法时抛出包含全部问题的异常。</summary>
    /// <exception cref="PluginManifestException">清单不合法。</exception>
    public void Validate()
    {
        var errors = new List<string>();
        if (PostFormats is not null && (PostFormats.Any(format => !Contents.PostFormats.All.Contains(format, StringComparer.Ordinal))
            || PostFormats.Distinct(StringComparer.Ordinal).Count() != PostFormats.Count))
        {
            errors.Add("postFormats 只能声明不重复的 WordPress 非标准文章形式。");
        }
        if (!IsValidId(Id))
        {
            errors.Add($"主题 id「{Id}」不合法：小写字母开头，只能含小写字母、数字、连字符。");
        }

        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("name 不能为空。");
        }

        if (!SemanticVersion.TryParse(Version, out _))
        {
            errors.Add($"version「{Version}」不是合法的语义化版本。");
        }

        if (Parent is not null && (!IsValidId(Parent) || Parent == Id))
        {
            errors.Add($"parent「{Parent}」不合法。");
        }

        if (Assembly is not null && (string.IsNullOrWhiteSpace(Assembly) || Path.IsPathRooted(Assembly) || Assembly.Contains("..", StringComparison.Ordinal) || !Assembly.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add($"assembly「{Assembly}」不合法：主题目录里的相对路径，以 .dll 结尾。");
        }

        if (Requires is null || Requires.Plugins is null || Templates is null || Templates.Custom is null || RegionDefaults is null || Regions is null)
        {
            errors.Add("requires、templates、regionDefaults、regions 不能为 null。");
        }

        if (Requires?.Plugins is { } requiredPlugins)
        {
            foreach (var (key, constraint) in requiredPlugins)
            {
                if (!PluginId.IsValid(key))
                {
                    errors.Add($"requires.plugins 里的「{key}」不是合法的插件 ID。");
                }

                if (!VersionConstraint.TryParse(constraint, out _))
                {
                    errors.Add($"requires.plugins 里「{key}」的版本约束「{constraint}」不合法。");
                }
            }
        }

        if (Requires?.NetPress is not null && !VersionConstraint.TryParse(Requires.NetPress, out _))
        {
            errors.Add($"requires.netpress 的版本约束「{Requires.NetPress}」不合法。");
        }

        var templateNames = new HashSet<string>(StringComparer.Ordinal);
        if (Templates?.Custom is { } customTemplates)
        {
            foreach (var template in customTemplates)
            {
                if (!IsValidTemplateName(template.Name))
                {
                    errors.Add($"templates.custom 里的模板名「{template.Name}」不合法：只能含小写字母、数字、连字符、下划线。");
                }
                else if (!templateNames.Add(template.Name))
                {
                    errors.Add($"templates.custom 里的模板名「{template.Name}」重复。");
                }
            }
        }

        if (RegionDefaults is not null)
        {
            foreach (var (region, pattern) in RegionDefaults)
            {
                // 子主题可以给父主题声明的区域写缺省，这里只查没有父主题的
                if (Parent is null && Regions?.ContainsKey(region) != true)
                {
                    errors.Add($"regionDefaults 里的「{region}」不是 regions 里声明的区域。");
                }
                else if (string.IsNullOrWhiteSpace(pattern))
                {
                    errors.Add($"regionDefaults 里「{region}」的样板名不能为空。");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new PluginManifestException(errors);
        }
    }

    /// <summary>自定义模板名是否合法：非空，只含小写字母、数字、连字符、下划线（就是 <c>templates/</c> 下的文件名）。</summary>
    /// <param name="name">模板名。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValidTemplateName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 100)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>主题 ID 是否合法。</summary>
    /// <param name="id">ID。</param>
    /// <returns>合法时为 <see langword="true"/>。</returns>
    public static bool IsValidId([NotNullWhen(true)] string? id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 100 || !char.IsAsciiLetterLower(id[0]))
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>主题的要求。</summary>
public sealed record ThemeRequirements
{
    /// <summary>对宿主版本的约束。</summary>
    [JsonPropertyName("netpress")]
    public string? NetPress { get; set; }

    /// <summary>必需的插件：ID → 版本约束。启用主题时一并启用。</summary>
    public IReadOnlyDictionary<string, string> Plugins { get; set; } = ReadOnlyDictionary<string, string>.Empty;
}

/// <summary>主题的推荐。</summary>
public sealed record ThemeRecommendations
{
    /// <summary>推荐的插件 ID。</summary>
    public IReadOnlyList<string> Plugins { get; set; } = [];
}

/// <summary>主题声明的模板。</summary>
public sealed record ThemeTemplates
{
    /// <summary>自定义模板：编辑内容时可选，文件是 <c>templates/{name}.liquid</c>（子主题同名的遮住父主题的）。</summary>
    public IReadOnlyList<CustomTemplate> Custom { get; set; } = [];
}

/// <summary>一个自定义模板的声明。</summary>
public sealed record CustomTemplate
{
    /// <summary>模板名：也是文件名（<c>templates/{name}.liquid</c>）与内容上存的值；只含小写字母、数字、连字符、下划线。</summary>
    [JsonRequired]
    public string Name { get; set; } = "";

    /// <summary>显示名（后台下拉里的文字）；缺省用模板名。</summary>
    public string Title { get; set; } = "";

    /// <summary>适用的内容类型；空表示所有公开类型。</summary>
    public IReadOnlyList<string> For { get; set; } = [];
}

/// <summary><see cref="ThemeManifest"/> 的 JSON 源生成上下文。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ThemeManifest))]
public sealed partial class ThemeManifestJsonContext : JsonSerializerContext;
