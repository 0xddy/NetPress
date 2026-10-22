using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Fluid;
using Fluid.Ast;
using Fluid.Values;
using Fluid.ViewEngine;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using NetPress.Data;
using NetPress.Theming.Views;
using NetPress.Users;

namespace NetPress.Theming.Liquid;

/// <summary>
/// 每个 Shell 一份的主题运行时：主题链、层叠文件提供者、Fluid 解析器与选项（过滤器、成员访问白名单、值转换器、文件提供者、模板缓存）、
/// 视图渲染器、模板解析器、令牌 CSS、主题样式表。每个请求一份的东西（<see cref="TemplateContext"/>、视图模型、<see cref="PageContext"/>）
/// 由 <see cref="FluidPageRenderer"/> 创建。没有主题时只有核心兜底模板。
/// </summary>
public sealed class ThemeRuntime : IDisposable
{
    /// <summary>Fluid 默认的 <see cref="HtmlEncoder.Default"/> 会把所有非 ASCII 字符（含中文）编成 <c>&amp;#x…;</c> 实体，必须放行全部区域。</summary>
    public static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    private static readonly HashSet<Type> ViewTypes =
    [
        typeof(SiteView), typeof(RequestView), typeof(ContentView), typeof(PaginationView), typeof(ThemeView), typeof(AuthorView), typeof(TermView), typeof(ImageView), typeof(UserView), typeof(MenuItemView), typeof(CommentView),
    ];

    private readonly ILogger _logger;
    private readonly List<IDisposable> _disposables = [];

    internal ThemeRuntime(IReadOnlyList<ThemeInfo> chain, IReadOnlyList<string> pluginTemplateDirectories, SiteSnapshot site, ThemingOptions options, ILogger logger)
    {
        _logger = logger;
        Chain = chain;
        Theme = chain.Count > 0 ? chain[0] : null;

        var layers = new List<IFileProvider>(chain.Count + pluginTemplateDirectories.Count + 1);
        foreach (var theme in chain)
        {
            var provider = new PhysicalFileProvider(theme.Directory);
            _disposables.Add(provider);
            layers.Add(provider);
        }

        foreach (var directory in pluginTemplateDirectories)
        {
            if (Directory.Exists(directory))
            {
                var layer = new PluginTemplateLayer(directory);
                _disposables.Add(layer);
                layers.Add(layer);
            }
        }

        Core = new EmbeddedTemplateProvider();
        layers.Add(Core);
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

        // 可信 HTML 不再编码；时间一律换算到站点时区（库里存的是 UTC，Fluid 的 date 按值自带的偏移输出）；
        // JSON 值转成基元 / 列表 / 字典；其余未放行的引用类型一律 nil（沙箱兜底）
        templateOptions.ValueConverters.Add(static o => o is Html html ? StringValue.Create(html.Value, encode: false) : null);
        templateOptions.ValueConverters.Add(o => o switch
        {
            DateTimeOffset offset => TimeZoneInfo.ConvertTime(offset, timeZone),
            DateTime { Kind: DateTimeKind.Utc } utc => TimeZoneInfo.ConvertTime(new DateTimeOffset(utc), timeZone),
            _ => null,
        });
        templateOptions.ValueConverters.Add(static o => o is JsonElement element ? JsonValues.ToObject(element) ?? NilValue.Instance : null);
        templateOptions.ValueConverters.Add(static o => IsAllowed(o) ? null : NilValue.Instance);

        Filters.Register(templateOptions.Filters, this);
        Tags.Register(Options.Parser);

        Renderer = new FluidViewRenderer(Options);
        Resolver = new TemplateResolver(Files);
        TokensCss = TokenCss.Compile(chain.Reverse().Select(static t => t.Manifest.Settings));
        Stylesheets = [.. chain.Reverse().Where(static t => File.Exists(Path.Combine(t.Directory, "assets", "main.css"))).Select(static t => AssetUrl(t, "main.css"))];
    }

    /// <summary>主题链，子主题在前；无主题为空。</summary>
    public IReadOnlyList<ThemeInfo> Chain { get; }

    /// <summary>当前（子）主题；无主题为 <see langword="null"/>。</summary>
    public ThemeInfo? Theme { get; }

    /// <summary>层叠文件提供者。</summary>
    public LayeredFileProvider Files { get; }

    /// <summary>核心兜底模板。</summary>
    public EmbeddedTemplateProvider Core { get; }

