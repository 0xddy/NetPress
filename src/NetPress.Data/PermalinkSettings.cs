using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.Data;

/// <summary>
/// 固定链接设置（WordPress 的「设置 → 固定链接」）：文章的链接结构与分类、标签归档的前缀。存在设置表的 <see cref="Key"/> 一行。
/// </summary>
/// <param name="Structure">
/// 文章（内容类型 <c>post</c>）的链接结构，用 WordPress 的结构标签（<c>%year%</c> <c>%monthnum%</c> <c>%day%</c> <c>%hour%</c> <c>%minute%</c>
/// <c>%second%</c> <c>%post_id%</c> <c>%postname%</c> <c>%category%</c> <c>%author%</c>）；空串是「朴素」（<c>/?p=123</c>）；
/// <see langword="null"/> 是没设置过，用内容类型自己声明的固定链接。
/// </param>
/// <param name="CategoryBase">分类目录（<c>category</c>）归档的前缀，如 <c>/topics</c>；空为缺省（<c>category</c>）。</param>
/// <param name="TagBase">标签（<c>tag</c>）归档的前缀；空为缺省（<c>tag</c>）。</param>
public sealed record PermalinkSettings(string? Structure, string? CategoryBase, string? TagBase)
{
    /// <summary>设置表里的键。</summary>
    public const string Key = "netpress.permalinks";

    /// <summary>链接结构作用的内容类型（同 WordPress：只管文章，页面与插件的类型各用自己的）。</summary>
    public const string PostType = "post";

    /// <summary>前缀作用的分类法（同 WordPress：分类目录与标签）。</summary>
    public const string CategoryTaxonomy = "category";

    /// <summary>前缀作用的分类法。</summary>
    public const string TagTaxonomy = "tag";

    /// <summary>可用的结构标签，按 WordPress 设置页上的次序。</summary>
    public static IReadOnlyList<string> Tags { get; } = ["%year%", "%monthnum%", "%day%", "%hour%", "%minute%", "%second%", "%post_id%", "%postname%", "%category%", "%author%"];

    /// <summary>常用设置（WordPress 设置页上的几个单选）：值 → 名称。</summary>
    public static IReadOnlyList<(string Value, string Label)> Common { get; } =
    [
        ("", "朴素"),
        ("/%year%/%monthnum%/%day%/%postname%/", "日期和名称型"),
        ("/%year%/%monthnum%/%postname%/", "月份和名称型"),
        ("/archives/%post_id%", "数字型"),
        ("/%postname%/", "文章名"),
    ];

    /// <summary>没设置过。</summary>
    public static PermalinkSettings Default { get; } = new(null, null, null);

    /// <summary>规范化结构（同 WordPress options-permalink.php）：非空时去掉 <c>#</c>、补开头的 <c>/</c>、连续斜杠并成一个。</summary>
    /// <param name="structure">用户填的结构。</param>
    /// <returns>规范化后的结构；空串表示「朴素」。</returns>
    public static string NormalizeStructure(string? structure)
    {
        var value = (structure ?? "").Trim();
        return value.Length == 0 ? "" : CollapseSlashes("/" + value.Replace("#", "", StringComparison.Ordinal));
    }

    /// <summary>规范化前缀（同 WordPress）：非空时去掉 <c>#</c>、补开头的 <c>/</c>、连续斜杠并成一个、去掉结尾的 <c>/</c>。</summary>
    /// <param name="value">用户填的前缀。</param>
    /// <returns>规范化后的前缀；空表示用缺省值。</returns>
    public static string NormalizeBase(string? value)
    {
        var trimmed = (value ?? "").Trim();
        return trimmed.Length == 0 ? "" : CollapseSlashes("/" + trimmed.Replace("#", "", StringComparison.Ordinal)).TrimEnd('/');
    }

    private static string CollapseSlashes(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c != '/' || builder.Length == 0 || builder[^1] != '/')
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}

/// <summary>固定链接设置的 JSON（源生成）。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(PermalinkSettingsJson))]
internal sealed partial class PermalinkSettingsJsonContext : JsonSerializerContext;

/// <summary>设置表里那一行的形状。</summary>
internal sealed class PermalinkSettingsJson
{
    public string? Structure { get; set; }

    public string? CategoryBase { get; set; }

    public string? TagBase { get; set; }
}

