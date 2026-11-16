using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents.Fields;
using NetPress.Localization;
using NetPress.Menus;
using NetPress.Themes;

namespace NetPress.Admin.Services;

/// <summary>主题设置页（35 P17）的四个分组。</summary>
public static class ThemeSettingsTabs
{
    /// <summary>选项（清单 <c>options</c> 声明）。</summary>
    public const string Options = "options";

    /// <summary>风格变体。</summary>
    public const string Variation = "variation";

    /// <summary>全局样式（设计令牌 + 自定义 CSS）。</summary>
    public const string Styles = "styles";

    /// <summary>区域。</summary>
    public const string Regions = "regions";

    /// <summary>把查询串里的 <c>tab</c> 归一化；不认识的回到选项。</summary>
    /// <param name="value">查询串里的值。</param>
    /// <returns>分组名。</returns>
    public static string Normalize(string? value) => value switch
    {
        Variation => Variation,
        Styles => Styles,
        Regions => Regions,
        _ => Options,
    };
}

/// <summary>选项的一个分组（清单里的 <c>group</c>；没写 group 的归到第一组）。</summary>
/// <param name="Label">分组名。</param>
/// <param name="Fields">这一组的字段定义，按清单顺序。</param>
public sealed record ThemeOptionGroup(string Label, IReadOnlyList<FieldDefinition> Fields);

/// <summary>一个风格变体的选项。</summary>
/// <param name="Id">变体 ID；空串为「不用变体」。</param>
/// <param name="Title">显示名。</param>
/// <param name="Description">一句说明。</param>
public sealed record ThemeVariationChoice(string Id, string Title, string? Description);

/// <summary>一个设计令牌的输入框。</summary>
/// <param name="Name">表单控件名。</param>
/// <param name="Label">标签。</param>
/// <param name="ThemeValue">主题声明的值（没有覆盖时的实际效果）。</param>
/// <param name="Value">用户覆盖的值；没覆盖为 <see langword="null"/>。</param>
/// <param name="Color">是否颜色（用 <c>color</c> 输入）。</param>
public sealed record ThemeTokenInput(string Name, string Label, string ThemeValue, string? Value, bool Color);

/// <summary>设计令牌的一组（调色板 / 字体 / 字号 / 布局宽度）。</summary>
/// <param name="Label">分组名。</param>
/// <param name="Tokens">令牌。</param>
public sealed record ThemeTokenGroup(string Label, IReadOnlyList<ThemeTokenInput> Tokens);

/// <summary>一个区域的现状。</summary>
/// <param name="Name">区域名（清单 <c>regions</c> 的键）。</param>
/// <param name="Label">显示名。</param>
/// <param name="Count">区块数（含子区块）。</param>
/// <param name="Kinds">区块种类计数，如「段落 × 3」。</param>
/// <param name="Lines">前几段文字。</param>
public sealed record ThemeRegionRow(string Name, string Label, int Count, IReadOnlyList<string> Kinds, IReadOnlyList<string> Lines);

/// <summary>主题设置页的全部数据。</summary>
public sealed record ThemeSettingsModel
{
    /// <summary>主题清单。</summary>
    public required ThemeManifest Theme { get; init; }

    /// <summary>父主题清单；没有父主题为 <see langword="null"/>。</summary>
    public ThemeManifest? Parent { get; init; }

    /// <summary>是不是当前启用的主题。</summary>
    public bool Active { get; init; }

    /// <summary>当前分组。</summary>
    public string Tab { get; init; } = ThemeSettingsTabs.Options;

    /// <summary>已存的设置。</summary>
    public ThemeSettings Stored { get; init; } = ThemeSettings.Empty;

    internal ThemeStyleTimeline? Timeline { get; init; }

    /// <summary>选项声明（含父主题的）。</summary>
    public IReadOnlyList<ThemeOptionDeclaration> Declarations { get; init; } = [];

    /// <summary>选项按分组。</summary>
    public IReadOnlyList<ThemeOptionGroup> Groups { get; init; } = [];