    /// <summary>视图引擎选项。</summary>
    public FluidViewEngineOptions Options { get; }

    /// <summary>视图渲染器。</summary>
    public FluidViewRenderer Renderer { get; }

    /// <summary>模板解析器。</summary>
    public TemplateResolver Resolver { get; }

    /// <summary>站点时区：模板里的时间都换算到它。</summary>
    public TimeZoneInfo TimeZone { get; }

    /// <summary>令牌 CSS。</summary>
    public string? TokensCss { get; }

    /// <summary>主题样式表 URL，父主题在前。</summary>
    public IReadOnlyList<string> Stylesheets { get; }

    /// <summary>主题资源的 URL：<c>/_themes/{id}/{version}/{path}</c>。</summary>
    /// <param name="theme">主题。</param>
    /// <param name="relativePath">相对 <c>assets/</c> 的路径。</param>
    /// <returns>URL。</returns>
    public static string AssetUrl(ThemeInfo theme, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return $"/_themes/{theme.Id}/{theme.Manifest.Version}/{relativePath.TrimStart('/')}";
    }

    /// <summary>在主题链里找资源文件，给出它的 URL；都没有为 <see langword="null"/>。</summary>
    /// <param name="relativePath">相对 <c>assets/</c> 的路径。</param>
    /// <returns>URL。</returns>
    public string? FindAssetUrl(string relativePath)
    {
        var normalized = LayeredFileProvider.Normalize(relativePath);
        foreach (var theme in Chain)
        {
            if (File.Exists(Path.Combine(theme.Directory, "assets", normalized.Replace('/', Path.DirectorySeparatorChar))))
            {
                return AssetUrl(theme, normalized);
            }
        }

        return null;
    }

