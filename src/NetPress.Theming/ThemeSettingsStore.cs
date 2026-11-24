using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Data;
using NetPress.Hooks;
using NetPress.Settings;
using NetPress.Themes;
using NetPress.Theming.Liquid;
using NetPress.Users;

namespace NetPress.Theming;

/// <summary><see cref="IThemeSettingsStore"/>：设置存 <c>settings</c> 表（键 <c>netpress.theme.{id}</c>），保存前按清单声明校验选项、按能力清洗 HTML；主题在当前链上时让运行时重算样式与选项。</summary>
public sealed partial class ThemeSettingsStore : IThemeSettingsStore, IThemeSettingsPreview, IThemeStyleHistory
{
    private readonly ISettingStore _settings;
    private readonly ThemeRuntime _runtime;
    private readonly ThemeDirectory _themes;
    private readonly ICapabilityChecker _capabilities;
    private readonly ICurrentUser _currentUser;
    private readonly IRichTextSanitizer _sanitizer;
    private readonly NetPressDbContext _db;
    private readonly IHooks _hooks;
    private readonly TimeProvider _clock;

    /// <summary>创建存储。</summary>
    /// <param name="settings">设置存储。</param>
    /// <param name="runtime">主题运行时。</param>
    /// <param name="themes">主题目录。</param>
    /// <param name="capabilities">能力判定。</param>
    /// <param name="currentUser">当前用户。</param>
    /// <param name="sanitizer">富文本清洗。</param>
    /// <param name="db">主题设置的并发存储。</param>
    /// <param name="hooks">设置变更钩子。</param>
    /// <param name="clock">时间源。</param>
    public ThemeSettingsStore(ISettingStore settings, ThemeRuntime runtime, ThemeDirectory themes, ICapabilityChecker capabilities, ICurrentUser currentUser, IRichTextSanitizer sanitizer, NetPressDbContext db, IHooks hooks, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(themes);
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(sanitizer);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(hooks);
        ArgumentNullException.ThrowIfNull(clock);
        _settings = settings;
        _runtime = runtime;
        _themes = themes;
        _capabilities = capabilities;
        _currentUser = currentUser;
        _sanitizer = sanitizer;
        _db = db;
        _hooks = hooks;
        _clock = clock;
    }

    /// <summary>设置键。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <returns>键。</returns>
    public static string KeyOf(string themeId) => "netpress.theme." + themeId;

    /// <inheritdoc />
    public async Task<ThemeSettings> GetAsync(string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        return await _settings.GetAsync(KeyOf(themeId), ThemeSettingsJsonContext.Default.ThemeSettings, cancellationToken) ?? ThemeSettings.Empty;
    }

    /// <inheritdoc />
    public async Task<ThemeSettingsSaveResult> SaveAsync(string themeId, ThemeSettings settings, CancellationToken cancellationToken = default)
    {
        var result = await ValidateAsync(themeId, settings, cancellationToken);
        if (result.Settings is not { } normalized)
        {
            return result;
        }

        var row = await FindForWriteAsync(themeId, cancellationToken);
        return await WriteAsync(themeId, row, normalized, cancellationToken) is not null
            ? result
            : ThemeSettingsSaveResult.Rejected(["主题设置已经变更，请重新打开后再保存"]); // i18n: ignore
    }

    /// <inheritdoc />
    async Task<ThemeSettingsSaveResult> IThemeSettingsPreview.ApplyAsync(Microsoft.AspNetCore.Http.HttpContext http, string themeId, ThemeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (_runtime.Theme?.Id != themeId)
        {
            return ThemeSettingsSaveResult.Rejected(["预览主题已经更换"]); // i18n: ignore
        }

        var result = await ValidateAsync(themeId, settings, cancellationToken);
        if (result.Settings is { } normalized)
        {
            _runtime.ApplyPreview(http, normalized);
        }
        return result;
    }

