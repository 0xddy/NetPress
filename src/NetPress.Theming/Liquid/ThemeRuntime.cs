using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Fluid;
using Fluid.Ast;
using Fluid.Values;
using Fluid.ViewEngine;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Themes;
using NetPress.Theming.Views;
using NetPress.Users;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 每个 Shell 一份的主题运行时：主题链、层叠文件提供者、Fluid 解析器与选项（过滤器、成员访问白名单、值转换器、文件提供者、模板缓存）、
/// 视图渲染器、模板解析器、令牌 CSS、主题样式表。每个请求一份的东西（<see cref="TemplateContext"/>、视图模型、<see cref="PageContext"/>）
/// 由 <see cref="FluidPageRenderer"/> 创建。没有主题时只有核心兜底模板。
/// </summary>
public sealed partial class ThemeRuntime : IDisposable, IBlockStyleScopes, IThemeTranslations
{
    /// <summary>Fluid 默认的 <see cref="HtmlEncoder.Default"/> 会把所有非 ASCII 字符（含中文）编成 <c>&amp;#x…;</c> 实体，必须放行全部区域。</summary>
    public static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>模板能看到的视图类型（Fluid 按 snake_case 暴露它们的成员；未放行的引用类型一律 nil）。</summary>
    internal static readonly HashSet<Type> ViewTypes =
    [
        typeof(SiteView), typeof(RequestView), typeof(ContentView), typeof(PaginationView), typeof(ThemeView), typeof(AuthorView), typeof(TermView), typeof(ImageView), typeof(UserView), typeof(MenuItemView), typeof(CommentView),
        typeof(DateArchiveView), typeof(AttachmentView),
    ];

    private readonly ILogger _logger;
    private readonly IHttpContextAccessor? _http;
    private readonly List<IDisposable> _disposables = [];
    private readonly IReadOnlyList<IFileProvider> _layers;
    private ThemeStyleSet _styles;
    private readonly Lock _styleHistoryGate = new();
    private readonly Queue<string> _styleOrder = new();
    private readonly Dictionary<string, string> _styleHistory = new(StringComparer.Ordinal);
    private readonly bool _cacheTemplates;
    private int _revision;
    private readonly SemaphoreSlim _refreshSettings = new(1, 1);
    internal SemaphoreSlim TemplateRefresh { get; } = new(1, 1);
    private System.Collections.Concurrent.ConcurrentDictionary<string, Blocks.BlockTree?> _patterns = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<string> _patternDirectories;
    private readonly Microsoft.Extensions.Localization.IStringLocalizer? _translator;
    private System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _translationTables = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<Blocks.BlockPattern>? _inserterPatterns;