    /// <summary>主题文件变化时清空查找与模板缓存。</summary>
    public void Invalidate()
    {
        Files.Invalidate();
        Resolver.Invalidate();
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
        var options = new Dictionary<string, object?>(StringComparer.Ordinal);
        var menus = new Dictionary<string, string>(StringComparer.Ordinal);
        var supports = new List<string>();
        foreach (var theme in Chain.Reverse())
        {
            if (theme.Manifest.Options is { ValueKind: JsonValueKind.Object } declared)
            {
                foreach (var option in declared.EnumerateObject())
                {
                    options[option.Name] = option.Value.ValueKind == JsonValueKind.Object && option.Value.TryGetProperty("default", out var fallback) ? JsonValues.ToObject(fallback) : null;
                }
            }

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

        return new ThemeView
        {
            Id = Theme?.Id ?? "",
            Name = Theme?.Manifest.Name ?? "",
            Version = Theme?.Manifest.Version ?? "",
            Options = options,
            Menus = menus,
            Supports = supports,
        };
    }

    internal void LogTemplateError(string template, Exception exception) => ThemingLog.TemplateFailed(_logger, template, exception);

    /// <inheritdoc />
    public void Dispose()
    {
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

    private static TimeZoneInfo ResolveTimeZone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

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
            filters.AddFilter("t", static (input, _, _) => new ValueTask<FluidValue>(StringValue.Create(input.ToStringValue())));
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

        /// <summary><c>{{ text | excerpt: 120 }}</c>：去掉标签后按字符截断，超出加省略号。</summary>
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

        private static string StripTags(string html)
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
        public static void Register(FluidViewParser parser)
        {
            parser.RegisterEmptyTag("head", Head);
            parser.RegisterEmptyTag("footer", Footer);
            parser.RegisterEmptyTag("paginate", Paginate);
            parser.RegisterExpressionTag("menu", Menu);
            parser.RegisterExpressionTag("region", static (expression, writer, encoder, context) => Placeholder("region", expression, writer, encoder, context));
        }

        private static PageContext? Page(TemplateContext context) => context.AmbientValues.TryGetValue(PageContext.AmbientKey, out var value) ? value as PageContext : null;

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

            writer.Write("<link rel=\"canonical\" href=\"");
            writer.Write(encoder.Encode(page.Canonical));
            writer.Write("\">\n<meta name=\"generator\" content=\"NetPress\">\n");
            if (!string.IsNullOrEmpty(page.TokensCss))
            {
                writer.Write("<style id=\"np-tokens\">");
                writer.Write(page.TokensCss);
                writer.Write("</style>\n");
            }

            foreach (var href in page.Stylesheets)
            {
                writer.Write("<link rel=\"stylesheet\" href=\"");
                writer.Write(encoder.Encode(href));
                writer.Write("\">\n");
            }

            writer.Write(page.HeadHtml.Value);
            return new ValueTask<Completion>(Completion.Normal);
        }

        /// <summary><c>{% footer %}</c>：<c>Render.Footer</c>（相当于 <c>wp_footer()</c>）；脚本与 import map 随资源排队加入。</summary>
        private static ValueTask<Completion> Footer(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            if (Page(context) is { } page)
            {
                writer.Write(page.FooterHtml.Value);
            }

            return new ValueTask<Completion>(Completion.Normal);
        }

        /// <summary><c>{% paginate %}</c>：列表页的上一页 / 下一页。</summary>
        private static ValueTask<Completion> Paginate(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            if (Page(context)?.Pagination is not { TotalPages: > 1 } pagination)
            {
                return new ValueTask<Completion>(Completion.Normal);
            }

            writer.Write("<nav class=\"pagination\" aria-label=\"分页\">");
            if (pagination.PrevUrl is { } prev)
            {
                writer.Write("<a class=\"prev\" rel=\"prev\" href=\"");
                writer.Write(encoder.Encode(prev));
                writer.Write("\">上一页</a> ");
            }

            writer.Write("<span class=\"current\">第 ");
            writer.Write(pagination.Page.ToString(CultureInfo.InvariantCulture));
            writer.Write(" / ");
            writer.Write(pagination.TotalPages.ToString(CultureInfo.InvariantCulture));
            writer.Write(" 页</span>");
            if (pagination.NextUrl is { } next)
            {
                writer.Write(" <a class=\"next\" rel=\"next\" href=\"");
                writer.Write(encoder.Encode(next));
                writer.Write("\">下一页</a>");
            }

            writer.Write("</nav>");
            return new ValueTask<Completion>(Completion.Normal);
        }

        /// <summary><c>{% menu 'primary' %}</c>：<c>&lt;nav class="np-menu np-menu-primary"&gt;</c> 里嵌套的 <c>&lt;ul class="menu"&gt;</c>；位置上没挂菜单就是空容器。</summary>
        private static async ValueTask<Completion> Menu(Expression expression, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var name = (await expression.EvaluateAsync(context)).ToStringValue();
            var encodedName = encoder.Encode(name);
            await writer.WriteAsync($"<nav class=\"np-menu np-menu-{encodedName}\" data-menu=\"{encodedName}\">");
            if (Page(context)?.Menus.TryGetValue(name, out var items) == true && items.Count > 0)
            {
                WriteMenuItems(writer, encoder, items, "menu");
            }

            await writer.WriteAsync("</nav>");
            return Completion.Normal;
        }

        private static void WriteMenuItems(TextWriter writer, TextEncoder encoder, IReadOnlyList<MenuItemView> items, string listClass)
        {
            writer.Write("<ul class=\"");
            writer.Write(listClass);
            writer.Write("\">");
            foreach (var item in items)
            {
                writer.Write("<li class=\"menu-item");
                if (item.IsCurrent)
                {
                    writer.Write(" current");
                }

                if (item.Children.Count > 0)
                {
                    writer.Write(" has-children");
                }

                writer.Write("\">");
                if (item.Url is { } url)
                {
                    writer.Write("<a href=\"");
                    writer.Write(encoder.Encode(url));
                    writer.Write("\"");
                    if (item.IsCurrent)
                    {
                        writer.Write(" aria-current=\"page\"");
                    }

                    writer.Write(">");
                    writer.Write(encoder.Encode(item.Label));
                    writer.Write("</a>");
                }
                else
                {
                    writer.Write("<span>");
                    writer.Write(encoder.Encode(item.Label));
                    writer.Write("</span>");
                }

                if (item.Children.Count > 0)
                {
                    WriteMenuItems(writer, encoder, item.Children, "sub-menu");
                }

                writer.Write("</li>");
            }

            writer.Write("</ul>");
        }

        private static async ValueTask<Completion> Placeholder(string kind, Expression expression, TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var name = (await expression.EvaluateAsync(context)).ToStringValue();
            var tag = kind == "menu" ? "nav" : "div";
            await writer.WriteAsync($"<{tag} class=\"np-{kind} np-{kind}-{encoder.Encode(name)}\" data-{kind}=\"{encoder.Encode(name)}\"></{tag}>");
            return Completion.Normal;
        }
    }
}