    private async Task<ThemeSettingsSaveResult> ValidateAsync(string themeId, ThemeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(settings);
        var chain = ResolveChain(themeId);
        if (chain.Count == 0)
        {
            return ThemeSettingsSaveResult.Rejected([$"主题 {themeId} 不存在"]);
        }

        var errors = new List<string>();
        var variation = string.IsNullOrWhiteSpace(settings.Variation) ? null : settings.Variation.Trim();
        if (variation is not null && !ThemeRuntime.LoadVariations(chain).Any(v => v.Id == variation))
        {
            errors.Add($"风格变体 {variation} 不存在");
        }

        var unfiltered = await _capabilities.HasAsync(_currentUser.Principal, Capabilities.HtmlUnfiltered, cancellationToken);
        var options = Normalize(ThemeRuntime.MergeDeclarations(chain), settings.Options, unfiltered, errors);
        if (settings.Styles is { } styles)
        {
            if (styles.ValueKind is not JsonValueKind.Object and not JsonValueKind.Null)
            {
                errors.Add("用户全局样式必须是对象（settings / styles）");
            }
            else if (styles.ValueKind == JsonValueKind.Object)
            {
                ValidateStylesCss(styles, unfiltered, errors);
            }
        }

        if (errors.Count > 0)
        {
            return ThemeSettingsSaveResult.Rejected(errors);
        }

        var normalized = new ThemeSettings
        {
            Variation = variation,
            Options = options,
            Styles = settings.Styles is { ValueKind: JsonValueKind.Object } s ? s.Clone() : null,
        };
        return ThemeSettingsSaveResult.Saved(normalized);
    }

    /// <inheritdoc />
    public IReadOnlyList<StyleVariation> Variations(string themeId) => ThemeRuntime.LoadVariations(ResolveChain(themeId));

    /// <inheritdoc />
    public IReadOnlyList<ThemeOptionDeclaration> Declarations(string themeId) => ThemeRuntime.MergeDeclarations(ResolveChain(themeId));

    /// <summary>Shell 构建时把当前主题存的设置装进运行时（同步，库还没迁移时忽略）。</summary>
    /// <param name="shell">Shell 容器。</param>
    /// <param name="runtime">运行时。</param>
    public static void LoadIntoRuntime(IServiceProvider shell, ThemeRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(shell);
        ArgumentNullException.ThrowIfNull(runtime);
        if (runtime.Theme is not { } theme)
        {
            return;
        }

        try
        {
            using var scope = shell.GetRequiredService<IServiceScopeFactory>().CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<Data.NetPressDbContext>();
            var key = KeyOf(theme.Id);
            var json = db.Settings.AsNoTracking().Where(s => s.Key == key).Select(static s => s.Value).SingleOrDefault();
            if (json is not null && JsonSerializer.Deserialize(json, ThemeSettingsJsonContext.Default.ThemeSettings) is { } stored)
            {
                runtime.ApplySettings(stored);
            }
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or JsonException)
        {
            // 还没迁移或存的值坏了：用主题默认
        }
    }

    private static void ValidateStylesCss(JsonElement styles, bool unfiltered, List<string> errors)
    {
        if (styles.TryGetProperty("css", out var rootCss) && rootCss.ValueKind != JsonValueKind.Null)
        {
            if (rootCss.ValueKind != JsonValueKind.String || rootCss.GetString() is not { } css)
            {
                errors.Add("全局自定义 CSS 必须是字符串");
            }
            else if (css.Length > 65536)
            {
                errors.Add("全局自定义 CSS 不能超过 65536 个字符");
            }
            else if (!IsSafeStylesheet(css, unfiltered))
            {
                errors.Add("全局自定义 CSS 包含不安全语法或外部导入规则");
            }
        }

        if (styles.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Object)
        {
            foreach (var block in blocks.EnumerateObject())
            {
                if (block.Value.ValueKind == JsonValueKind.Object
                    && block.Value.TryGetProperty("css", out var blockCss)
                    && blockCss.ValueKind != JsonValueKind.Null)
                {
                    if (blockCss.ValueKind != JsonValueKind.String || blockCss.GetString() is not { } css
                        || css.Length > 8192 || !IsSafeStylesheet(css, unfiltered))
                    {
                        errors.Add($"区块 {block.Name} 的自定义 CSS 无效或超出限制");
                    }
                }
            }
        }
    }