    /// <summary>选项的有效值（已存值叠加默认值），编辑器形状。</summary>
    public IReadOnlyDictionary<string, JsonElement> Values { get; init; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

    /// <summary>已自定义（存过值）的选项名。</summary>
    public IReadOnlySet<string> Customized { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>各选项的默认值提示；没有默认值的不在里面。</summary>
    public IReadOnlyDictionary<string, string> Defaults { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>可选的风格变体（含父主题的），第一项是「不用变体」。</summary>
    public IReadOnlyList<ThemeVariationChoice> Variations { get; init; } = [];

    /// <summary>设计令牌。</summary>
    public IReadOnlyList<ThemeTokenGroup> Tokens { get; init; } = [];

    /// <summary>自定义 CSS。</summary>
    public string Css { get; init; } = "";

    /// <summary>区域。</summary>
    public IReadOnlyList<ThemeRegionRow> Regions { get; init; } = [];

    /// <summary>要不要弹「重置为默认」的危险确认。</summary>
    public bool Resetting { get; init; }

    /// <summary>上一次提交的汇总错误。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>上一次提交的逐字段错误（选项名 → 错误）。</summary>
    public IReadOnlyDictionary<string, string> FieldErrors { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>已自定义的选项数。</summary>
    public int CustomizedCount => Customized.Count;
}

/// <summary>保存一组设置的结果。</summary>
/// <param name="Errors">汇总错误；空表示成功。</param>
/// <param name="FieldErrors">逐字段错误。</param>
public sealed record ThemeSettingsOutcome(IReadOnlyList<string> Errors, IReadOnlyDictionary<string, string> FieldErrors)
{
    /// <summary>成功。</summary>
    public static ThemeSettingsOutcome Ok { get; } = new([], new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>有没有成功。</summary>
    public bool Succeeded => Errors.Count == 0 && FieldErrors.Count == 0;

    /// <summary>只有汇总错误。</summary>
    /// <param name="messages">错误。</param>
    /// <returns>结果。</returns>
    public static ThemeSettingsOutcome Failed(IReadOnlyList<string> messages) => new(messages, new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>
/// 主题设置页（35 P17）的数据：清单声明的选项映射成<em>内容字段的同一套</em>字段定义（37 §四：主题选项与内容字段共用编辑器注册表），
/// 风格变体 / 全局样式 / 区域各自读写自己的存储。选项值的形状以 <see cref="IThemeSettingsStore"/> 为准，
/// 和字段编辑器形状不一致的两种（<c>content</c> 存 ID、<c>list</c> 存数组）在这里来回转换。请求作用域。
/// </summary>
public sealed partial class ThemeSettingsService(
    IThemeCatalog themes,
    IThemeSettingsStore settings,
    IRegionStore regions,
    IMenuStore menus,
    IAdminFieldEditorRegistry editors,
    IServiceProvider services,
    IStringLocalizer translator)
{
    /// <summary>设计令牌输入的控件名前缀。</summary>
    public const string TokenPrefix = "token.";

    /// <summary>自定义 CSS 的控件名。</summary>
    public const string CssField = "css";

    /// <summary>风格变体单选的控件名。</summary>
    public const string VariationField = "variation";

    /// <summary>区域纯文本框的控件名前缀。</summary>
    public const string RegionTextPrefix = "text.";

    /// <summary>区域按钮的控件名（值是 <c>save:{区域}</c> 或 <c>clear:{区域}</c>）。</summary>
    public const string RegionOpField = "op";

    private static readonly Dictionary<string, string> BlockLabels = new(StringComparer.Ordinal)
    {
        ["core/paragraph"] = I18n.Mark("Commands.Paragraph"),
        ["core/heading"] = I18n.Mark("Decorations.Title"),
        ["core/image"] = I18n.Mark("Image.Image"),
        ["core/list"] = I18n.Mark("Common.List"),
        ["core/list-item"] = I18n.Mark("Main.ListItem"),
        ["core/quote"] = I18n.Mark("Common.Quote"),
        ["core/code"] = I18n.Mark("Decorations.Code"),
        ["core/html"] = "HTML",
        ["core/separator"] = I18n.Mark("ThemeSettings.Separator"),
        ["core/group"] = I18n.Mark("ThemeSettings.Group"),
        ["core/columns"] = I18n.Mark("ThemeSettings.Columns"),
        ["core/column"] = I18n.Mark("ThemeOptions.Column"),
    };

    /// <summary>读一页。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="tab">当前分组。</param>
    /// <param name="resetting">要不要弹重置确认。</param>
    /// <param name="activeTheme">当前启用的主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>数据；主题不存在为 <see langword="null"/>。</returns>
    public Task<ThemeSettingsModel?> LoadAsync(string themeId, string? tab, bool resetting, string? activeTheme, CancellationToken cancellationToken = default) =>
        LoadAsync(themeId, tab, resetting, activeTheme, true, cancellationToken);

    internal Task<ThemeSettingsModel?> LoadPreviewAsync(string themeId, CancellationToken cancellationToken) =>
        LoadAsync(themeId, null, false, themeId, false, cancellationToken);

    private async Task<ThemeSettingsModel?> LoadAsync(string themeId, string? tab, bool resetting, string? activeTheme, bool includeRegions, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (themes.Find(themeId) is not { } manifest)
        {
            return null;
        }

        var declarations = settings.Declarations(themeId);
        var timeline = includeRegions && activeTheme == themeId && themeId == "twentytwentyfive" &&
            services.GetService(typeof(IThemeStyleHistory)) is IThemeStyleHistory history
            ? await history.ListAsync(themeId, cancellationToken) : null;
        var stored = timeline?.Settings ?? await settings.GetAsync(themeId, cancellationToken);
        var menuList = await menus.AllAsync(cancellationToken);
        var fields = declarations.ToDictionary(static d => d.Name, d => ToField(d, menuList, translator), StringComparer.Ordinal);
        return new ThemeSettingsModel
        {
            Theme = manifest,
            Parent = manifest.Parent is { } parent ? themes.Find(parent) : null,
            Active = string.Equals(manifest.Id, activeTheme, StringComparison.Ordinal),
            Tab = ThemeSettingsTabs.Normalize(tab),
            Stored = stored,
            Timeline = timeline,
            Declarations = declarations,
            Groups = Group(declarations, fields, translator),
            Values = Effective(declarations, stored.Options),
            Customized = Names(stored.Options),
            Defaults = Defaults(declarations, translator),
            Variations = Choices(themeId),
            Tokens = Tokens(themeId, stored.Styles),
            Css = Css(stored.Styles),
            Regions = includeRegions ? await RegionRowsAsync(themeId, cancellationToken) : [],
            Resetting = resetting,
        };
    }

    /// <summary>读选项表单：走字段编辑器注册表，再把 <c>content</c> / <c>list</c> 转回存储形状。</summary>
    /// <param name="model">当前数据。</param>
    /// <param name="form">提交的表单。</param>
    /// <returns>存储形状的值与逐字段错误。</returns>
    public AdminFieldFormResult ParseOptions(ThemeSettingsModel model, IFormCollection form)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(form);
        var fields = model.Groups.SelectMany(static g => g.Fields).ToArray();
        var read = AdminFieldForm.Read(fields, form, services, editors);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(read.Errors, StringComparer.Ordinal);
        foreach (var (name, value) in read.Values)
        {
            if (model.Declarations.FirstOrDefault(d => d.Name == name) is not { } declaration)
            {
                continue;
            }

            var (stored, error) = ToStore(declaration, value, translator);
            if (error is not null)
            {
                errors[name] = error;
            }
            else if (stored is { } element)
            {
                values[name] = element;
            }
        }

        return new AdminFieldFormResult(values, errors);
    }

    /// <summary>没保存成时页面要显示的值：原来的有效值叠上这次读到的（读失败的字段回到原值，错误写在它旁边）。</summary>
    /// <param name="model">当前数据。</param>
    /// <param name="read">读表单的结果。</param>
    /// <returns>编辑器形状的值。</returns>
    public static IReadOnlyDictionary<string, JsonElement> Redisplay(ThemeSettingsModel model, AdminFieldFormResult read)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(read);
        var shown = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var declaration in model.Declarations)
        {
            if (read.Errors.ContainsKey(declaration.Name))
            {
                if (model.Values.TryGetValue(declaration.Name, out var kept))
                {
                    shown[declaration.Name] = kept;
                }
            }
            else if (read.Values.TryGetValue(declaration.Name, out var given))
            {
                shown[declaration.Name] = ToEditor(declaration, given);
            }
        }

        return shown;
    }

    /// <summary>只替换选项值（变体与用户样式不动）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="values">存储形状的选项值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ThemeSettingsOutcome> SaveOptionsAsync(string themeId, IReadOnlyDictionary<string, JsonElement> values, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(values);
        var current = await settings.GetAsync(themeId, cancellationToken);
        var result = await settings.SaveAsync(themeId, current with { Options = Options(settings.Declarations(themeId), values) }, cancellationToken);
        return result.Vetoed ? new ThemeSettingsOutcome(result.Messages, Blame(result.Messages, settings.Declarations(themeId))) : ThemeSettingsOutcome.Ok;
    }

    internal async Task<ThemeSettingsOutcome> SaveDesignAsync(ThemeSettingsModel model, IFormCollection form, AdminFieldFormResult read, CancellationToken cancellationToken)
    {
        var draft = await DesignDraftAsync(model, form, read, previewing: false, cancellationToken);
        if (draft is null)
            return ThemeSettingsOutcome.Failed([translator["ThemeDesign.InvalidDraft"].Value]);
        var result = services.GetService(typeof(IThemeStyleHistory)) is IThemeStyleHistory history
            ? int.TryParse(form[DesignVersionField], NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
                ? await history.SaveAsync(model.Theme.Id, draft, version, cancellationToken) : null
            : await settings.SaveAsync(model.Theme.Id, draft, cancellationToken);
        if (result is null)
            return ThemeSettingsOutcome.Failed([translator["ThemeDesign.StaleDraft"].Value]);
        return result.Vetoed ? new ThemeSettingsOutcome(result.Messages, Blame(result.Messages, model.Declarations)) : ThemeSettingsOutcome.Ok;
    }

    private static JsonElement Options(IReadOnlyList<ThemeOptionDeclaration> declarations, IReadOnlyDictionary<string, JsonElement> values)
    {
        var options = new JsonObject();
        foreach (var (name, value) in values)
        {
            // 和清单默认值一样的不存：这样「已自定义」才有意义（选项值整体替换，不存也不会丢）
            if (declarations.FirstOrDefault(d => d.Name == name) is { } declaration && IsDefault(declaration, value))
            {
                continue;
            }

            options[name] = JsonNode.Parse(value.GetRawText());
        }

        using var document = JsonDocument.Parse(options.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>只换风格变体。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="variation">变体 ID；空为不用变体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ThemeSettingsOutcome> SaveVariationAsync(string themeId, string? variation, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var current = await settings.GetAsync(themeId, cancellationToken);
        var result = await settings.SaveAsync(themeId, current with
        {
            Variation = string.IsNullOrWhiteSpace(variation) ? null : variation,
            Styles = ClearPresetSelection(current.Styles),
        }, cancellationToken);
        return result.Vetoed ? ThemeSettingsOutcome.Failed(result.Messages) : ThemeSettingsOutcome.Ok;
    }

    /// <summary>只换用户全局样式（设计令牌覆盖 + 自定义 CSS）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="model">当前数据（要用它判断哪些令牌是真覆盖）。</param>
    /// <param name="form">提交的表单。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ThemeSettingsOutcome> SaveStylesAsync(string themeId, ThemeSettingsModel model, IFormCollection form, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(form);
        var current = await settings.GetAsync(themeId, cancellationToken);
        var result = await settings.SaveAsync(themeId, current with { Styles = ParseStyles(model with { Stored = current }, form) }, cancellationToken);
        return result.Vetoed ? ThemeSettingsOutcome.Failed(result.Messages) : ThemeSettingsOutcome.Ok;
    }

    /// <summary>清空这个主题存的全部设置（选项、变体、用户样式；区域内容不动）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ThemeSettingsOutcome> ResetAsync(string themeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        var result = await settings.SaveAsync(themeId, ThemeSettings.Empty, cancellationToken);
        return result.Vetoed ? ThemeSettingsOutcome.Failed(result.Messages) : ThemeSettingsOutcome.Ok;
    }

    /// <summary>纯文本填入一个区域（空行分段，替换原有内容）。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="text">纯文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ThemeSettingsOutcome> FillRegionAsync(string themeId, string region, string? text, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (Declared(themeId, region) is { } declared)
        {
            return declared;
        }

        var tree = BlockTree.FromText(text ?? "");
        if (tree.IsEmpty)
        {
            return ThemeSettingsOutcome.Failed([translator["ThemeSettings.TheTextToFillInIsEmpty"].Value]);
        }

        await regions.SaveAsync(themeId, region, tree, cancellationToken);
        return ThemeSettingsOutcome.Ok;
    }

    /// <summary>清空一个区域。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<ThemeSettingsOutcome> ClearRegionAsync(string themeId, string region, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themeId);
        if (Declared(themeId, region) is { } declared)
        {
            return declared;
        }

        await regions.DeleteAsync(themeId, region, cancellationToken);
        return ThemeSettingsOutcome.Ok;
    }

    /// <summary>一个选项当前有没有默认值提示。</summary>
    /// <param name="model">数据。</param>
    /// <param name="name">选项名。</param>
    /// <returns>提示；没有为 <see langword="null"/>。</returns>
    public static string? DefaultHint(ThemeSettingsModel model, string name)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model.Defaults.TryGetValue(name, out var text) ? text : null;
    }

    private ThemeSettingsOutcome? Declared(string themeId, string region)
    {
        if (themes.Find(themeId) is not { } manifest)
        {
            return ThemeSettingsOutcome.Failed([translator["ThemeAction.TheThemeDoesNotExist", themeId].Value]);
        }

        return RegionLabels(manifest).ContainsKey(region) ? null : ThemeSettingsOutcome.Failed([translator["ThemeSettings.TheThemeDoesNotDeclareTheArea", region].Value]);
    }

    private Dictionary<string, string> RegionLabels(ThemeManifest manifest)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var level in Chain(manifest))
        {
            foreach (var (name, label) in level.Regions)
            {
                result[name] = translator[label].Value;
            }
        }