    internal ThemeRuntime(IReadOnlyList<ThemeInfo> chain, IReadOnlyList<string> pluginTemplateDirectories, SiteSnapshot site, ThemingOptions options, ILogger logger, NetPress.Liquid.ILiquidRegistry? liquid = null, IReadOnlyList<string>? patternDirectories = null, Microsoft.Extensions.Localization.IStringLocalizer? translator = null, IHttpContextAccessor? http = null)
    {
        _logger = logger;
        _http = http;
        _translator = translator;
        _cacheTemplates = options.CacheTemplates;
        _patternDirectories = patternDirectories ?? [];
        Chain = chain;
        Theme = chain.Count > 0 ? chain[0] : null;

        var layers = new List<IFileProvider>(chain.Count + pluginTemplateDirectories.Count + 2);
        Overrides = new DatabaseTemplateLayer();
        layers.Add(Overrides);
        foreach (var theme in chain)
        {
            var provider = new PhysicalFileProvider(theme.Directory);
            _disposables.Add(provider);
            layers.Add(provider);
        }

        var activePluginTemplates = new List<string>(pluginTemplateDirectories.Count);
        foreach (var directory in pluginTemplateDirectories)
        {
            if (Directory.Exists(directory))
            {
                activePluginTemplates.Add(directory);
                var layer = new PluginTemplateLayer(directory);
                _disposables.Add(layer);
                layers.Add(layer);
            }
        }

        Core = new EmbeddedTemplateProvider();
        layers.Add(Core);
        _layers = layers;
        Files = new LayeredFileProvider(options.CacheTemplates, layers);

        Options = new FluidViewEngineOptions
        {
            ViewsFileProvider = Files,
            PartialsFileProvider = Files,
            TrackFileChanges = !options.CacheTemplates,
            TextEncoder = Encoder,
        };
        Options.LayoutsLocationFormats.Add("layouts/{0}.liquid");

        var templateOptions = Options.TemplateOptions;
        templateOptions.CultureInfo = ResolveCulture(site.Locale);
        var timeZone = ResolveTimeZone(site.TimeZone);
        templateOptions.TimeZone = timeZone;
        TimeZone = timeZone;
        templateOptions.MaxSteps = options.MaxSteps;
        templateOptions.MaxRecursion = options.MaxRecursion;

        var members = templateOptions.MemberAccessStrategy;
        members.MemberNameStrategy = MemberNameStrategies.SnakeCase;
        foreach (var type in ViewTypes)
        {
            members.Register(type);
        }

        // content.body 是异步成员：区块树走 IBlockRenderer.RenderAsync（Liquid 区块模板、异步渲染器都能用），
        // 仍然懒——列表投影不输出正文就一块都不渲染。放在 Register(type) 之后才覆盖得掉反射登记的同名成员。
        members.Register<ContentView, Html>("body", static (view, context) => view.BodyAsync(Tags.Page(context)).AsTask());

        // 可信 HTML 不再编码；时间一律换算到站点时区（库里存的是 UTC，Fluid 的 date 按值自带的偏移输出）；
        // JSON 值转成基元 / 列表 / 字典；其余未放行的引用类型一律 nil（沙箱兜底）
        templateOptions.ValueConverters.Add(static o => o is Html html ? StringValue.Create(html.Value, encode: false) : null);
        templateOptions.ValueConverters.Add(o => o switch
        {
            DateTimeOffset offset => SiteTime.DisplayTime(offset, site.TimeZone),
            DateTime { Kind: DateTimeKind.Utc } utc => SiteTime.DisplayTime(new DateTimeOffset(utc), site.TimeZone),
            _ => null,
        });
        templateOptions.ValueConverters.Add(static o => o is JsonElement element ? JsonValues.ToObject(element) ?? NilValue.Instance : null);
        templateOptions.ValueConverters.Add(static o => IsAllowed(o) ? null : NilValue.Instance);

        Filters.Register(templateOptions.Filters, this);
        Tags.Register(Options.Parser, this);
        Extensions.Register(templateOptions.Filters, Options.Parser, this, liquid);   // 插件与主题程序集登记的过滤器与标签
        RegisterFragmentCache(Options.Parser);
        templateOptions.TemplateParsed = WrapFragmentTemplate;

        templateOptions.TemplateCache = new ThemeTemplateCache();
        Renderer = new FluidViewRenderer(Options);
        var overridesLayer = TemplateResolver.TemplateLayerIndex.FromOverrides(Overrides);
        var coreLayer = TemplateResolver.TemplateLayerIndex.FromPaths(Core.Paths.Where(static p => p.StartsWith("templates/", StringComparison.Ordinal)));
        Resolver = new TemplateResolver(Files, () =>
        {
            var index = new List<TemplateResolver.TemplateLayerIndex>(chain.Count + activePluginTemplates.Count + 2)
            {
                overridesLayer,
            };
            foreach (var theme in chain)
            {
                index.Add(TemplateResolver.TemplateLayerIndex.FromTemplatesDirectory(Path.Combine(theme.Directory, "templates")));
            }

            foreach (var directory in activePluginTemplates)
            {
                index.Add(TemplateResolver.TemplateLayerIndex.FromTemplatesDirectory(directory));
            }

            index.Add(coreLayer);
            return index;
        })
        {
            CacheTemplates = options.CacheTemplates,
            UseTwentyTwentyFiveHierarchy = chain.Any(static item => item.Manifest.Id == VisualTemplateFormat.TwentyTwentyFiveFrame),
            AssignedPageTemplates = chain.SelectMany(static item => item.Manifest.Templates.Custom)
                .Select(static template => template.Name).Where(static name => name.StartsWith("page-", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal),
        };
        Translations = TranslationsFor(templateOptions.CultureInfo);
        Variations = LoadVariations(chain);
        Declarations = MergeDeclarations(chain);
        _styles = Compute(ThemeSettings.Empty);
        RecordStyleHistory(_styles);
    }

    /// <summary>可选的风格变体（子主题覆盖父主题同名的）。</summary>
    public IReadOnlyList<StyleVariation> Variations { get; }

    /// <summary>主题链是否包含 Twenty Twenty-Five 框架。</summary>
    internal bool UsesTwentyTwentyFiveFrame => Resolver.UseTwentyTwentyFiveHierarchy;

    /// <summary>是否启用模板源码与区块模板缓存。</summary>
    internal bool CacheTemplates => _cacheTemplates;

    /// <summary>每次调用 <see cref="Invalidate"/> 时递增的缓存代号。</summary>
    internal int Revision => Volatile.Read(ref _revision);

    /// <summary>清单声明的选项（子主题覆盖父主题同名的）。</summary>
    public IReadOnlyList<ThemeOptionDeclaration> Declarations { get; }

    /// <summary>合并后的 <c>settings</c>（核心默认 → 父 → 子 → 变体 → 用户）。</summary>
    public JsonElement? Settings => CurrentStyles.Settings;

    /// <summary>合并后的 <c>styles</c>。</summary>
    public JsonElement? Styles => CurrentStyles.Styles;

    internal (JsonElement? Styles, JsonElement? Settings) GlobalStyleValues()
    {
        var snapshot = CurrentStyles;
        return (snapshot.Styles, snapshot.Settings);
    }

    internal IReadOnlyDictionary<string, ThemeDuotonePreset?> BlockDuotones => CurrentStyles.BlockDuotones;

    internal IReadOnlyList<ThemePreset> EditorFontSizes => CurrentStyles.EditorFontSizes;

    IReadOnlyDictionary<string, string> IBlockStyleScopes.Classes => CurrentStyles.ScopeClasses;

    /// <summary>全局样式表（核心区块基础样式 + 三级样式编译结果 + 预设与对齐类）；基础样式总在，所以实际不会为 <see langword="null"/>。</summary>
    public string? StylesCss => Volatile.Read(ref _styles).StylesCss;

    /// <summary>从同一快照分别读取画布的预设与主题规则，作者关闭主题样式时仍保留区块基础能力。</summary>
    internal (string? Tokens, string? Theme, string? Presets) EditorStyleParts()
    {
        var snapshot = CurrentStyles;
        return (snapshot.TokensCss, snapshot.EditorStylesCss, StyleCss.Presets(snapshot.Settings));
    }

    /// <summary>全局样式表的内容哈希（地址 <c>/_themes/_styles/{hash}.css</c>）。</summary>
    public string? StylesHash => Volatile.Read(ref _styles).StylesHash;

    /// <summary>生效的选项值（清单默认叠上用户存的）。</summary>
    public IReadOnlyDictionary<string, object?> OptionValues => CurrentStyles.Options;

    /// <summary>选中的风格变体 ID。</summary>
    public string? ActiveVariation => CurrentStyles.Preset?.Id is { Length: > 0 } id ? id : null;

    private ThemeStyleSet? PreviewStyles =>
        _http?.HttpContext?.Features.Get<RequestStylePreview>() is { } preview && ReferenceEquals(preview.Runtime, this)
            ? preview.Styles
            : null;

    private ThemeStyleSet CurrentStyles => PreviewStyles ?? Volatile.Read(ref _styles);

    internal (JsonElement? Theme, JsonElement? User, JsonElement? Effective) PaletteLayers()
    {
        var current = CurrentStyles;
        return (MergeSettings(current.Preset, null, includeCore: false), current.UserSettings, current.Settings);
    }

    internal string? PreviewStylesCss => PreviewStyles?.StylesCss;

    internal void ApplyPreview(HttpContext http, ThemeSettings settings) =>
        http.Features.Set(new RequestStylePreview(this, Compute(settings)));

    private sealed record RequestStylePreview(ThemeRuntime Runtime, ThemeStyleSet Styles);

    /// <summary>用户存的设置变了：重算合并、令牌、样式表与选项。</summary>
    /// <param name="settings">设置。</param>
    public void ApplySettings(ThemeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var next = Compute(settings);
        Volatile.Write(ref _styles, next);
        RecordStyleHistory(next);
    }

    internal bool TryGetStylesCss(string hash, out string? css)
    {
        var current = Volatile.Read(ref _styles);
        if (current.StylesHash == hash && current.StylesCss is { } activeCss)
        {
            css = activeCss;
            return true;
        }

        lock (_styleHistoryGate)
        {
            return _styleHistory.TryGetValue(hash, out css);
        }
    }

    private void RecordStyleHistory(ThemeStyleSet set)
    {
        if (set.StylesHash is not { Length: > 0 } hash || set.StylesCss is not { } css)
        {
            return;
        }

        lock (_styleHistoryGate)
        {
            if (!_styleHistory.ContainsKey(hash))
            {
                _styleOrder.Enqueue(hash);
                while (_styleOrder.Count > 8)
                {
                    _styleHistory.Remove(_styleOrder.Dequeue());
                }
            }

            _styleHistory[hash] = css;
        }
    }

    // 并发写请求可能按相反顺序完成通知，串行重读已提交值才不会让前台回到较早版本。
    internal async Task RefreshStoredSettingsAsync(NetPress.Settings.ISettingStore settings)
    {
        if (Theme is not { } theme)
            return;
        await _refreshSettings.WaitAsync();
        try
        {
            var latest = await settings.GetAsync(ThemeSettingsStore.KeyOf(theme.Id), ThemeSettingsJsonContext.Default.ThemeSettings);
            ApplySettings(latest ?? ThemeSettings.Empty);
        }
        finally
        {
            _refreshSettings.Release();
        }
    }

    /// <summary>读主题链上的风格变体文件 <c>styles/*.json</c>；父主题先、子主题后，同名覆盖。</summary>
    /// <param name="chain">主题链（子在前）。</param>
    /// <returns>变体。</returns>
    public static IReadOnlyList<StyleVariation> LoadVariations(IReadOnlyList<ThemeInfo> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var result = new List<StyleVariation>();
        foreach (var theme in chain.Reverse())
        {
            var directory = Path.Combine(theme.Directory, "styles");
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.GetFiles(directory, "*.json").OrderBy(static f => f, StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (!TokenCss.IsSlug(id))
                {
                    continue;
                }

                try
                {
                    using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    var rootElement = document.RootElement;
                    if (rootElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var title = rootElement.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : id;
                    var variation = new StyleVariation(id, title,
                        rootElement.TryGetProperty("settings", out var s) && s.ValueKind == JsonValueKind.Object ? s.Clone() : null,
                        rootElement.TryGetProperty("styles", out var st) && st.ValueKind == JsonValueKind.Object ? st.Clone() : null);
                    var index = result.FindIndex(v => v.Id == id);
                    if (index >= 0)
                    {
                        result[index] = variation;
                    }
                    else
                    {
                        result.Add(variation);
                    }
                }
                catch (JsonException)
                {
                    // 变体文件坏了：忽略
                }
            }
        }

        return result;
    }

    /// <summary>合并主题链上的选项声明：父主题先、子主题后，同名覆盖（保持首次出现的位置）。</summary>
    /// <param name="chain">主题链（子在前）。</param>
    /// <returns>声明。</returns>
    public static IReadOnlyList<ThemeOptionDeclaration> MergeDeclarations(IReadOnlyList<ThemeInfo> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        var result = new List<ThemeOptionDeclaration>();
        foreach (var theme in chain.Reverse())
        {
            foreach (var declaration in ThemeOptionDeclaration.Parse(theme.Manifest.Options))
            {
                var index = result.FindIndex(d => d.Name == declaration.Name);
                if (index >= 0)
                {
                    result[index] = declaration;
                }
                else
                {
                    result.Add(declaration);
                }
            }
        }

        return result;
    }

    internal JsonElement? EffectiveStyles(ThemeSettings stored, bool includeUser = true)
    {
        var variation = SelectedVariation(stored);
        return MergeStyles(variation, includeUser ? StyleMerge.Get(stored.Styles, "styles") : null);
    }

    internal JsonElement? EffectiveSettings(ThemeSettings stored, bool includeUser = true)
    {
        var variation = SelectedVariation(stored);
        return MergeSettings(variation, includeUser ? StyleMerge.Get(stored.Styles, "settings") : null);
    }

    private JsonElement? MergeSettings(StyleVariation? variation, JsonElement? userSettings, bool includeCore = true) =>
        StyleMerge.Merge([includeCore ? ParseConstant(CoreTheme.SettingsJson) : null, .. Chain.Reverse().Select(static theme => theme.Manifest.Settings), variation?.Settings, userSettings]);

    private JsonElement? MergeStyles(StyleVariation? variation, JsonElement? userStyles) =>
        StyleMerge.Merge([ParseConstant(CoreTheme.StylesJson), .. Chain.Reverse().Select(static theme => theme.Manifest.Styles), variation?.Styles, userStyles]);

    private StyleVariation? SelectedVariation(ThemeSettings stored) => ResolveStylesSelection(stored).Variation;

    private (StyleVariation? Variation, string? InheritedCss) ResolveStylesSelection(ThemeSettings stored)
    {
        var full = Variations.FirstOrDefault(variation => variation.Id == stored.Variation);
        var cssLayers = new List<string?>(Chain.Count + 3);
        foreach (var theme in Chain.Reverse())
        {
            cssLayers.Add(ReadCss(theme.Manifest.Styles));
        }

        cssLayers.Add(ReadCss(full?.Styles));
        if (StyleMerge.Get(stored.Styles, "presetVariations") is not { ValueKind: JsonValueKind.Object } choices)
        {
            return (full, JoinCss(cssLayers));
        }

        var settings = full?.Settings;
        var styles = full?.Styles;
        foreach (var (group, prefix) in new[] { ("color", "colors-"), ("typography", "typography-") })
        {
            if (StyleMerge.Get(choices, group) is not { ValueKind: JsonValueKind.String } selection)
                continue;
            var id = selection.GetString()!;
            var preset = id.StartsWith(prefix, StringComparison.Ordinal) ? Variations.FirstOrDefault(variation => variation.Id == id) : null;
            if (id.Length > 0 && preset is null)
                continue;
            settings = ThemePresetLayers.Replace(settings, preset?.Settings, group, settings: true);
            styles = ThemePresetLayers.Replace(styles, preset?.Styles, group, settings: false);
            cssLayers.Add(ReadCss(preset?.Styles));
        }
        return (new StyleVariation(full?.Id ?? "", full?.Title ?? "", settings, styles), JoinCss(cssLayers));
    }

    private ThemeStyleSet Compute(ThemeSettings stored)
    {
        var (variation, inheritedCss) = ResolveStylesSelection(stored);
        var userSettings = StyleMerge.Get(stored.Styles, "settings");
        var userStyles = StyleMerge.Get(stored.Styles, "styles");
        var settings = FluidFontSizes.Resolve(MergeSettings(variation, userSettings));
        var styles = MergeStyles(variation, userStyles);
        // 仅从编辑器候选项排除默认字号，保留已保存区块引用的字号令牌和 CSS。
        var editorFontSettings = StyleMerge.Get(settings, "typography.defaultFontSizes")?.ValueKind == JsonValueKind.False
            ? FluidFontSizes.Resolve(MergeSettings(variation, userSettings, includeCore: false))
            : settings;
        var editorFontSizes = ThemePalette.Read(editorFontSettings, ThemePalette.FontSizesPath, "size");

        // 核心区块的基础布局在最前、三级规则居中、预设与对齐的类规则在后：主题的 theme.json 压得住基础布局
        //（见 BlockBaseCss），编辑器里选的颜色与间距又压得住主题默认（见 StyleCss.Presets）。
        // 基础样式总是有内容，所以 StylesCss / StylesHash 从此一定非空。
        var hasUserCss = ReadCss(userStyles) is not null;
        var editorStyles = StyleCss.Compile(styles, settings, customCssLast: hasUserCss, userStyles, inheritedCss);
        var css = Join(Join(BlockBaseCss.Css, editorStyles), StyleCss.Presets(settings));

        var options = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var declaration in Declarations)
        {
            options[declaration.Name] = declaration.Default is { } fallback ? JsonValues.ToObject(fallback) : null;
        }

        if (stored.Options is { ValueKind: JsonValueKind.Object } values)
        {
            foreach (var property in values.EnumerateObject())
            {
                if (options.ContainsKey(property.Name))
                {
                    options[property.Name] = JsonValues.ToObject(property.Value);
                }
            }
        }

        var scopes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in BlockGlobalStyles.ScopedBlocks)
        {
            if (StyleMerge.Get(styles, "blocks." + type) is { ValueKind: JsonValueKind.Object } block && block.EnumerateObject().Any())
                scopes[type] = "np-block-" + type["core/".Length..];
        }
        return new ThemeStyleSet(settings, styles, TokenCss.Compile(settings), css, editorStyles, css is null ? null : StyleCss.Hash(css), options, variation, scopes.ToFrozenDictionary(StringComparer.Ordinal), ThemePalette.ReadBlockDuotones(styles, settings).ToFrozenDictionary(StringComparer.Ordinal), editorFontSizes, userSettings);
    }