/// <summary>
/// 每个 Shell 一份的固定链接设置持有者：第一次用时从设置表同步读一次（库还没迁移时给缺省值），设置页保存后 <see cref="Refresh"/>。
/// 路由器每次匹配 / 生成都拿 <see cref="Current"/>，所以改了设置不用重建 Shell。
/// </summary>
public sealed class PermalinkSettingsProvider
{
    private readonly IServiceScopeFactory? _scopes;
    private readonly Func<PermalinkSettings> _load;
    private Lazy<PermalinkSettings> _current;

    /// <summary>从库里读。</summary>
    /// <param name="scopes">作用域工厂（读库）。</param>
    public PermalinkSettingsProvider(IServiceScopeFactory scopes)
        : this(() => Load(scopes))
    {
        ArgumentNullException.ThrowIfNull(scopes);
        _scopes = scopes;
    }

    private PermalinkSettingsProvider(Func<PermalinkSettings> load)
    {
        _load = load;
        _current = new Lazy<PermalinkSettings>(load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>当前设置。</summary>
    public PermalinkSettings Current => Volatile.Read(ref _current).Value;

    /// <summary>固定的设置（测试与命令行用，不读库）。</summary>
    /// <param name="settings">设置。</param>
    /// <returns>持有者。</returns>
    public static PermalinkSettingsProvider Fixed(PermalinkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new PermalinkSettingsProvider(() => settings);
    }

    /// <summary>设置改过之后重新读。</summary>
    public void Refresh() => Volatile.Write(ref _current, new Lazy<PermalinkSettings>(_load, LazyThreadSafetyMode.ExecutionAndPublication));

    /// <summary>异步预加载固定链接设置后原子替换，避免前台线程同步阻塞查库；若期间已有更新刷新则放弃覆盖。</summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_scopes is null)
        {
            Refresh();
            return;
        }

        var before = Volatile.Read(ref _current);
        var loaded = await LoadAsync(_scopes, cancellationToken);
        Interlocked.CompareExchange(ref _current, new Lazy<PermalinkSettings>(loaded), before);
    }

    /// <summary>把设置序列化成设置表里存的 JSON。</summary>
    /// <param name="settings">设置。</param>
    /// <returns>JSON。</returns>
    public static JsonElement ToJson(PermalinkSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var json = new PermalinkSettingsJson { Structure = settings.Structure, CategoryBase = settings.CategoryBase, TagBase = settings.TagBase };
        return JsonSerializer.SerializeToElement(json, PermalinkSettingsJsonContext.Default.PermalinkSettingsJson);
    }

    /// <summary>从设置表里存的 JSON 读回来。</summary>
    /// <param name="value">JSON 文本。</param>
    /// <returns>设置；读不懂为缺省值。</returns>
    public static PermalinkSettings FromJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return PermalinkSettings.Default;
        }

        try
        {
            var json = JsonSerializer.Deserialize(value, PermalinkSettingsJsonContext.Default.PermalinkSettingsJson);
            return json is null
                ? PermalinkSettings.Default
                : new PermalinkSettings(json.Structure is null ? null : PermalinkSettings.NormalizeStructure(json.Structure), PermalinkSettings.NormalizeBase(json.CategoryBase), PermalinkSettings.NormalizeBase(json.TagBase));
        }
        catch (JsonException)
        {
            return PermalinkSettings.Default;
        }
    }

    private static async Task<PermalinkSettings> LoadAsync(IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetService<NetPressDbContext>();
        if (db is null)
        {
            return PermalinkSettings.Default;
        }

        try
        {
            var value = await db.Settings.AsNoTracking().Where(static s => s.Key == PermalinkSettings.Key).Select(static s => s.Value).FirstOrDefaultAsync(cancellationToken);
            return FromJson(value);
        }
        catch (System.Data.Common.DbException)
        {
            return PermalinkSettings.Default;
        }
    }

    private static PermalinkSettings Load(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetService<NetPressDbContext>();
        if (db is null)
        {
            return PermalinkSettings.Default;
        }

        try
        {
            var value = db.Settings.AsNoTracking().Where(static s => s.Key == PermalinkSettings.Key).Select(static s => s.Value).FirstOrDefault();
            return FromJson(value);
        }
        catch (System.Data.Common.DbException)
        {
            // 还没迁移（没有表）：按缺省处理
            return PermalinkSettings.Default;
        }
    }
}