    private static bool IsSafeStylesheet(string css, bool unfiltered)
    {
        if (!Blocks.BlockCss.IsValidStylesheetText(css))
        {
            return false;
        }

        if (unfiltered)
        {
            return true;
        }

        return !css.Contains("@import", StringComparison.OrdinalIgnoreCase)
            && !css.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
            && !css.Contains("expression(", StringComparison.OrdinalIgnoreCase)
            && !css.Contains("-moz-binding:", StringComparison.OrdinalIgnoreCase)
            && !css.Contains("behavior:", StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<ThemeInfo> ResolveChain(string themeId)
    {
        try
        {
            return _themes.ResolveChain(themeId);
        }
        catch (InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>按声明逐项校验与归一化：未声明的名字、类型不符、select 不在可选值里、颜色格式、ID 不是正整数都报错；HTML 按能力清洗。</summary>
    private JsonElement Normalize(IReadOnlyList<ThemeOptionDeclaration> declarations, JsonElement? values, bool unfiltered, List<string> errors)
    {
        var result = new JsonObject();
        if (values is not { ValueKind: JsonValueKind.Object } given)
        {
            return JsonSerializer.SerializeToElement(result, JsonNodeContext.Default.JsonObject);
        }

        foreach (var property in given.EnumerateObject())
        {
            var declaration = declarations.FirstOrDefault(d => d.Name == property.Name);
            if (declaration is null)
            {
                errors.Add($"选项 {property.Name} 没有在主题清单里声明");
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                continue;   // 回到默认
            }

            var node = NormalizeValue(declaration, property.Value, unfiltered, errors, property.Name);
            if (node is not null)
            {
                result[property.Name] = node;
            }
        }

        return JsonSerializer.SerializeToElement(result, JsonNodeContext.Default.JsonObject);
    }

    private JsonNode? NormalizeValue(ThemeOptionDeclaration declaration, JsonElement value, bool unfiltered, List<string> errors, string path)
    {
        switch (declaration.Type)
        {
            case ThemeOptionTypes.Boolean:
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return JsonValue.Create(value.GetBoolean());
                }

                if (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsedBool))
                {
                    return JsonValue.Create(parsedBool);
                }

                errors.Add($"选项 {path} 必须是 true / false");
                return null;
            case ThemeOptionTypes.Number:
                if (value.ValueKind == JsonValueKind.Number)
                {
                    return JsonValue.Create(value.GetDecimal());
                }

                if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedNumber))
                {
                    return JsonValue.Create(parsedNumber);
                }

                errors.Add($"选项 {path} 必须是数字");
                return null;
            case ThemeOptionTypes.Select:
                if (value.ValueKind == JsonValueKind.String && declaration.Options.Contains(value.GetString()!, StringComparer.Ordinal))
                {
                    return JsonValue.Create(value.GetString());
                }

                errors.Add($"选项 {path} 只能是：{string.Join(" / ", declaration.Options)}");
                return null;
            case ThemeOptionTypes.Color:
                if (value.ValueKind == JsonValueKind.String && ColorPattern().IsMatch(value.GetString()!))
                {
                    return JsonValue.Create(value.GetString()!.ToLowerInvariant());
                }

                errors.Add($"选项 {path} 必须是 #rgb / #rrggbb / #rrggbbaa 颜色");
                return null;
            case ThemeOptionTypes.Media or ThemeOptionTypes.Menu or ThemeOptionTypes.Content:
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id) && id > 0)
                {
                    return JsonValue.Create(id);
                }

                if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedId) && parsedId > 0)
                {
                    return JsonValue.Create(parsedId);
                }

                errors.Add($"选项 {path} 必须是正整数 ID");
                return null;
            case ThemeOptionTypes.Html:
                if (value.ValueKind == JsonValueKind.String)
                {
                    return JsonValue.Create(unfiltered ? value.GetString() : _sanitizer.SanitizeBlock(value.GetString()!));
                }

                errors.Add($"选项 {path} 必须是字符串");
                return null;
            case ThemeOptionTypes.List:
                if (value.ValueKind != JsonValueKind.Array)
                {
                    errors.Add($"选项 {path} 必须是数组");
                    return null;
                }

                var list = new JsonArray();
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        errors.Add($"选项 {path}[{index}] 必须是对象");
                        index++;
                        continue;
                    }

                    var entry = new JsonObject();
                    foreach (var sub in item.EnumerateObject())
                    {
                        var subDeclaration = declaration.Item.FirstOrDefault(d => d.Name == sub.Name);
                        if (subDeclaration is null)
                        {
                            errors.Add($"选项 {path}[{index}].{sub.Name} 没有声明");
                            continue;
                        }

                        var normalized = NormalizeValue(subDeclaration, sub.Value, unfiltered, errors, $"{path}[{index}].{sub.Name}");
                        if (normalized is not null)
                        {
                            entry[sub.Name] = normalized;
                        }
                    }

                    list.Add(entry);
                    index++;
                }

                return list;
            default:
                if (value.ValueKind == JsonValueKind.String)
                {
                    return JsonValue.Create(value.GetString());
                }

                if (value.ValueKind == JsonValueKind.Number)
                {
                    return JsonValue.Create(value.GetRawText());
                }

                errors.Add($"选项 {path} 必须是字符串");
                return null;
        }
    }

    [GeneratedRegex("^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();
}