    /// <summary>两段样式表拼起来；都没有为 <see langword="null"/>。</summary>
    private static string? Join(string? first, string? second) => (first, second) switch
    {
        (null, null) => null,
        (null, _) => second,
        (_, null) => first,
        _ => first + second,
    };

    private static string? ReadCss(JsonElement? styles) =>
        StyleMerge.Get(styles, "css") is { ValueKind: JsonValueKind.String } raw &&
        raw.GetString()?.Trim() is { Length: > 0 } css ? css : null;

    private static string? JoinCss(IEnumerable<string?> layers)
    {
        var nonEmpty = layers.Where(static layer => !string.IsNullOrWhiteSpace(layer)).ToArray();
        return nonEmpty.Length == 0 ? null : string.Join('\n', nonEmpty);
    }

    private static JsonElement ParseConstant(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>一次合并的结果（不可变，整体替换）。</summary>
    private sealed record ThemeStyleSet(JsonElement? Settings, JsonElement? Styles, string? TokensCss, string? StylesCss, string? EditorStylesCss, string? StylesHash, IReadOnlyDictionary<string, object?> Options, StyleVariation? Preset, IReadOnlyDictionary<string, string> ScopeClasses, IReadOnlyDictionary<string, ThemeDuotonePreset?> BlockDuotones, IReadOnlyList<ThemePreset> EditorFontSizes, JsonElement? UserSettings);

    /// <summary>主题链，子主题在前；无主题为空。</summary>
    public IReadOnlyList<ThemeInfo> Chain { get; }

    /// <summary>当前（子）主题；无主题为 <see langword="null"/>。</summary>
    public ThemeInfo? Theme { get; }

    /// <summary>层叠文件提供者。</summary>
    public LayeredFileProvider Files { get; }

    /// <summary>用户覆盖层（数据库里的模板）。</summary>
    public DatabaseTemplateLayer Overrides { get; }

    /// <summary>按站点区域性合并后的翻译表（子主题 → 父主题 → 核心）。</summary>
    public IReadOnlyDictionary<string, string> Translations { get; }

    /// <summary>某个语言的主题翻译表（<c>locales/{语言}.json</c> 逐层合并），按语言缓存。</summary>
    /// <param name="culture">区域性。</param>
    private IReadOnlyDictionary<string, string> TranslationsFor(CultureInfo culture) =>
        _cacheTemplates
            ? Volatile.Read(ref _translationTables).GetOrAdd(culture.Name, _ => LoadTranslations(_layers, culture))
            : LoadTranslations(_layers, culture);

    /// <summary>核心兜底模板。</summary>
    public EmbeddedTemplateProvider Core { get; }

    /// <summary>视图引擎选项。</summary>
    public FluidViewEngineOptions Options { get; }

    /// <summary>视图渲染器。</summary>
    public FluidViewRenderer Renderer { get; private set; }

    /// <summary>模板解析器。</summary>
    public TemplateResolver Resolver { get; }

    /// <summary>站点时区：模板里的时间都换算到它。</summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>令牌 CSS。</summary>
    public string? TokensCss => CurrentStyles.TokensCss;

    /// <summary>主题资源的 URL：<c>/_themes/{id}/{assetVersion}/{path}</c>（版本段见 <see cref="ThemeInfo.AssetVersion"/>：装进安装根的带包哈希，同版本重装也换地址）。</summary>
    /// <param name="theme">主题。</param>
    /// <param name="relativePath">相对 <c>assets/</c> 的路径。</param>
    /// <returns>URL。</returns>
    public static string AssetUrl(ThemeInfo theme, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return AssetUrl(theme.Id, theme.AssetVersion, relativePath);
    }

    /// <summary>主题资源的 URL：<c>/_themes/{id}/{version}/{path}</c>。</summary>
    /// <param name="themeId">主题 ID。</param>
    /// <param name="version">版本段。</param>
    /// <param name="relativePath">相对 <c>assets/</c> 的路径。</param>
    /// <returns>URL。</returns>
    public static string AssetUrl(string themeId, string version, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return $"/_themes/{themeId}/{version}/{relativePath.TrimStart('/')}";
    }

    /// <summary>在主题链里找资源文件，给出它的 URL；都没有为 <see langword="null"/>。</summary>
    /// <param name="relativePath">相对 <c>assets/</c> 的路径。</param>
    /// <returns>URL。</returns>
    public string? FindAssetUrl(string relativePath)
    {
        var normalized = LayeredFileProvider.Normalize(relativePath);
        if (!LayeredFileProvider.IsSafeRelativePath(normalized))
        {
            return null;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var relativeOs = normalized.Replace('/', Path.DirectorySeparatorChar);
        foreach (var theme in Chain)
        {
            var assetsRoot = Path.GetFullPath(theme.Path("assets"));
            var rootWithSep = Path.TrimEndingDirectorySeparator(assetsRoot) + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(assetsRoot, relativeOs));
            if (candidate.StartsWith(rootWithSep, comparison) && File.Exists(candidate))
            {
                return AssetUrl(theme, normalized);
            }
        }

        return null;
    }

    /// <summary>主题文件变化时清空查找与模板缓存。</summary>
    public void Invalidate()
    {
        Interlocked.Increment(ref _revision);
        Files.Invalidate();
        Resolver.Invalidate();
        Volatile.Write(ref _patterns, new(StringComparer.Ordinal));
        Volatile.Write(ref _blockTemplates, new(StringComparer.Ordinal));
        Volatile.Write(ref _translationTables, new(StringComparer.OrdinalIgnoreCase));
        _inserterPatterns = null;
        Options.TemplateOptions.TemplateCache = new ThemeTemplateCache();   // 片段缓存整体换掉（见 ThemeTemplateCache）
        Renderer = new FluidViewRenderer(Options);
    }

    string? IThemeTranslations.Find(string themeId, string key)
    {
        ArgumentNullException.ThrowIfNull(themeId);
        ArgumentNullException.ThrowIfNull(key);
        if (!Chain.Any(theme => theme.Id == themeId))
            return null;
        var culture = _http?.HttpContext?.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture;
        var table = culture is null ? Translations : TranslationsFor(culture);
        return table.GetValueOrDefault(key);
    }

    /// <summary>
    /// 翻译（<c>| t</c>）：先查主题翻译表（按本次请求的语言，没有翻译器就按站点语言），主题没有的交给核心翻译器（核心模板的文案在核心翻译表里），再没有原样返回。
    /// </summary>
    /// <param name="key">原文。</param>
    /// <returns>译文或原文。</returns>
    public string Translate(string key)
    {
        var culture = _http?.HttpContext?.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture;
        var table = culture is null ? Translations : TranslationsFor(culture);
        if (table.TryGetValue(key, out var translated))
        {
            return translated;
        }

        return _translator?[key].Value ?? NetPress.Localization.I18n.Source[key].Value;
    }

    /// <summary>
    /// 插入器「样板」页签里的主题样板：主题程序集登记的样板目录、子主题、父主题的 <c>patterns/**/*.json</c>（同一相对路径先找到的算），
    /// 带 <c>title</c> 的才算（见 <see cref="Blocks.BlockPatternFiles"/>），名字 <c>{主题 ID}/{相对路径}</c>；内容按层叠文件读（后台改过的模板优先）。
    /// 缓存到 <see cref="Invalidate"/>。
    /// </summary>
    /// <returns>样板。</returns>
    public IReadOnlyList<Blocks.BlockPattern> InserterPatterns()
    {
        if (_cacheTemplates && _inserterPatterns is { } cached)
        {
            return cached;
        }

        var result = new List<Blocks.BlockPattern>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var folders = new List<(string Folder, string Owner, bool Layered)>();
        if (Theme is { } active)
        {
            folders.AddRange(_patternDirectories.Select(d => (d, active.Id, false)));
        }

        folders.AddRange(Chain.Select(static t => (Path.Combine(t.Directory, "patterns"), t.Id, true)));
        foreach (var (folder, owner, layered) in folders)
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var relative = Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/')[..^".json".Length];
                if (!seen.Add(relative))
                {
                    continue;
                }

                try
                {
                    var json = layered ? ReadLayered($"patterns/{relative}.json") ?? File.ReadAllText(file) : File.ReadAllText(file);
                    if (Blocks.BlockPatternFiles.Read(json, $"{owner}/{relative}", Blocks.BlockPatternSource.Theme, owner) is { } pattern)
                    {
                        result.Add(pattern);
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException or ArgumentException)
                {
                    ThemingLog.TagFailed(_logger, "patterns", $"样板 {relative} 读不进来：{ex.Message}");
                }
            }
        }

        if (_cacheTemplates)
        {
            _inserterPatterns = result;
        }
        return result;
    }