        return result;
    }

    // 从根（父主题）到叶（这个主题）：后面的层覆盖前面的
    private List<ThemeManifest> Chain(ThemeManifest manifest)
    {
        var chain = new List<ThemeManifest> { manifest };
        var seen = new HashSet<string>(StringComparer.Ordinal) { manifest.Id };
        var current = manifest;
        while (current.Parent is { } parent && seen.Add(parent) && themes.Find(parent) is { } found)
        {
            chain.Insert(0, found);
            current = found;
        }

        return chain;
    }

    private async Task<IReadOnlyList<ThemeRegionRow>> RegionRowsAsync(string themeId, CancellationToken cancellationToken)
    {
        if (themes.Find(themeId) is not { } manifest)
        {
            return [];
        }

        var contents = (await regions.ListAsync(themeId, cancellationToken)).ToDictionary(static r => r.Region, static r => r.Body, StringComparer.Ordinal);
        var rows = new List<ThemeRegionRow>();
        foreach (var (name, label) in RegionLabels(manifest).OrderBy(static r => r.Key, StringComparer.Ordinal))
        {
            var tree = contents.TryGetValue(name, out var body) ? body : BlockTree.Empty;
            var flat = Flatten(tree.Blocks).ToArray();
            var kinds = flat.GroupBy(static b => b.Type, StringComparer.Ordinal)
                .Select(g => translator["ThemeSettings.Label", translator[BlockLabels.GetValueOrDefault(g.Key, g.Key)].Value, g.Count().ToString(CultureInfo.InvariantCulture)].Value)
                .ToArray();
            var lines = flat.Select(static b => b.GetString("text") ?? b.GetString("content"))
                .Where(static t => !string.IsNullOrWhiteSpace(t))
                .Select(static t => PlainText(t!))
                .Take(3)
                .ToArray();
            rows.Add(new ThemeRegionRow(name, label, flat.Length, kinds, lines));
        }

        return rows;
    }

    private static IEnumerable<Block> Flatten(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            yield return block;
            foreach (var child in Flatten(block.Children))
            {
                yield return child;
            }
        }
    }

    private static string PlainText(string html)
    {
        var builder = new StringBuilder(html.Length);
        var inside = false;
        foreach (var c in html)
        {
            if (c == '<')
            {
                inside = true;
            }
            else if (c == '>')
            {
                inside = false;
            }
            else if (!inside)
            {
                builder.Append(c);
            }
        }

        return System.Net.WebUtility.HtmlDecode(builder.ToString()).Trim();
    }

    private List<ThemeVariationChoice> Choices(string themeId)
    {
        var result = new List<ThemeVariationChoice> { new("", translator["ThemeSettings.NoVariation"].Value, translator["ThemeSettings.UseTheThemeSOwnDesignTokens"].Value) };
        foreach (var variation in settings.Variations(themeId))
        {
            result.Add(new ThemeVariationChoice(variation.Id, translator[variation.Title].Value, null));
        }

        return result;
    }

    private List<ThemeTokenGroup> Tokens(string themeId, JsonElement? userStyles)
    {
        if (themes.Find(themeId) is not { } manifest)
        {
            return [];
        }

        var overrides = userStyles is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("settings", out var declared) ? declared : (JsonElement?)null;
        var palette = new List<ThemeTokenInput>();
        var families = new List<ThemeTokenInput>();
        var sizes = new List<ThemeTokenInput>();
        var layout = new List<ThemeTokenInput>();
        foreach (var level in Chain(manifest))
        {
            if (level.Settings is not { ValueKind: JsonValueKind.Object } levelSettings)
            {
                continue;
            }

            Collect(palette, levelSettings, "color", "palette", TokenPrefix + "color.", color: true, overrides);
            Collect(families, levelSettings, "typography", "fontFamilies", TokenPrefix + "fontFamily.", color: false, overrides);
            Collect(sizes, levelSettings, "typography", "fontSizes", TokenPrefix + "fontSize.", color: false, overrides);
            if (levelSettings.TryGetProperty("layout", out var levelLayout) && levelLayout.ValueKind == JsonValueKind.Object)
            {
                Put(layout, levelLayout, "contentSize", translator["ThemeSettings.ContentWidth"].Value, TokenPrefix + "layout.contentSize", OverrideText(overrides, "layout", "contentSize"));
                Put(layout, levelLayout, "wideSize", translator["ThemeSettings.WideWidth"].Value, TokenPrefix + "layout.wideSize", OverrideText(overrides, "layout", "wideSize"));
            }
        }

        var groups = new List<ThemeTokenGroup>();
        Add(groups, translator["Colorcontrol.Palette"].Value, palette);
        Add(groups, translator["TypographyPanel.Font"].Value, families);
        Add(groups, translator["TypographyPanel.FontSize"].Value, sizes);
        Add(groups, translator["ThemeSettings.LayoutWidth"].Value, layout);
        return groups;

        static void Add(List<ThemeTokenGroup> groups, string label, List<ThemeTokenInput> tokens)
        {
            if (tokens.Count > 0)
            {
                groups.Add(new ThemeTokenGroup(label, tokens));
            }
        }
    }

    private static void Collect(List<ThemeTokenInput> into, JsonElement levelSettings, string section, string property, string prefix, bool color, JsonElement? overrides)
    {
        if (!levelSettings.TryGetProperty(section, out var node) || node.ValueKind != JsonValueKind.Object
            || !node.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("slug", out var slug) || slug.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = slug.GetString()!;
            var label = item.TryGetProperty("name", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString()! : name;
            var token = new ThemeTokenInput(prefix + name, label, value.GetString()!, OverrideSlug(overrides, section, property, name), color);
            var index = into.FindIndex(existing => string.Equals(existing.Name, token.Name, StringComparison.Ordinal));
            if (index < 0)
            {
                into.Add(token);
            }
            else
            {
                into[index] = token;
            }
        }
    }

    private static void Put(List<ThemeTokenInput> into, JsonElement node, string property, string label, string name, string? value)
    {
        if (!node.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var token = new ThemeTokenInput(name, label, element.GetString()!, value, false);
        var index = into.FindIndex(existing => string.Equals(existing.Name, name, StringComparison.Ordinal));
        if (index < 0)
        {
            into.Add(token);
        }
        else
        {
            into[index] = token;
        }
    }

    private static string? OverrideSlug(JsonElement? overrides, string section, string property, string slug)
    {
        if (overrides is not { ValueKind: JsonValueKind.Object } root
            || !root.TryGetProperty(section, out var node) || node.ValueKind != JsonValueKind.Object
            || !node.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("slug", out var found) && found.ValueKind == JsonValueKind.String && found.GetString() == slug
                && item.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static string? OverrideText(JsonElement? overrides, string section, string property) =>
        overrides is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty(section, out var node) && node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string Css(JsonElement? userStyles) =>
        userStyles is { ValueKind: JsonValueKind.Object } root
        && root.TryGetProperty("styles", out var node) && node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty("css", out var css) && css.ValueKind == JsonValueKind.String
            ? css.GetString()!
            : "";

    /// <summary>
    /// 读全局样式表单：令牌为空（颜色为「和主题声明的一样」）就不算覆盖；自定义 CSS 去掉 <c>&lt;</c> <c>&gt;</c>
    /// （CSS 里用不到，留着能逃出 <c>style</c> 块）。结果形状与主题的 <c>styles/*.json</c> 相同：<c>{ settings, styles }</c>。
    /// </summary>
    private static JsonElement? ParseStyles(ThemeSettingsModel model, IFormCollection form, bool keepExplicitDefaults = false, bool includeCss = true)
    {
        var result = model.Stored.Styles is { ValueKind: JsonValueKind.Object } stored
            ? (JsonObject)JsonNode.Parse(stored.GetRawText())!
            : new JsonObject();
        var designSettings = result["settings"] as JsonObject ?? new JsonObject();
        foreach (var token in model.Tokens.SelectMany(static g => g.Tokens))
        {
            if (!form.ContainsKey(token.Name))
            {
                continue;
            }

            var text = form[token.Name].ToString().Trim();
            var value = text.Length == 0 || (!keepExplicitDefaults && string.Equals(text, token.ThemeValue, StringComparison.OrdinalIgnoreCase)) ? null : text;
            var parts = token.Name.Split('.', 3);
            switch (parts[1])
            {
                case "color":
                    SetPreset(designSettings, "color", "palette", parts[2], value);
                    break;
                case "fontFamily":
                    SetPreset(designSettings, "typography", "fontFamilies", parts[2], value);
                    break;
                case "fontSize":
                    SetPreset(designSettings, "typography", "fontSizes", parts[2], value);
                    break;
                case "layout":
                    SetProperty(designSettings, "layout", parts[2], value);
                    break;
            }
        }

        if (designSettings.Count == 0)
        {
            result.Remove("settings");
        }
        else if (designSettings.Parent is null)
        {
            result["settings"] = designSettings;
        }

        if (includeCss && form.ContainsKey(CssField))
        {
            var css = form[CssField].ToString().Trim();
            if (!keepExplicitDefaults && !BlockCss.IsValidStylesheetText(css))
                css = new string([.. css.Where(static c => c is not ('<' or '>'))]);
            SetProperty(result, "styles", "css", css.Length > 0 ? css : null);
        }

        if (result.Count == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(result.ToJsonString());
        return document.RootElement.Clone();
    }

    private static void SetProperty(JsonObject root, string group, string name, string? value)
    {
        if (value is null)
        {
            if (root[group] is JsonObject existing && existing.Remove(name) && existing.Count == 0)
            {
                root.Remove(group);
            }
            return;
        }

        var section = GetSection(root, group);
        section[name] = value;
    }

    private static void SetPreset(JsonObject root, string group, string name, string slug, string? value)
    {
        if (value is null && (root[group] is not JsonObject existing || existing[name] is not JsonArray))
        {
            return;
        }

        var section = GetSection(root, group);
        var array = section[name] as JsonArray;
        if (array is null)
        {
            array = [];
            section[name] = array;
        }

        var match = array.OfType<JsonObject>().FirstOrDefault(preset => preset["slug"] is JsonValue key && key.TryGetValue<string>(out var text) && text == slug);
        if (value is null)
        {
            if (match is not null)
            {
                array.Remove(match);
            }
            if (array.Count == 0)
            {
                section.Remove(name);
                if (section.Count == 0)
                {
                    root.Remove(group);
                }
            }
        }
        else if (match is not null)
        {
            match["value"] = value;
        }
        else
        {
            array.Add(new JsonObject { ["slug"] = slug, ["value"] = value });
        }
    }

    private static JsonObject GetSection(JsonObject root, string group)
    {
        if (root[group] is JsonObject section)
        {
            return section;
        }
        section = new JsonObject();
        root[group] = section;
        return section;
    }

    /// <summary>把清单声明映射成字段定义（名字可能不是 snake_case，所以直接构造，不走 <c>FieldsBuilder</c> 的校验）。</summary>
    private static FieldDefinition ToField(ThemeOptionDeclaration declaration, IReadOnlyList<Menu> menus, IStringLocalizer translator)
    {
        var type = declaration.Type switch
        {
            ThemeOptionTypes.Boolean => FieldTypes.Boolean,
            ThemeOptionTypes.Number => FieldTypes.Decimal,
            ThemeOptionTypes.Select or ThemeOptionTypes.Menu => FieldTypes.Select,
            ThemeOptionTypes.Color => FieldTypes.Color,
            ThemeOptionTypes.Media => FieldTypes.Media,
            ThemeOptionTypes.Content => FieldTypes.Relation,
            ThemeOptionTypes.Html or ThemeOptionTypes.List => FieldTypes.Textarea,
            _ => FieldTypes.Text,
        };

        var fieldSettings = declaration.Type switch
        {
            ThemeOptionTypes.Select => JsonSerializer.SerializeToElement(new SelectSettings { Options = declaration.Options }, FieldJsonContext.Default.SelectSettings),
            // 菜单下拉的值是菜单 ID；选项列表没有「标签 ≠ 值」的写法，所以 ID 对应的名字写在说明里
            ThemeOptionTypes.Menu => JsonSerializer.SerializeToElement(new SelectSettings { Options = [.. menus.Select(static m => m.Id.ToString(CultureInfo.InvariantCulture))] }, FieldJsonContext.Default.SelectSettings),
            // 主题选项只存内容 ID（不带类型），所以目标类型留空，输入框只收数字
            ThemeOptionTypes.Content => JsonSerializer.SerializeToElement(new RelationSettings { Target = "" }, FieldJsonContext.Default.RelationSettings),
            _ => (JsonElement?)null,
        };

        var own = declaration.Description is { Length: > 0 } text ? translator[text].Value : declaration.Description;
        var description = declaration.Type switch
        {
            ThemeOptionTypes.Menu => Join(own, menus.Count == 0 ? translator["ThemeSettings.NoMenusYet"].Value : translator["ThemeSettings.Menu", string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), menus.Select(static m => $"{m.Id.ToString(CultureInfo.InvariantCulture)} = {m.Name}"))].Value),
            ThemeOptionTypes.List => Join(own, declaration.Item.Count == 0 ? translator["ThemeOptions.JsonListHelp"].Value : translator["ThemeOptions.JsonListKeysHelp", string.Join(translator.TranslateContext("列表分隔符", "AdminNotice.Label"), declaration.Item.Select(static i => i.Name))].Value),
            ThemeOptionTypes.Html => Join(own, translator["ThemeSettings.AnHTMLSnippetSanitizedOnSaveAccordingToYourCapabilities"].Value),
            _ => own,
        };

        return new FieldDefinition
        {
            Name = declaration.Name,
            Label = translator[declaration.Label].Value,
            Type = type,
            Description = description,
            Settings = fieldSettings,
        };
    }

    private static string? Join(string? first, string second) =>
        string.IsNullOrWhiteSpace(first) ? second : first.TrimEnd() + " " + second;

    private static List<ThemeOptionGroup> Group(IReadOnlyList<ThemeOptionDeclaration> declarations, Dictionary<string, FieldDefinition> fields, IStringLocalizer translator)
    {
        var groups = new List<ThemeOptionGroup>();
        var buckets = new Dictionary<string, List<FieldDefinition>>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            // 没写 group 的归到第一组
            var label = string.IsNullOrWhiteSpace(declaration.Group) ? translator["ServiceCollectionExtensions.General"].Value : declaration.Group.Trim();
            if (!buckets.TryGetValue(label, out var bucket))
            {
                bucket = [];
                buckets[label] = bucket;
                groups.Add(new ThemeOptionGroup(label, bucket));
            }

            bucket.Add(fields[declaration.Name]);
        }

        return groups;
    }

    /// <summary>有效值：清单默认值被已存值覆盖，再转成编辑器认识的形状。</summary>
    private static Dictionary<string, JsonElement> Effective(IReadOnlyList<ThemeOptionDeclaration> declarations, JsonElement? stored)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (declaration.Default is { } fallback && fallback.ValueKind != JsonValueKind.Null)
            {
                values[declaration.Name] = ToEditor(declaration, fallback);
            }
        }

        if (stored is { ValueKind: JsonValueKind.Object } given)
        {
            foreach (var property in given.EnumerateObject())
            {
                if (declarations.FirstOrDefault(d => d.Name == property.Name) is { } declaration)
                {
                    values[property.Name] = ToEditor(declaration, property.Value);
                }
            }
        }

        return values;
    }

    private static bool IsDefault(ThemeOptionDeclaration declaration, JsonElement value) =>
        declaration.Default is { } fallback && string.Equals(fallback.GetRawText(), value.GetRawText(), StringComparison.Ordinal);

    private static HashSet<string> Names(JsonElement? stored)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (stored is { ValueKind: JsonValueKind.Object } given)
        {
            foreach (var property in given.EnumerateObject())
            {
                names.Add(property.Name);
            }
        }

        return names;
    }

    private static Dictionary<string, string> Defaults(IReadOnlyList<ThemeOptionDeclaration> declarations, IStringLocalizer translator)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var declaration in declarations)
        {
            if (declaration.Default is not { } value || value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()!,
                JsonValueKind.True => translator["Announce.On"].Value,
                JsonValueKind.False => translator["Announce.Off"].Value,
                _ => value.GetRawText(),
            };

            if (text.Length > 0)
            {
                result[declaration.Name] = text.Length > 60 ? text[..60] + "…" : text;
            }
        }

        return result;
    }

    /// <summary>存储形状 → 编辑器形状：<c>content</c> 的 ID 包成关联对象，<c>list</c> 的数组摊成 JSON 文本。</summary>
    private static JsonElement ToEditor(ThemeOptionDeclaration declaration, JsonElement value)
    {
        switch (declaration.Type)
        {
            case ThemeOptionTypes.Content when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var id):
                return JsonSerializer.SerializeToElement(new ContentLink { Type = "", Id = id }, FieldJsonContext.Default.ContentLink);
            case ThemeOptionTypes.List when value.ValueKind == JsonValueKind.Array:
                return JsonSerializer.SerializeToElement(value.GetRawText(), FieldJsonContext.Default.String);
            default:
                return value.Clone();
        }
    }

    /// <summary>编辑器形状 → 存储形状。</summary>
    private static (JsonElement? Value, string? Error) ToStore(ThemeOptionDeclaration declaration, JsonElement value, IStringLocalizer translator)
    {
        switch (declaration.Type)
        {
            case ThemeOptionTypes.Content:
                var link = value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0 ? value[0] : value;
                return link.ValueKind == JsonValueKind.Object && link.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number
                    ? (id.Clone(), null)
                    : (null, translator["ThemeSettings.MustBeAContentID", translator[declaration.Label].Value].Value);
            case ThemeOptionTypes.List:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return (null, translator["ThemeSettings.MustBeWrittenAsAJSONArray", translator[declaration.Label].Value].Value);
                }

                var text = value.GetString()!.Trim();
                if (text.Length == 0)
                {
                    return (null, null);
                }

                try
                {
                    using var document = JsonDocument.Parse(text);
                    return document.RootElement.ValueKind == JsonValueKind.Array
                        ? (document.RootElement.Clone(), null)
                        : (null, translator["ThemeSettings.MustBeWrittenAsAJSONArray", translator[declaration.Label].Value].Value);
                }
                catch (JsonException ex)
                {
                    return (null, translator["ThemeSettings.IsNotValidJSON", translator[declaration.Label].Value, ex.Message].Value);
                }

            default:
                return (value, null);
        }
    }

    /// <summary>把存储的拒绝理由（「选项 x …」）挂到对应的选项上。</summary>
    private static Dictionary<string, string> Blame(IReadOnlyList<string> messages, IReadOnlyList<ThemeOptionDeclaration> declarations)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var message in messages)
        {
            var best = declarations
                .Where(d => message.StartsWith("选项 " + d.Name, StringComparison.Ordinal) // i18n: ignore（对照存储给的拒绝理由，不是界面文案）
                    && (message.Length == d.Name.Length + 3 || message[d.Name.Length + 3] is ' ' or '[' or '.'))
                .OrderByDescending(static d => d.Name.Length)
                .FirstOrDefault();
            if (best is not null && !result.ContainsKey(best.Name))
            {
                result[best.Name] = message.EndsWith('。') ? message : message + "。"; // i18n: ignore（只是给存储给的理由补个句号）
            }
        }

        return result;
    }
}