    private string? ReadLayered(string path)
    {
        var file = Files.GetFileInfo(path);
        if (!file.Exists)
        {
            return null;
        }

        using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 区域的内容：沿主题链找后台存过的；都没存过就用主题清单 <c>regionDefaults</c> 声明的样板（子主题优先）。都没有为 <see langword="null"/>。
    /// </summary>
    /// <param name="regions">区域存储。</param>
    /// <param name="region">区域名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>区块树。</returns>
    public async ValueTask<Blocks.BlockTree?> RegionContentAsync(RegionStore regions, string region, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(regions);
        foreach (var theme in Chain)
        {
            if (await regions.GetCachedAsync(theme.Id, region, cancellationToken).ConfigureAwait(false) is { } content)
            {
                return content.Body;
            }
        }

        return RegionDefault(region);
    }

    /// <summary>主题清单给区域声明的缺省内容（<c>regionDefaults</c> 指的样板，子主题优先）；没有为 <see langword="null"/>。</summary>
    /// <param name="region">区域名。</param>
    /// <returns>区块树。</returns>
    public Blocks.BlockTree? RegionDefault(string region)
    {
        foreach (var theme in Chain)
        {
            if (theme.Manifest.RegionDefaults.TryGetValue(region, out var pattern) && FindPattern(pattern) is { } tree)
            {
                return tree;
            }
        }

        return null;
    }

    /// <summary>读样板（<c>patterns/{name}.json</c>），按名字缓存，<see cref="Invalidate"/> 时清。</summary>
    /// <param name="name">样板名（可带 <c>patterns/</c> 前缀与 <c>.json</c> 后缀）。</param>
    /// <returns>区块树；没有为 <see langword="null"/>。</returns>
    public Blocks.BlockTree? FindPattern(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var normalized = LayeredFileProvider.Normalize(name);
        if (normalized.StartsWith("patterns/", StringComparison.Ordinal))
        {
            normalized = normalized["patterns/".Length..];
        }

        if (normalized.EndsWith(".json", StringComparison.Ordinal))
        {
            normalized = normalized[..^".json".Length];
        }

        if (!LayeredFileProvider.IsSafeRelativePath(normalized))
        {
            return null;
        }

        return _cacheTemplates ? Volatile.Read(ref _patterns).GetOrAdd(normalized, LoadPattern) : LoadPattern(normalized);

        Blocks.BlockTree? LoadPattern(string key)
        {
            string json;
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var relativeJson = key.Replace('/', Path.DirectorySeparatorChar) + ".json";
            string? extra = null;
            foreach (var dir in _patternDirectories)
            {
                var dirRoot = Path.GetFullPath(dir);
                var dirWithSep = Path.TrimEndingDirectorySeparator(dirRoot) + Path.DirectorySeparatorChar;
                var candidate = Path.GetFullPath(Path.Combine(dirRoot, relativeJson));
                if (candidate.StartsWith(dirWithSep, comparison) && File.Exists(candidate))
                {
                    extra = candidate;
                    break;
                }
            }

            if (extra is not null)
            {
                json = File.ReadAllText(extra);   // 主题程序集登记的样板目录先于主题的 patterns/
            }
            else
            {
                var file = Files.GetFileInfo($"patterns/{key}.json");
                if (!file.Exists)
                {
                    return null;
                }

                using var stream = file.CreateReadStream();
                using var reader = new StreamReader(stream);
                json = reader.ReadToEnd();
            }

            try
            {
                return Blocks.BlockTree.Parse(json);
            }
            catch (JsonException ex)
            {
                ThemingLog.TagFailed(_logger, "blocks", $"样板 {key} 不是合法的区块树：{ex.Message}");
                return null;
            }
        }
    }

    private static Dictionary<string, string> LoadTranslations(IReadOnlyList<IFileProvider> layers, CultureInfo culture)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new List<string> { culture.TwoLetterISOLanguageName, culture.Name };
        // 从核心到覆盖层：后面的层覆盖前面的；同一层里具体区域性覆盖语言
        for (var i = layers.Count - 1; i >= 0; i--)
        {
            foreach (var name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var file = layers[i].GetFileInfo($"locales/{name}.json");
                if (!file.Exists)
                {
                    continue;
                }

                try
                {
                    using var stream = file.CreateReadStream();
                    using var document = JsonDocument.Parse(stream);
                    if (document.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            result[property.Name] = property.Value.GetString() ?? "";
                        }
                    }
                }
                catch (JsonException)
                {
                    // 翻译文件坏了：忽略这一份
                }
            }
        }

        return result;
    }

    /// <summary>渲染一段模板字符串（测试与诊断用），用同一份选项。</summary>
    /// <param name="template">模板。</param>
    /// <param name="setup">设置上下文。</param>
    /// <returns>输出。</returns>
    public string RenderString(string template, Action<TemplateContext>? setup = null)
    {
        if (!Options.Parser.TryParse(template, out var parsed, out var error))
        {
            throw new InvalidOperationException(error);
        }

        var context = new TemplateContext(Options.TemplateOptions) { AllowModelMembers = false };
        setup?.Invoke(context);
        return parsed.Render(context, Encoder);
    }

    /// <summary>主题的视图模型。</summary>
    /// <returns>视图。</returns>
    public ThemeView CreateThemeView()
    {
        var options = new Dictionary<string, object?>(OptionValues, StringComparer.Ordinal);
        var menus = new Dictionary<string, string>(StringComparer.Ordinal);
        var supports = new List<string>();
        foreach (var theme in Chain.Reverse())
        {
            foreach (var (location, label) in theme.Manifest.Menus)
            {
                menus[location] = label;
            }

            foreach (var feature in theme.Manifest.Supports)
            {
                if (!supports.Contains(feature, StringComparer.Ordinal))
                {
                    supports.Add(feature);
                }
            }
        }

        var regions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var theme in Chain.Reverse())
        {
            foreach (var (region, label) in theme.Manifest.Regions)
            {
                regions[region] = label;
            }
        }

        return new ThemeView
        {
            Id = Theme?.Id ?? "",
            Name = Theme?.Manifest.Name ?? "",
            Version = Theme?.Manifest.Version ?? "",
            Options = options,
            Menus = menus,
            Regions = regions,
            Supports = supports,
            Variation = ActiveVariation,
        };
    }

    internal void LogTemplateError(string template, Exception exception) => ThemingLog.TemplateFailed(_logger, template, exception);

    /// <inheritdoc />
    public void Dispose()
    {
        _refreshSettings.Dispose();
        TemplateRefresh.Dispose();
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }

        _disposables.Clear();
    }

    private static bool IsAllowed(object value) =>
        value is FluidValue or string or bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
            or DateTime or DateTimeOffset or TimeSpan or DateOnly or TimeOnly or Guid or Html or JsonElement or System.Collections.IEnumerable
        || ViewTypes.Contains(value.GetType());

    private static CultureInfo ResolveCulture(string locale)
    {
        try
        {
            return CultureInfo.GetCultureInfo(locale);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.GetCultureInfo("zh-CN");
        }
    }

    private static TimeZoneInfo ResolveTimeZone(string id) =>
        !string.IsNullOrWhiteSpace(id) && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)
            ? zone
            : TimeZoneInfo.Utc;

    /// <summary>插件包里的 <c>templates/</c>：对外路径仍是 <c>templates/x.liquid</c>，映射到插件目录的 <c>templates/x.liquid</c>。</summary>
    private sealed class PluginTemplateLayer(string directory) : IFileProvider, IDisposable
    {
        private readonly PhysicalFileProvider _inner = new(Path.GetDirectoryName(directory)!);
        private readonly string _folder = Path.GetFileName(directory);

        public IFileInfo GetFileInfo(string subpath)
        {
            var path = LayeredFileProvider.Normalize(subpath);
            return path.StartsWith(_folder + "/", StringComparison.Ordinal) ? _inner.GetFileInfo(path) : new NotFoundFileInfo(path);
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;

        public Microsoft.Extensions.Primitives.IChangeToken Watch(string filter) => _inner.Watch(filter);

        public void Dispose() => _inner.Dispose();
    }

    /// <summary>核心过滤器：t、permalink、excerpt、asset_url、can、image_url / image_tag（媒体随阶段 3 加入，现在给 nil）。<c>date</c> 是 Fluid 自带的。</summary>
    private static class Filters
    {
        public static void Register(FilterCollection filters, ThemeRuntime runtime)
        {
            filters.AddFilter("t", (input, arguments, _) =>
            {
                var translated = runtime.Translate(input.ToStringValue());
                if (arguments.Count > 0)
                {
                    var args = new object?[arguments.Count];
                    for (var i = 0; i < arguments.Count; i++)
                    {
                        args[i] = arguments.At(i).ToObjectValue() ?? arguments.At(i).ToStringValue();
                    }

                    try
                    {
                        translated = string.Format(CultureInfo.CurrentCulture, translated, args);
                    }
                    catch (FormatException)
                    {
                    }
                }

                return new ValueTask<FluidValue>(StringValue.Create(translated));
            });
            filters.AddFilter("slugify", Slugify);
            filters.AddFilter("word_count", static (input, _, _) => new ValueTask<FluidValue>(NumberValue.Create(CountWords(input.ToObjectValue() is Html html ? StripTags(html.Value) : input.ToStringValue()))));
            filters.AddFilter("reading_time", ReadingTime);
            filters.AddFilter("json", static (input, _, _) => new ValueTask<FluidValue>(StringValue.Create(ToJson(input))));
            filters.AddFilter("permalink", static (input, _, _) => new ValueTask<FluidValue>(input.ToObjectValue() is ContentView view ? StringValue.Create(view.Url) : NilValue.Instance));
            filters.AddFilter("excerpt", Excerpt);
            filters.AddFilter("asset_url", (input, _, _) => new ValueTask<FluidValue>(runtime.FindAssetUrl(input.ToStringValue()) is { } url ? StringValue.Create(url) : NilValue.Instance));
            filters.AddFilter("image_url", static (input, arguments, _) => new ValueTask<FluidValue>(input.ToObjectValue() is ImageView image ? StringValue.Create(ImageUrl(image, arguments.Count > 0 ? arguments.At(0).ToStringValue() : null)) : NilValue.Instance));
            filters.AddFilter("image_tag", ImageTag);
            filters.AddFilter("can", Can);
        }

        /// <summary><c>{{ image | image_tag: 'card', loading: 'lazy', class: 'cover' }}</c>：<c>&lt;img&gt;</c>，带宽高与替代文本；尺寸没生成时用原图。</summary>
        private static ValueTask<FluidValue> ImageTag(FluidValue input, FilterArguments arguments, TemplateContext context)
        {
            if (input.ToObjectValue() is not ImageView image)
            {
                return new ValueTask<FluidValue>(NilValue.Instance);
            }

            var size = arguments.Count > 0 && arguments.Names.Count() < arguments.Count ? arguments.At(0).ToStringValue() : null;
            var url = ImageUrl(image, size);
            var builder = new StringBuilder(256);
            builder.Append("<img src=\"").Append(Encoder.Encode(url)).Append("\" alt=\"").Append(Encoder.Encode(image.Alt)).Append('"');
            if ((size is null || !image.Sizes.ContainsKey(size)) && image.Width > 0 && image.Height > 0)
            {
                builder.Append(" width=\"").Append(image.Width.ToString(CultureInfo.InvariantCulture)).Append("\" height=\"").Append(image.Height.ToString(CultureInfo.InvariantCulture)).Append('"');
            }

            foreach (var name in arguments.Names)
            {
                if (name is "loading" or "class" or "decoding" or "sizes" or "fetchpriority")
                {
                    builder.Append(' ').Append(name).Append("=\"").Append(Encoder.Encode(arguments[name].ToStringValue())).Append('"');
                }
            }

            builder.Append('>');
            return new ValueTask<FluidValue>(FluidValue.Create(new Html(builder.ToString()), context.Options));
        }

        private static string ImageUrl(ImageView image, string? size) =>
            size is not null && image.Sizes.TryGetValue(size, out var url) ? url : image.Url;

        /// <summary><c>{% if user | can: 'edit', content %}</c> / <c>{% if user | can: 'create', 'post' %}</c>：按当前访客的身份做资源授权。</summary>
        private static async ValueTask<FluidValue> Can(FluidValue input, FilterArguments arguments, TemplateContext context)
        {
            if (!context.AmbientValues.TryGetValue(PageContext.AmbientKey, out var ambient) || ambient is not PageContext { Authorizer: { } authorizer } page
                || arguments.Count < 2 || !Enum.TryParse<ContentOperation>(arguments.At(0).ToStringValue(), ignoreCase: true, out var operation))
            {
                return BooleanValue.False;
            }

            if (arguments.At(1).ToObjectValue() is ContentView view)
            {
                return await authorizer.CanAsync(page.Principal, operation, view.Model) ? BooleanValue.True : BooleanValue.False;
            }

            return operation == ContentOperation.Create && await authorizer.CanCreateAsync(page.Principal, arguments.At(1).ToStringValue()) ? BooleanValue.True : BooleanValue.False;
        }

        /// <summary><c>{{ title | slugify }}</c>：按站点的 slug 生成器转成 slug；没有生成器（命令行、测试）时小写、非字母数字换成连字符。</summary>
        private static ValueTask<FluidValue> Slugify(FluidValue input, FilterArguments arguments, TemplateContext context)
        {
            var text = input.ToStringValue();
            if (Tags.Page(context)?.Services?.GetService(typeof(Contents.ISlugGenerator)) is Contents.ISlugGenerator generator)
            {
                return new ValueTask<FluidValue>(StringValue.Create(generator.Generate(text)));
            }

            var builder = new StringBuilder(text.Length);
            var dash = false;
            foreach (var c in text.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c))
                {
                    builder.Append(c);
                    dash = false;
                }
                else if (!dash && builder.Length > 0)
                {
                    builder.Append('-');
                    dash = true;
                }
            }

            return new ValueTask<FluidValue>(StringValue.Create(builder.ToString().TrimEnd('-')));
        }

        private static ValueTask<FluidValue> ReadingTime(FluidValue input, FilterArguments arguments, TemplateContext context)
        {
            var text = input.ToObjectValue() is Html html ? StripTags(html.Value) : input.ToStringValue();
            var perMinute = arguments.Count > 0 ? Math.Max(1, (int)arguments.At(0).ToNumberValue()) : 300;
            return new ValueTask<FluidValue>(NumberValue.Create(Math.Max(1, (int)Math.Ceiling(CountWords(text) / (double)perMinute))));
        }

        /// <summary>中日韩每个字算一个词，其余按空白分词。</summary>
        internal static int CountWords(string text)
        {
            var count = 0;
            var inWord = false;
            foreach (var c in text)
            {
                if (c is >= '\u4E00' and <= '\u9FFF' or >= '\u3040' and <= '\u30FF' or >= '\uAC00' and <= '\uD7AF')
                {
                    count++;
                    inWord = false;
                }
                else if (char.IsLetterOrDigit(c))
                {
                    if (!inWord)
                    {
                        count++;
                        inWord = true;
                    }
                }
                else
                {
                    inWord = false;
                }
            }

            return count;
        }

        /// <summary>只序列化基元、列表、字典；视图对象按字符串输出（沙箱：不反射视图成员）。</summary>
        private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        internal static string ToJson(FluidValue value) => JsonSerializer.Serialize(ToNode(value), JsonOptions);

        private static System.Text.Json.Nodes.JsonNode? ToNode(FluidValue value) => value.Type switch
        {
            FluidValues.Nil or FluidValues.Empty => null,
            FluidValues.Boolean => System.Text.Json.Nodes.JsonValue.Create(value.ToBooleanValue()),
            FluidValues.Number => System.Text.Json.Nodes.JsonValue.Create(value.ToNumberValue()),
            FluidValues.Array => new System.Text.Json.Nodes.JsonArray([.. value.Enumerate(null!).Select(ToNode)]),
            FluidValues.Dictionary when value.ToObjectValue() is System.Collections.IDictionary dictionary => DictionaryNode(dictionary),
            _ => System.Text.Json.Nodes.JsonValue.Create(value.ToStringValue()),
        };

        private static System.Text.Json.Nodes.JsonObject DictionaryNode(System.Collections.IDictionary dictionary)
        {
            var node = new System.Text.Json.Nodes.JsonObject();
            foreach (System.Collections.DictionaryEntry entry in dictionary)
            {
                node[entry.Key.ToString() ?? ""] = ToNode(FluidValue.Create(entry.Value, TemplateOptions.Default));
            }

            return node;
        }

        private static ValueTask<FluidValue> Excerpt(FluidValue input, FilterArguments arguments, TemplateContext context)
        {
            var text = input.ToObjectValue() is Html html ? html.Value : input.ToStringValue();
            var plain = StripTags(text);
            var limit = arguments.Count > 0 ? (int)arguments.At(0).ToNumberValue() : 120;
            if (limit <= 0 || plain.Length <= limit)
            {
                return new ValueTask<FluidValue>(StringValue.Create(plain));
            }

            return new ValueTask<FluidValue>(StringValue.Create(plain[..limit].TrimEnd() + "…"));
        }

        internal static string StripTags(string html)
        {
            var builder = new StringBuilder(html.Length);
            var inTag = false;
            foreach (var c in html)
            {
                if (c == '<')
                {
                    inTag = true;
                }
                else if (c == '>')
                {
                    inTag = false;
                }
                else if (!inTag)
                {
                    builder.Append(c);
                }
            }

            return System.Net.WebUtility.HtmlDecode(builder.ToString()).Trim();
        }
    }

    /// <summary>核心标签：head、footer、paginate、menu、region（区域随区块模块加入，现在输出占位容器）。</summary>
    private static class Tags
    {
        public static void Register(FluidViewParser parser, ThemeRuntime runtime)
        {
            parser.RegisterEmptyTag("head", Head);
            parser.RegisterEmptyTag("footer", Footer);
            parser.RegisterExpressionTag("asset", Asset);
            parser.RegisterEmptyTag("paginate", (writer, encoder, context) => Paginate(runtime, writer, encoder, context));
            parser.RegisterExpressionTag("menu", (expression, writer, encoder, context) => Menu(runtime, expression, writer, encoder, context));
            parser.RegisterExpressionTag("region", (expression, writer, encoder, context) => Region(runtime, expression, writer, encoder, context));
            parser.RegisterExpressionTag("blocks", (expression, writer, encoder, context) => BlocksTag(runtime, expression, writer, encoder, context));
            parser.RegisterEmptyTag("csrf", Csrf);
            parser.RegisterExpressionBlock("form", Form);
            parser.RegisterParserTag("query", Parlot.Fluent.Parsers.Terms.Pattern(static c => c != '%'), (raw, writer, encoder, context) => Query(runtime, raw.ToString(), context));
        }

        internal static PageContext? Page(TemplateContext context) => context.AmbientValues.TryGetValue(PageContext.AmbientKey, out var value) ? value as PageContext : null;

        private static ValueTask<Completion> Csrf(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            if (Page(context)?.CsrfField is { } field)
            {
                writer.Write(field.Value);
            }

            return new ValueTask<Completion>(Completion.Normal);
        }

        private static async ValueTask<Completion> Form(Expression expression, IReadOnlyList<Statement> statements, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var name = (await expression.EvaluateAsync(context)).ToStringValue();
            var page = Page(context);
            var definition = page?.Services?.GetService(typeof(Themes.IFormRegistry)) is Themes.IFormRegistry forms ? forms.Find(name) : null;
            if (definition is null)
            {
                await writer.WriteAsync($"<!-- np-form: {encoder.Encode(name)} 未登记 -->");
                return Completion.Normal;
            }

            await writer.WriteAsync($"<form method=\"{encoder.Encode(definition.Method)}\" action=\"{encoder.Encode(definition.Action)}\" class=\"np-form np-form-{encoder.Encode(name)}\" data-form=\"{encoder.Encode(name)}\">");
            if (string.Equals(name, "comment", StringComparison.Ordinal)
                && page?.Services?.GetService(typeof(IHttpContextAccessor)) is IHttpContextAccessor accessor
                && accessor.HttpContext is { } http
                && CommentFormCsrf.UseLazyForClassicForm(http))
            {
                await writer.WriteAsync(CommentFormCsrf.LazyHiddenInput(http).Value);
                if (http.RequestServices.GetService(typeof(CommentReplyAssets)) is CommentReplyAssets assets)
                    assets.Enqueue();
            }
            else if (page?.CsrfField is { } field)
            {
                await writer.WriteAsync(field.Value);
            }

            foreach (var statement in statements)
            {
                await statement.WriteToAsync(writer, encoder, context);
            }

            await writer.WriteAsync("</form>");
            return Completion.Normal;
        }

        private static async ValueTask<Completion> Region(ThemeRuntime runtime, Expression expression, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var name = (await expression.EvaluateAsync(context)).ToStringValue();
            var encodedName = encoder.Encode(name);
            if (context.AmbientValues.ContainsKey(VisualTemplateSource.CaptureKey))
            {
                await writer.WriteAsync($"<!--np-region:{encodedName}-->");
                return Completion.Normal;
            }
            var html = Html.Empty;
            var page = Page(context);
            if (page?.Services is { } services && page.Request is { } request)
            {
                var declared = runtime.CreateThemeView().Regions.ContainsKey(name);
                if (declared && services.GetService(typeof(RegionStore)) is RegionStore regions && services.GetService(typeof(Blocks.IBlockRenderer)) is Blocks.IBlockRenderer blocks)
                {
                    var tree = await runtime.RegionContentAsync(regions, name, page.CancellationToken).ConfigureAwait(false);
                    if (tree is not null)
                    {
                        html = await blocks.RenderAsync(tree, BlockContexts.For(null, page), page.CancellationToken).ConfigureAwait(false);
                    }
                }

                if (services.GetService(typeof(Hooks.IHooks)) is Hooks.IHooks hooks)
                {
                    html = hooks.Apply(Rendering.RenderHooks.Region.For(name), html, new Rendering.RegionArgs(name, request));
                }
            }

            await writer.WriteAsync($"<div class=\"np-region np-region-{encodedName}\" data-region=\"{encodedName}\">");
            await writer.WriteAsync(html.Value);
            await writer.WriteAsync("</div>");
            return Completion.Normal;
        }

        private static async ValueTask<Completion> BlocksTag(ThemeRuntime runtime, Expression expression, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var value = await expression.EvaluateAsync(context);
            var page = Page(context);
            Blocks.BlockTree? tree;
            var trusted = false;
            switch (value.ToObjectValue())
            {
                case Blocks.BlockTree given:
                    tree = given;
                    break;
                case string text when text.TrimStart().StartsWith('{'):
                    tree = TryParse(text);
                    break;
                case string name:
                    tree = runtime.FindPattern(name);
                    trusted = true;
                    break;
                case null:
                    tree = null;
                    break;
                default:
                    tree = TryParse(Filters.ToJson(value));
                    break;
            }

            if (tree is null)
            {
                return Completion.Normal;
            }

            if (context.AmbientValues.TryGetValue(VisualTemplateSource.CaptureKey, out var captureValue) && captureValue is VisualTemplateSource.Capture capture)
            {
                await writer.WriteAsync(capture.Add(tree));
                return Completion.Normal;
            }

            if (page?.Services is not { } services || services.GetService(typeof(Blocks.IBlockRenderer)) is not Blocks.IBlockRenderer blocks)
            {
                return Completion.Normal;
            }

            if (!trusted && services.GetService(typeof(Blocks.IBlockSanitizer)) is Blocks.IBlockSanitizer sanitizer)
            {
                tree = sanitizer.Sanitize(tree, new Blocks.SanitizeContext(false));
            }

            var options = BlockContexts.For(page.Request?.Content?.Ref, page, model: page.Request?.Content);
            var html = await blocks.RenderAsync(tree, options, page.CancellationToken).ConfigureAwait(false);
            await writer.WriteAsync(html.Value);
            return Completion.Normal;

            static Blocks.BlockTree? TryParse(string json)
            {
                try
                {
                    return Blocks.BlockTree.Parse(json);
                }
                catch (JsonException)
                {
                    return null;
                }
            }
        }

        /// <summary><c>{% query type: 'event', status: 'published', where: 'starts_at >= now', order: 'starts_at', limit: 3, exclude: content.id, term: 'category:tech' as upcoming %}</c>。</summary>
        private static async ValueTask<Completion> Query(ThemeRuntime runtime, string raw, TemplateContext context)
        {
            var (arguments, variable) = ParseQueryArguments(raw);
            if (variable is null)
            {
                ThemingLog.TagFailed(runtime._logger, "query", "缺少「as 变量名」");
                return Completion.Normal;
            }

            var page = Page(context);
            if (page?.Services is not { } services || services.GetService(typeof(Contents.IContentStore)) is not Contents.IContentStore contents || services.GetService(typeof(ContentViewFactory)) is not ContentViewFactory views)
            {
                context.SetValue(variable, new List<ContentView>());
                return Completion.Normal;
            }

            var types = services.GetService(typeof(Contents.IContentTypeRegistry)) as Contents.IContentTypeRegistry;
            var query = new Contents.ContentQuery { Statuses = [Contents.ContentStatus.Published] };
            var specifiedTypes = false;
            var excluded = new HashSet<long>();
            var limit = Contents.ContentQuery.DefaultPageSize;
            try
            {
                foreach (var (argumentName, text) in arguments)
                {
                    var value = await EvaluateArgumentAsync(text, context);
                    switch (argumentName)
                    {
                        case "type" or "types":
                            specifiedTypes = true;
                            query = query with { Types = [.. Strings(value)] };
                            break;
                        case "search":
                            query = query with { Search = value.ToStringValue() };
                            break;
                        case "author":
                            query = query with { AuthorId = (long)value.ToNumberValue() };
                            break;
                        case "parent":
                            query = query with { ParentId = (long)value.ToNumberValue() };
                            break;
                        case "term" or "terms":
                            foreach (var term in Strings(value))
                            {
                                var colon = term.IndexOf(':', StringComparison.Ordinal);
                                if (colon > 0)
                                {
                                    query = query.InTerms(term[..colon], term[(colon + 1)..].Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                                }
                            }

                            break;
                        case "where":
                            query = ApplyWhere(query, value.ToStringValue(), services);
                            break;
                        case "order":
                            query = ApplyOrder(query, value.ToStringValue());
                            break;
                        case "limit":
                            limit = Math.Clamp((int)value.ToNumberValue(), 1, 50);
                            break;
                        case "page":
                            query = query with { Page = Math.Max(1, (int)value.ToNumberValue()) };
                            break;
                        case "exclude":
                            foreach (var item in value.Type == FluidValues.Array ? value.Enumerate(context) : [value])
                            {
                                if (item.Type == FluidValues.Number)
                                {
                                    excluded.Add((long)item.ToNumberValue());
                                }
                                else if (item.ToObjectValue() is ContentView view)
                                {
                                    excluded.Add(view.Id);
                                }
                            }

                            break;
                        default:
                            break;
                    }
                }

                if (types is not null)
                {
                    var publicTypes = types.All.Where(static t => t.IsPublic).Select(static t => t.Name).ToHashSet(StringComparer.Ordinal);
                    string[] allowed = specifiedTypes
                        ? [.. query.Types.Where(publicTypes.Contains).Distinct(StringComparer.Ordinal)]
                        : [.. publicTypes];
                    if (allowed.Length == 0)
                    {
                        context.SetValue(variable, new List<ContentView>());
                        return Completion.Normal;
                    }

                    query = query with { Types = allowed };
                }

                query = query with
                {
                    ExcludeIds = excluded.Count == 0 ? [] : [.. excluded.Order()],
                    PageSize = limit,
                };
                var result = await contents.QueryAsync(query, page.CancellationToken);
                context.SetValue(variable, await views.CreateAsync(result.Items, page.CancellationToken));
            }
            catch (Contents.ContentException ex)
            {
                ThemingLog.TagFailed(runtime._logger, "query", ex.Message);
                context.SetValue(variable, new List<ContentView>());
            }

            return Completion.Normal;

            static IEnumerable<string> Strings(FluidValue value) =>
                value.Type == FluidValues.Array ? value.Enumerate(null!).Select(static v => v.ToStringValue()) : value.ToStringValue().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        /// <summary>把 <c>type: 'event', limit: 3, exclude: content.id as upcoming</c> 拆成参数与变量名：逗号分隔（引号内的逗号不算），每项「名: 值」。</summary>
        internal static (List<(string Name, string Value)> Arguments, string? Variable) ParseQueryArguments(string raw)
        {
            var text = raw.Trim();
            string? variable = null;
            var match = System.Text.RegularExpressions.Regex.Match(text, @"\s+as\s+([A-Za-z_][A-Za-z0-9_]*)\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
            if (match.Success)
            {
                variable = match.Groups[1].Value;
                text = text[..match.Index];
            }

            var arguments = new List<(string Name, string Value)>();
            var start = 0;
            char? quote = null;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i < text.Length)
                {
                    var c = text[i];
                    if (quote is { } q)
                    {
                        if (c == q)
                        {
                            quote = null;
                        }

                        continue;
                    }

                    if (c is '\'' or '"')
                    {
                        quote = c;
                        continue;
                    }

                    if (c != ',')
                    {
                        continue;
                    }
                }

                var part = text[start..i].Trim();
                start = i + 1;
                if (part.Length == 0)
                {
                    continue;
                }

                var colon = part.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && part[0] is not ('\'' or '"'))
                {
                    arguments.Add((part[..colon].Trim(), part[(colon + 1)..].Trim()));
                }
                else
                {
                    arguments.Add(("", part));   // 位置参数（名字为空）；query 标签忽略它们
                }
            }

            return (arguments, variable);
        }

        /// <summary>参数值：引号字符串、数字、true / false / nil，其余按变量路径（<c>content.id</c>）在模板上下文里取。</summary>
        internal static async ValueTask<FluidValue> EvaluateArgumentAsync(string text, TemplateContext context)
        {
            if (text.Length >= 2 && (text[0] is '\'' or '"') && text[^1] == text[0])
            {
                return StringValue.Create(text[1..^1]);
            }

            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            {
                return NumberValue.Create(number);
            }

            switch (text)
            {
                case "true":
                    return BooleanValue.True;
                case "false":
                    return BooleanValue.False;
                case "nil" or "null" or "":
                    return NilValue.Instance;
                default:
                    break;
            }

            var segments = text.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var value = context.GetValue(segments[0]);
            for (var i = 1; i < segments.Length; i++)
            {
                value = await value.GetValueAsync(segments[i], context);
            }

            return value;
        }

        /// <summary><c>where: 'capacity >= 100 and kind = "talk"'</c>：字段、比较符、值；<c>now</c> 是当前时间。</summary>
        private static Contents.ContentQuery ApplyWhere(Contents.ContentQuery query, string where, IServiceProvider services)
        {
            foreach (var clause in where.Split(" and ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var match = System.Text.RegularExpressions.Regex.Match(clause, @"^(?<field>[A-Za-z_][A-Za-z0-9_]*)\s*(?<op>>=|<=|!=|=|>|<|contains|starts)\s*(?<value>.+)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                if (!match.Success)
                {
                    throw new Contents.ContentException($"where 子句「{clause}」不合法：应为「字段 比较符 值」");
                }

                var op = match.Groups["op"].Value switch
                {
                    ">=" => Contents.FieldOp.GreaterOrEqual,
                    "<=" => Contents.FieldOp.LessOrEqual,
                    "!=" => Contents.FieldOp.NotEqual,
                    ">" => Contents.FieldOp.Greater,
                    "<" => Contents.FieldOp.Less,
                    "contains" => Contents.FieldOp.Contains,
                    "starts" => Contents.FieldOp.StartsWith,
                    _ => Contents.FieldOp.Equal,
                };
                var raw = match.Groups["value"].Value.Trim();
                object value = raw.Equals("now", StringComparison.OrdinalIgnoreCase)
                    ? (services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow()
                    : raw.Length >= 2 && (raw[0] is '\'' or '"') && raw[^1] == raw[0] ? raw[1..^1] : raw;
                query = query.WhereField(match.Groups["field"].Value, op, value);
            }

            return query;
        }

        private static Contents.ContentQuery ApplyOrder(Contents.ContentQuery query, string order)
        {
            var parts = order.Split(':', 2, StringSplitOptions.TrimEntries);
            var descending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
            return parts[0].ToLowerInvariant() switch
            {
                "published" or "published_desc" or "newest" => query.OrderBy(Contents.ContentOrder.PublishedDescending),
                "published_asc" or "oldest" => query.OrderBy(Contents.ContentOrder.PublishedAscending),
                "updated" or "updated_desc" => query.OrderBy(Contents.ContentOrder.UpdatedDescending),
                "updated_asc" => query.OrderBy(Contents.ContentOrder.UpdatedAscending),
                "title" => query.OrderBy(Contents.ContentOrder.TitleAscending),
                "title_desc" => query.OrderBy(Contents.ContentOrder.TitleDescending),
                "sort" or "sort_order" => query.OrderBy(Contents.ContentOrder.SortOrder),
                "sort_desc" or "sort_order_desc" => query.OrderBy(Contents.ContentOrder.SortOrderDescending),
                var field => query.OrderByFieldValue(field, descending),
            };
        }

        /// <summary><c>{% head %}</c>：标题、meta、canonical、令牌 CSS、主题样式表、<c>Render.Head</c>（相当于 <c>wp_head()</c>）。</summary>
        private static ValueTask<Completion> Head(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            if (Page(context) is not { } page)
            {
                return new ValueTask<Completion>(Completion.Normal);
            }

            writer.Write("<title>");
            writer.Write(encoder.Encode(page.Title));
            writer.Write("</title>\n");
            if (!string.IsNullOrEmpty(page.Description))
            {
                writer.Write("<meta name=\"description\" content=\"");
                writer.Write(encoder.Encode(page.Description));
                writer.Write("\">\n");
            }

            if (!string.IsNullOrEmpty(page.Canonical))
            {
                writer.Write("<link rel=\"canonical\" href=\"");
                writer.Write(encoder.Encode(page.Canonical));
                writer.Write("\">\n");
            }

            writer.Write("<meta name=\"generator\" content=\"NetPress\">\n");
            if (!string.IsNullOrEmpty(page.TokensCss))
            {
                writer.Write("<style id=\"np-tokens\" nonce=\"");
                writer.Write(page.Assets.Nonce);
                writer.Write("\">");
                writer.Write(page.TokensCss);
                writer.Write("</style>\n");
            }

            if (page.PreviewStylesCss is { } preview)
            {
                writer.Write("<style id=\"np-styles\" nonce=\"");
                writer.Write(page.Assets.Nonce);
                writer.Write("\">");
                writer.Write(preview.Replace("</style", "<\\/style", StringComparison.OrdinalIgnoreCase));
                writer.Write("</style>\n");
            }
            else if (page.StylesHref is { } styles)
            {
                writer.Write("<link rel=\"stylesheet\" id=\"np-styles\" href=\"");
                writer.Write(encoder.Encode(styles));
                writer.Write("\">\n");
            }

            // 排队的资源：样式、内联样式、import map、模块、头部脚本（视图里排的队这时已经排好）
            page.Assets.WriteHead(writer);
            writer.Write(page.HeadHtml.Value);
            return new ValueTask<Completion>(Completion.Normal);
        }

        /// <summary><c>{% asset 'handle' %}</c>：在模板里排队一个登记过的资源。</summary>
        private static async ValueTask<Completion> Asset(Expression expression, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var handle = (await expression.EvaluateAsync(context)).ToStringValue();
            Page(context)?.Assets.Queue.Enqueue(handle);
            return Completion.Normal;
        }

        /// <summary><c>{% footer %}</c>：<c>Render.Footer</c>（相当于 <c>wp_footer()</c>）；脚本与 import map 随资源排队加入。</summary>
        private static ValueTask<Completion> Footer(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            if (Page(context) is { } page)
            {
                page.Assets.WriteFooter(writer);
                writer.Write(page.FooterHtml.Value);
            }

            return new ValueTask<Completion>(Completion.Normal);
        }

        /// <summary><c>{% paginate %}</c>：列表页的上一页 / 下一页。</summary>
        private static ValueTask<Completion> Paginate(ThemeRuntime runtime, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            if (Page(context)?.Pagination is not { TotalPages: > 1 } pagination)
            {
                return new ValueTask<Completion>(Completion.Normal);
            }

            writer.Write("<nav class=\"pagination\" aria-label=\"");
            writer.Write(encoder.Encode(runtime.Translate("Querypagination.Pagination")));
            writer.Write("\">");
            if (pagination.PrevUrl is { } prev)
            {
                writer.Write("<a class=\"prev\" rel=\"prev\" href=\"");
                writer.Write(encoder.Encode(prev));
                writer.Write("\">");
                writer.Write(encoder.Encode(runtime.Translate("Querypagination.PreviousPage")));
                writer.Write("</a> ");
            }

            writer.Write("<span class=\"current\">");
            writer.Write(encoder.Encode(string.Format(
                CultureInfo.InvariantCulture,
                runtime.Translate("Theming.PageFraction"),
                pagination.Page,
                pagination.TotalPages)));
            writer.Write("</span>");
            if (pagination.NextUrl is { } next)
            {
                writer.Write(" <a class=\"next\" rel=\"next\" href=\"");
                writer.Write(encoder.Encode(next));
                writer.Write("\">");
                writer.Write(encoder.Encode(runtime.Translate("Querypagination.NextPage")));
                writer.Write("</a>");
            }

            writer.Write("</nav>");
            return new ValueTask<Completion>(Completion.Normal);
        }

        /// <summary>
        /// <c>{% menu 'primary' %}</c>：<c>&lt;nav class="np-menu np-menu-primary"&gt;</c> 里嵌套的 <c>&lt;ul class="menu"&gt;</c>（子菜单 <c>ul.sub-menu</c>）；
        /// 位置上没挂菜单就是空容器。每项的 <c>&lt;li&gt;</c> 与 <c>&lt;a&gt;</c> 照 WordPress 的 Walker_Nav_Menu 输出，见 <see cref="WriteMenuItems"/>。
        /// </summary>
        private static async ValueTask<Completion> Menu(ThemeRuntime runtime, Expression expression, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var name = (await expression.EvaluateAsync(context)).ToStringValue();
            var encodedName = encoder.Encode(name);
            // 无障碍：位置在 theme.json 的 menus 里声明的显示名就是 nav 的 aria-label
            var label = runtime.CreateThemeView().Menus.TryGetValue(name, out var displayName) && !string.IsNullOrWhiteSpace(displayName) ? $" aria-label=\"{encoder.Encode(displayName)}\"" : "";
            await writer.WriteAsync($"<nav class=\"np-menu np-menu-{encodedName}\"{label} data-menu=\"{encodedName}\">");
            if (Page(context)?.Menus.TryGetValue(name, out var items) == true && items.Count > 0)
            {
                WriteMenuItems(writer, encoder, items, "menu");
            }

            await writer.WriteAsync("</nav>");
            return Completion.Normal;
        }

        /// <summary>
        /// 一层菜单项（照 WordPress Walker_Nav_Menu::start_el 与 _wp_menu_item_classes_by_context）：
        /// <c>&lt;li id="menu-item-{ID}" class="{用户类} menu-item menu-item-type-{post_type|taxonomy|custom} menu-item-object-{类型|分类法|custom}
        /// [menu-item-home（内容项）] [menu-item-privacy-policy] [current-menu-item] [menu-item-home（链接项）] [current-{类型|分类法}-ancestor] [current-menu-ancestor]
        /// [current-menu-parent] [current-{类型}-parent] [menu-item-has-children] menu-item-{ID}"&gt;</c>，
        /// 里面的 <c>&lt;a&gt;</c>：没有地址就不出 href（分组标题）；title 只在和标签不同（忽略大小写与两端空白）时出；
        /// 在新标签页打开出 <c>target="_blank"</c>（同核心，不自动加 noopener）；rel 取 XFN，指向隐私政策页再加 <c>privacy-policy</c>；当前页 <c>aria-current="page"</c>。描述不输出。
        /// </summary>
        private static void WriteMenuItems(TextWriter writer, TextEncoder encoder, IReadOnlyList<MenuItemView> items, string listClass)
        {
            writer.Write("<ul class=\"");
            writer.Write(listClass);
            writer.Write("\">");
            foreach (var item in items)
            {
                var id = item.Id.ToString(CultureInfo.InvariantCulture);
                writer.Write("<li id=\"menu-item-");
                writer.Write(id);
                writer.Write("\" class=\"");
                writer.Write(encoder.Encode(string.Join(' ', MenuItemClasses(item, id))));
                writer.Write("\"><a");
                if (item.Url is { Length: > 0 } url)
                {
                    writer.Write(" href=\"");
                    writer.Write(encoder.Encode(url));
                    writer.Write("\"");
                }

                var title = item.TitleAttribute.Trim();
                if (title.Length > 0 && !string.Equals(title, item.Label.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    writer.Write(" title=\"");
                    writer.Write(encoder.Encode(item.TitleAttribute));
                    writer.Write("\"");
                }

                if (item.OpenInNewTab)
                {
                    writer.Write(" target=\"_blank\"");
                }

                var rel = item.IsPrivacyPolicy ? (item.Rel.Length > 0 ? item.Rel + " privacy-policy" : "privacy-policy") : item.Rel;
                if (rel.Length > 0)
                {
                    writer.Write(" rel=\"");
                    writer.Write(encoder.Encode(rel));
                    writer.Write("\"");
                }

                if (item.IsCurrent)
                {
                    writer.Write(" aria-current=\"page\"");
                }

                writer.Write(">");
                writer.Write(encoder.Encode(item.Label));
                writer.Write("</a>");

                if (item.Children.Count > 0)
                {
                    WriteMenuItems(writer, encoder, item.Children, "sub-menu");
                }

                writer.Write("</li>");
            }

            writer.Write("</ul>");
        }

        /// <summary><c>&lt;li&gt;</c> 的类名，顺序同 WordPress（重复的只留第一个，同 <c>array_unique</c>）。</summary>
        private static IEnumerable<string> MenuItemClasses(MenuItemView item, string id)
        {
            var classes = new List<string>(item.CssClasses.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                "menu-item",
                "menu-item-type-" + item.Kind switch
                {
                    NetPress.Menus.MenuItemKinds.Content => "post_type",
                    NetPress.Menus.MenuItemKinds.Term => "taxonomy",
                    _ => "custom",
                },
                "menu-item-object-" + item.Object,
            };
            // 内容项的 menu-item-home 在前；链接项的在 current-menu-item 之后（WordPress 是在比对完当前地址后才加的）
            var isContent = item.Kind == NetPress.Menus.MenuItemKinds.Content;
            if (item.IsHome && isContent)
            {
                classes.Add("menu-item-home");
            }

            if (item.IsPrivacyPolicy && isContent)
            {
                classes.Add("menu-item-privacy-policy");
            }

            if (item.IsCurrent)
            {
                classes.Add("current-menu-item");
            }

            if (item.IsHome && !isContent)
            {
                classes.Add("menu-item-home");
            }

            if (item.CurrentObjectAncestor is { Length: > 0 } ancestorOf)
            {
                classes.Add("current-" + ancestorOf + "-ancestor");
            }

            if (item.IsCurrentAncestor)
            {
                classes.Add("current-menu-ancestor");
            }

            if (item.IsCurrentParent)
            {
                classes.Add("current-menu-parent");
            }

            if (item.CurrentObjectParent is { Length: > 0 } parentOf)
            {
                classes.Add("current-" + parentOf + "-parent");
            }

            if (item.Children.Count > 0)
            {
                classes.Add("menu-item-has-children");
            }

            classes.Add("menu-item-" + id);
            return classes.Distinct(StringComparer.Ordinal);
        }
    }
}
