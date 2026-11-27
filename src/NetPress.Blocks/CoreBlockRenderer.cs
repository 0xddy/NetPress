using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Assets;
using NetPress.Caching;
using NetPress.Hooks;
using NetPress.Sites;
using NetPress.Themes;
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>
/// 区块渲染管线（18「渲染管线」的七步）：解析 → 属性（缺省值、版本迁移、绑定（<see cref="Block.Bindings"/>，42 第 3 周）、<see cref="BlockHooks.Attributes"/>）→ 上下文（父区块按
/// <see cref="BlockDefinition.ProvidesContext"/> 下传）→ 缓存 / <see cref="BlockHooks.Takeover"/> → 渲染（C# 渲染器或 Liquid 模板）→
/// supports 包装（<see cref="BlockWrapper"/>，由渲染器放到根元素上）+ <see cref="BlockHooks.Rendered"/> →
/// 资源（定义里的 <see cref="BlockDefinition.Style"/> / <see cref="BlockDefinition.ViewModule"/> 进本次请求的
/// <see cref="IAssetQueue"/>，句柄由 <see cref="BlockAssetContributor"/> 在 Shell 构建期登记）。
/// 没有定义的类型以正常管线渲染已保存子区块，再交给 <see cref="BlockHooks.Unknown"/>；未知属性不当作 HTML 执行。
/// </summary>
/// <remarks>
/// 它是 Shell 单例，但每次渲染从 <see cref="IHttpContextAccessor"/> 拿请求作用域（没有请求时用 Shell 根容器）：钩子、缓存、样式注册表、
/// 模板渲染器、渲染器本身都从那里解析，所以区块渲染器可以注入作用域服务（当前用户、DbContext）。渲染器按类型在一次渲染内复用。
/// </remarks>
public sealed partial class CoreBlockRenderer : IBlockRenderer
{
    private static readonly System.Diagnostics.ActivitySource Activities = new("NetPress.Blocks");

    // 树中的稳定位置：没有持久 ID 的旧区块也能区分分页参数；循环重复渲染不会改变兄弟位置。
    internal const string RenderPathKey = "netpress.renderPath";

    private static readonly IReadOnlyDictionary<string, object?> EmptyContext = new Dictionary<string, object?>(StringComparer.Ordinal);

    private readonly IBlockRegistry _registry;
    private readonly IServiceProvider _services;
    private readonly IHttpContextAccessor? _http;
    private readonly ILogger? _log;

    /// <summary>创建管线。</summary>
    /// <param name="registry">区块注册表；不给时用只含核心区块的缺省注册表（单元测试与没有 Shell 容器的场合）。</param>
    /// <param name="services">Shell 根容器；不给时渲染器只能用无参构造，也没有钩子与缓存。</param>
    public CoreBlockRenderer(IBlockRegistry? registry = null, IServiceProvider? services = null)
    {
        _registry = registry ?? CoreBlocks.Default;
        _services = services ?? EmptyServices.Instance;
        _http = _services.GetService<IHttpContextAccessor>();
        _log = _services.GetService<ILoggerFactory>()?.CreateLogger<CoreBlockRenderer>();
        SupportedTypes = [.. _registry.All.Where(static d => d.Render.Kind != BlockRenderKind.None).Select(static d => d.Name)];
    }

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedTypes { get; }

    /// <inheritdoc />
    public Html Render(BlockTree tree)
    {
        var pending = RenderAsync(tree, null, CancellationToken.None);
        if (pending.IsCompletedSuccessfully)
        {
            return pending.Result;
        }

        if (pending.IsFaulted)
        {
            // 同步完成但失败：把真正的异常抛出去，别伪装成「需要异步」
            var task = pending.AsTask();
            Exception failure = (Exception?)task.Exception?.InnerException ?? (Exception?)task.Exception ?? new InvalidOperationException("区块渲染失败");  // i18n: ignore
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        throw new NotSupportedException("这棵区块树里有异步的区块渲染器或模板，同步的 Render 不支持；请改用 RenderAsync");  // i18n: ignore
    }

    /// <inheritdoc />
    public async ValueTask<Html> RenderAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
        => (await RenderDocumentAsync(tree, options, cancellationToken).ConfigureAwait(false)).Html;

    /// <inheritdoc />
    public async ValueTask<BlockRenderResult> RenderDocumentAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.IsEmpty && options?.HookAnchor is null)
        {
            return new BlockRenderResult(Html.Empty, []);
        }

        await using var run = new Run(this, options ?? BlockRenderOptions.Default, cancellationToken);
        var projection = await ContentBodyProjection.CreateAsync(tree, run.Options, run.Services, cancellationToken).ConfigureAwait(false);
        tree = projection.Tree;
        tree = run.Expand(tree);
        if (tree.IsEmpty && projection.Suffix.Length == 0)
        {
            return new BlockRenderResult(Html.Empty, []);
        }

        var builder = new StringBuilder(1024);
        for (var i = 0; i < tree.Blocks.Count; i++)
        {
            builder.Append((await run.RenderAsync(tree.Blocks[i], run.Context, i).ConfigureAwait(false)).Value);
        }

        return DocumentResult(await run.CompleteShortcodesAsync(new Html(builder.Append(projection.Suffix).ToString())).ConfigureAwait(false), run);
    }

    /// <inheritdoc />
    public async ValueTask<BlockRenderResult> RenderBlockAsync(Block block, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        await using var run = new Run(this, options ?? BlockRenderOptions.Default, cancellationToken);
        var html = await run.RenderAsync(run.Expand(block), run.Context).ConfigureAwait(false);
        return DocumentResult(await run.CompleteShortcodesAsync(html).ConfigureAwait(false), run);
    }

    private BlockRenderResult DocumentResult(Html html, Run run)
    {
        if (_http?.HttpContext?.Features.Get<IPageCacheFeature>() is { } page)
        {
            foreach (var tag in run.Tags)
                page.AddTag(tag);
        }
        return new BlockRenderResult(html, [.. run.Tags.Order(StringComparer.Ordinal)])
        {
            Styles = [.. run.Styles.Order(StringComparer.Ordinal)],
            BindingValues = run.BindingValues.Count > 0 ? JsonSerializer.SerializeToElement(run.BindingValues, BlockRenderer.JsonOptions) : null,
        };
    }

    /// <summary>区块钩子的索引：登记表变了（插件启用、Shell 重建前的登记阶段）就重建。</summary>
    private HookIndexCache? _hookIndex;

    private HookIndex HookIndex()
    {
        var all = _registry.All;
        var cached = _hookIndex;
        if (cached is not null && ReferenceEquals(cached.Source, all) && cached.Count == all.Count)
        {
            return cached.Index;
        }

        var built = new HookIndexCache(all, all.Count, Blocks.HookIndex.Build(all));
        _hookIndex = built;
        return built.Index;
    }

    private sealed record HookIndexCache(IReadOnlyList<BlockDefinition> Source, int Count, HookIndex Index);

    /// <summary>一次渲染：请求作用域（没有请求就自己开一个作用域）、钩子、缓存、这次用到的渲染器实例、收集到的缓存标签。</summary>
    private sealed partial class Run : IAsyncDisposable
    {
        private readonly CoreBlockRenderer _owner;
        private readonly IServiceProvider _services;
        private readonly AsyncServiceScope? _scope;
        private readonly IHooks? _hooks;
        private readonly IObjectCache? _cache;
        private readonly IBlockStyleRegistry? _styles;
        private readonly IThemePalette? _palette;
        private readonly string? _viewportCacheKey;
        private readonly IReadOnlyDictionary<string, string>? _scopeClasses;
        private readonly string? _scopeCacheKey;
        private readonly IBlockTemplateRenderer? _templates;
        private readonly IBlockBindingRegistry? _bindings;
        private readonly IRichTextSanitizer? _richText;
        private readonly IAssetQueue? _queue;
        private readonly BlockRegistry? _assets;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<Type, BlockRenderer> _renderers = [];
        private readonly Dictionary<Block, bool> _containsQuery = new(ReferenceEqualityComparer.Instance);
        private readonly RenderBudget _budget;
        private bool _visibilityStyleQueued;

        public Run(CoreBlockRenderer owner, BlockRenderOptions options, CancellationToken cancellationToken)
        {
            _owner = owner;
            Options = options;
            _budget = options.Context.GetValueOrDefault(RenderBudget.Key) as RenderBudget ?? new RenderBudget();
            var startDepth = options.Context.GetValueOrDefault(RenderBudget.DepthKey) as int? ?? 0;
            Context = new Dictionary<string, object?>(options.Context, StringComparer.Ordinal)
            {
                [RenderBudget.Key] = _budget,
                [RenderBudget.DepthKey] = startDepth,
                [PostTermsReadScope.Key] = new PostTermsReadScope([]),
                [PostAuthorReadScope.Key] = new PostAuthorReadScope([]),
                [MediaReadScope.Key] = new MediaReadScope([]),
                [PostReadingScope.Key] = new PostReadingScope(),
                [PostCommentsData.Key] = new PostCommentsData([]),
                [PostNavigationReadScope.Key] = new PostNavigationReadScope(),
                [AvatarReadScope.Key] = new AvatarReadScope(),
            };
            if (options.HookAnchor == BlockHookAnchors.PostContent && PostData.ContentId(Context) is { } contentId)
                ((Dictionary<string, object?>)Context)[PostContentBlock.RenderingKey] = new HashSet<long>(Context.GetValueOrDefault(PostContentBlock.RenderingKey) as IReadOnlySet<long> ?? new HashSet<long>()) { contentId };
            _cancellationToken = cancellationToken;
            if (owner._http?.HttpContext?.RequestServices is { } request)
            {
                _services = request;
            }
            else if (owner._services.GetService<IServiceScopeFactory>() is { } scopes)
            {
                // 没有请求（命令行、后台任务、测试）：钩子等是作用域服务，自己开一个作用域，渲染完释放
                _scope = scopes.CreateAsyncScope();
                _services = _scope.Value.ServiceProvider;
            }
            else
            {
                _services = owner._services;
            }

            _hooks = _services.GetService<IHooks>();
            _cache = owner._http?.HttpContext?.Features.Get<SiteInfo>() is null
                ? _services.GetService<IObjectCache>() : null;
            _styles = _services.GetService<IBlockStyleRegistry>();
            _palette = _services.GetService<IThemePalette>();
            if (_cache is not null && _palette is not null)
                _viewportCacheKey = JsonSerializer.Serialize(new { _palette.ViewportBreakpoints, Widths = _palette.ButtonWidths.Select(static preset => new { preset.Slug, preset.Value }) });
            _scopeClasses = _services.GetService<IBlockStyleScopes>()?.Classes;
            if (_scopeClasses is { Count: > 0 })
                _scopeCacheKey = string.Join('|', _scopeClasses.OrderBy(static entry => entry.Key, StringComparer.Ordinal).Select(static entry => entry.Key + "=" + entry.Value));
            _templates = _services.GetService<IBlockTemplateRenderer>();
            _bindings = _services.GetService<IBlockBindingRegistry>();
            _richText = _services.GetService<IRichTextSanitizer>();

            // 第七步「资源」：只有前台页面请求排队——预览不排（编辑器里是另一套资源），没有请求时（命令行、后台任务）
            // 根本没有页面可输出，也不去 new 一个没人读的队列。句柄表挂在核心的区块注册表上
            if (!options.Preview && owner._http?.HttpContext is not null)
            {
                _queue = _services.GetService<IAssetQueue>();
                _assets = owner._registry as BlockRegistry;
            }
        }

        public BlockRenderOptions Options { get; }
        public IReadOnlyDictionary<string, object?> Context { get; }

        public IServiceProvider Services => _services;

        /// <summary>这次渲染收集到的缓存标签（定义声明的 + 渲染器加的）。</summary>
        public HashSet<string> Tags { get; } = new(StringComparer.Ordinal);

        /// <summary>整棵树需要的布局样式，缓存命中时同样收集。</summary>
        public HashSet<string> Styles { get; } = new(StringComparer.Ordinal);
        public List<JsonObject> BindingValues { get; } = [];

        public ValueTask DisposeAsync() => _scope?.DisposeAsync() ?? default;

        /// <summary>插钩子区块（见 <see cref="HookedBlocks"/>）。</summary>
        public BlockTree Expand(BlockTree tree) => HookedBlocks.Expand(tree, _owner.HookIndex(), _owner._registry, _hooks, Options);

        /// <summary>插钩子区块（单块）。</summary>
        public Block Expand(Block block) => HookedBlocks.ExpandBlock(block, _owner.HookIndex(), _owner._registry, _hooks, Options);

        public async ValueTask<Html> RenderAsync(Block block, IReadOnlyDictionary<string, object?> context, int index = 0, HashSet<string>? parentStyles = null)
        {
            var depth = context.GetValueOrDefault(RenderBudget.DepthKey) as int? ?? 0;
            if (depth >= RenderBudget.MaxDepth || Interlocked.Increment(ref _budget.Count) > RenderBudget.MaxBlocks)
            {
                return Html.Empty;
            }

            var path = context.TryGetValue(RenderPathKey, out var parentPath) ? parentPath + "." : "";
            var blockContext = new Dictionary<string, object?>(context, StringComparer.Ordinal)
            {
                [RenderPathKey] = path + index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                [RenderBudget.DepthKey] = depth + 1,
            };
            var inNavigationList = blockContext.Remove(NavigationBlock.ListItems);
            context = blockContext;

            // 完全省略不会执行子树、绑定或渲染钩子；编辑器预览仍取原内容供恢复编辑。
            if (!Options.Preview && BlockVisibilitySupport.IsOmitted(block))
            {
                return Html.Empty;
            }

            // 1. 未知父块不丢弃可识别的子内容；钩子仍可替换或清空默认降级结果。
            if (_owner._registry.Find(block.Type) is not { } definition)
            {
                var fallback = await RenderUnknownAsync(block, context, parentStyles ?? Styles).ConfigureAwait(false);
                return _hooks is null ? fallback : _hooks.Apply(BlockHooks.Unknown, fallback, new BlockUnknownArgs(block, Options));
            }

            using var activity = Activities.StartActivity("block.render");
            if (activity?.IsAllDataRequested == true)
            {
                activity.SetTag("netpress.block.type", definition.Name);
                activity.SetTag("netpress.plugin.id", definition.PluginId);
                if (block.Attrs is { ValueKind: JsonValueKind.Object } attributes)
                    activity.SetTag("netpress.block.attributes", string.Join(", ", attributes.EnumerateObject().Take(32).Select(static a => a.Name)));
            }

            // 2. 属性：迁移、剔除大小写变体、缺省值、Blocks.Attributes
            var migrated = BlockSchema.Migrate(definition, block);
            var normalized = BlockSchema.StripCaseVariantAttributes(definition, migrated.Attrs, out _);
            var attrs = BlockSchema.ApplyDefaults(definition, normalized);
            if (migrated.Bindings is { Count: > 0 })
            {
                attrs = await BindAsync(definition, migrated, attrs, context).ConfigureAwait(false);
            }

            var args = new BlockHookArgs(migrated, definition, context, Options);
            if (_hooks is not null && _hooks.HasHandlers(BlockHooks.Attributes.Resolve(definition.Name)))
            {
                var editable = JsonNode.Parse(attrs.GetRawText()) as JsonObject ?? [];
                var filtered = await _hooks.ApplyAsync(BlockHooks.Attributes.For(definition.Name), editable, args, _cancellationToken).ConfigureAwait(false);
                attrs = JsonSerializer.SerializeToElement(filtered, BlockRenderer.JsonOptions);
            }

            var ready = new Block { Id = migrated.Id, Name = migrated.Name, Visibility = migrated.Visibility, NeedsReview = migrated.NeedsReview, Type = migrated.Type, Attrs = attrs, Version = migrated.Version, Children = migrated.Children, Bindings = migrated.Bindings, IgnoredHookedBlocks = migrated.IgnoredHookedBlocks };
            if (Options.Preview && ready.Bindings is { Count: > 0 })
            {
                var values = new JsonObject();
                foreach (var attribute in ready.Bindings.Keys)
                {
                    if (definition.Attribute(attribute)?.Bindable == true && attrs.TryGetProperty(attribute, out var bound))
                        values[attribute] = JsonNode.Parse(bound.GetRawText());
                }
                if (values.Count > 0)
                {
                    BindingValues.Add(new JsonObject
                    {
                        ["blockId"] = ready.Id,
                        ["contentId"] = PostData.ContentId(context),
                        ["termId"] = context.GetValueOrDefault(BlockContextKeys.TermId) is long termId ? JsonValue.Create(termId) : null,
                        ["values"] = values,
                    });
                }
            }
            args = new BlockHookArgs(ready, definition, context, Options);

            // 3. 上下文：按 providesContext 把属性下传给子区块
            var childContext = definition.ProvidesContext.Count == 0 ? context : Extend(context, definition.ProvidesContext, attrs);

            // 4. 接管
            if (_hooks is not null)
            {
                var takeover = await _hooks.TakeoverAsync(BlockHooks.Takeover.For(definition.Name), args, _cancellationToken).ConfigureAwait(false);
                if (takeover.Handled)
                {
                    RegisterStyles(BlockStyles(definition, attrs, ready.Children), parentStyles);

                    return Finish(takeover.Value);
                }
            }

            // 4. 缓存：定义声明了 cache、不是预览、有缓存服务才走
            CachedBlock rendered;
            if (definition.Cache is { } cache && !Options.Preview && !Options.UseTemplateExamples && _cache is not null && !ContainsQuery(ready))
            {
                var staticTags = StaticTags(definition, cache, attrs);
                rendered = await _cache.GetOrCreateAsync(
                    CacheKey(definition, ready, cache, childContext),
                    async _ => await RenderCoreAsync(definition, ready, childContext).ConfigureAwait(false),
                    staticTags,
                    cancellationToken: _cancellationToken).ConfigureAwait(false);
            }
            else
            {
                rendered = await RenderCoreAsync(definition, ready, childContext).ConfigureAwait(false);
            }

            Tags.UnionWith(rendered.Tags);
            RegisterStyles(rendered.Styles, parentStyles);
            // 6. 过滤
            return Finish(rendered.Html);

            Html Finish(Html html)
            {
                var filtered = Rendered(definition, html, args);
                return inNavigationList ? NavigationBlock.WrapListItem(block.Type, filtered, context.ContainsKey(NavigationItemBlock.InsideSubmenu)) : filtered;
            }
        }

        private static IEnumerable<string> BlockStyles(BlockDefinition definition, JsonElement attrs, IReadOnlyList<Block> children)
        {
            if (BlockLayout.Build(definition, attrs) is { } layout)
            {
                yield return layout.Css;
                if (layout.Mode == "grid")
                {
                    foreach (var span in children.Select(child => BlockLayout.ReadSpan(child.Attrs ?? default)).OfType<BlockLayout.GridSpan>().Distinct())
                        yield return BlockLayout.GridItemCss(layout.ClassName, BlockLayout.EffectiveLayout(definition, attrs), span);
                }
            }
            if ((definition.Attribute("elements") is not null || definition.Supports.ElementColors.Count > 0) && attrs.ValueKind == JsonValueKind.Object &&
                attrs.TryGetProperty("elements", out var elements) && BlockElements.Scoped(elements) is { } scopedElements)
            {
                yield return scopedElements.Stylesheet;
            }
            if (definition.Attribute("customCss") is not null && attrs.ValueKind == JsonValueKind.Object &&
                attrs.TryGetProperty("customCss", out var raw) && raw.ValueKind == JsonValueKind.String &&
                BlockCss.Scoped(raw.GetString()) is { } scoped)
            {
                yield return scoped.Stylesheet;
            }
        }

        private void RegisterStyles(IEnumerable<string> styles, HashSet<string>? parentStyles)
        {
            foreach (var css in styles)
            {
                parentStyles?.Add(css);
                if (Styles.Add(css))
                    _queue?.AddInlineStyle(css);
            }
        }

        // 查询依赖请求页码和实时结果；同步样板也可能含查询。父 HTML 缓存不能跳过这些子树，数据查询仍走自身缓存。
        private bool ContainsQuery(Block block)
        {
            if (_containsQuery.TryGetValue(block, out var cached))
            {
                return cached;
            }

            var result = GalleryBlock.IsAttachedMedia(block)
                || block.Type is "core/accordion" or "core/tabs" or "core/embed" or "core/query" or "core/terms-query" or "core/term-template" or "core/term-name" or "core/term-count" or "core/term-description" or "core/tag-cloud" or "core/post-terms" or "core/post-author-biography" or "core/post-author-name" or "core/post-title" or "core/post-content" or "core/post-time-to-read" or "core/post-navigation-link" or "core/query-title" or "core/loginout" or "core/avatar" or "core/search" or "core/archives" or "core/calendar" or "core/breadcrumbs" or "core/comments" or "core/comment-template" or "core/comments-title" or "core/comment-author-name" or "core/comment-date" or "core/comment-content" or "core/comment-edit-link" or "core/comment-reply-link" or "core/comments-pagination" or "core/comments-pagination-previous" or "core/comments-pagination-next" or "core/comments-pagination-numbers" or "core/latest-comments" or "core/rss" or "core/social-links" or "core/social-link" or "core/icon" or "core/post-comments-count" or "core/post-comments-link" or "core/post-comments-form" or "core/page-list" or "core/categories" or "core/latest-posts" or PatternContent.RefBlock or TemplatePartBlock.Name
                || block.Children.Any(child => HasImageBinding(child) || ContainsQuery(child));
            _containsQuery[block] = result;
            return result;
        }

        // 自身绑定先于缓存键计算。父 HTML 缓存则会跳过子树，动态图片的值和依赖需要随请求解析。
        private static bool HasImageBinding(Block block) => block.Bindings is { Count: > 0 } bindings &&
            (block.Type == "core/image" || bindings.ContainsKey("alt") || bindings.ContainsKey("mediaAlt"));

        /// <summary>
        /// 6. 过滤（<see cref="BlockHooks.Rendered"/>）+ 7. 资源：区块出现在前台页面上就把它的样式表与交互模块排进本次请求的队列。
        /// </summary>
        /// <remarks>
        /// 落点选在管线里而不是 <see cref="BlockHooks.Rendered"/> 的一个内置处理器：那个钩子按区块名分表
        /// （<c>Rendered.For(name)</c>），内置处理器得为每个定义各登记一条、还拿不到请求作用域的队列；
        /// 放在这里一处就同时覆盖了正常渲染、缓存命中与 <see cref="BlockHooks.Takeover"/> 接管三条路
        /// （三条都经过这个方法）。队列按句柄去重，所以同一个区块在一页上出现多次也只排一次。
        /// </remarks>
        private Html Rendered(BlockDefinition definition, Html html, BlockHookArgs args)
        {
            if (_queue is not null && _assets?.AssetHandles(definition.Name) is { Count: > 0 } handles)
            {
                foreach (var handle in handles)
                {
                    _queue.Enqueue(handle);
                }
            }

            html = _hooks is null ? html : _hooks.Apply(BlockHooks.Rendered.For(definition.Name), html, args);
            if (definition.Supports.Visibility || BlockVisibilitySupport.IsOmitted(args.Block))
            {
                html = BlockVisibilitySupport.Apply(html, args.Block, Options.Preview);
            }

            if (!Options.Preview)
            {
                if (!string.IsNullOrEmpty(html.Value))
                    _services.GetService<FitTextAssets>()?.EnqueueFor(args.Block, _owner._registry);
                if (!_visibilityStyleQueued && _queue is not null && BlockVisibilitySupport.NeedsStyle(args.Block, _owner._registry))
                {
                    _queue.AddInlineStyle(BlockVisibilitySupport.Css);
                    _visibilityStyleQueued = true;
                }
            }

            return html;
        }

        /// <summary>5. 渲染：先子后父，渲染器或模板，带上 supports 包装；返回 HTML 与这块的缓存标签。</summary>
        private async ValueTask<CachedBlock> RenderCoreAsync(BlockDefinition definition, Block ready, IReadOnlyDictionary<string, object?> childContext)
        {
            var styles = new HashSet<string>(BlockStyles(definition, ready.Attrs ?? default, ready.Children), StringComparer.Ordinal);
            var viewport = BlockViewportStyles.Build(definition, ready.Attrs ?? default, _palette, Options.Preview);
            if (viewport is { } viewportStyle)
                styles.Add(viewportStyle.Css);
            // 自己渲染子区块的（查询循环）：先不渲染，给渲染器一个可以换上下文、渲染多次的入口
            var children = definition.RendersChildren ? [] : new Html[ready.Children.Count];
            for (var i = 0; i < children.Length; i++)
            {
                children[i] = await RenderAsync(ready.Children[i], childContext, i, styles).ConfigureAwait(false);
            }

            var stickyPosition = definition.Name == "core/group" &&
                _palette?.SupportsStickyPosition == true;
            var wrapper = BlockWrapper.Build(definition, ready.Attrs ?? default, _styles, stickyPosition, _palette);
            if (viewport is { } viewportClass)
                wrapper = wrapper with { Classes = [viewportClass.ClassName, .. wrapper.Classes] };
            if (_scopeClasses?.TryGetValue(definition.Name, out var scopeClass) == true && !wrapper.Classes.Contains(scopeClass, StringComparer.Ordinal))
                wrapper = wrapper with { Classes = [scopeClass, .. wrapper.Classes] };
            var context = new BlockRenderContext(ready, definition, children, childContext, _services, _cancellationToken, wrapper, Options)
            {
                ContentRenderer = (tree, extra) =>
                {
                    if (definition.Name == "core/post-content")
                        RegisterStyles(BlockStyles(definition, ready.Attrs ?? default, tree.Blocks), styles);
                    return RenderContentAsync(tree, childContext, extra, styles, definition.Name == "core/post-content" ? BlockHookAnchors.PostContent : null);
                },
                ChildRenderer = definition.RendersChildren ? extra => RenderChildrenAsync(ready.Children, childContext, extra, styles,
                    ready.Type == "core/gallery" && ready.GetBoolean("randomOrder") && !Options.Preview) : null,
            };
            var html = Html.Empty;
            // 主题的 blocks/{命名空间}/{名字}.liquid 覆盖优先于定义里的渲染方式（C# 渲染器也让位）
            var overridden = _templates is not null && _templates.HasThemeTemplate(definition.Name);
            switch (definition.Render.Kind)
            {
                case not BlockRenderKind.None when overridden:
                    html = await _templates!.RenderAsync(new BlockTemplateRequest(definition, context), _cancellationToken).ConfigureAwait(false);
                    break;
                case BlockRenderKind.Renderer when definition.Render.RendererType is { } type:
                    try
                    {
                        html = await Renderer(type).RenderAsync(context).ConfigureAwait(false);
                    }
                    catch (JsonException ex)
                    {
                        // 属性与渲染器声明的类型对不上（老内容、手写 JSON）：这一块不输出，保持阶段 2「读不出就当没有」的宽容
                        BlocksLog.AttributesUnreadable(_owner._log, ready.Type, ex.Message);
                    }

                    break;
                case BlockRenderKind.Liquid when _templates is not null:
                    html = await _templates.RenderAsync(new BlockTemplateRequest(definition, context), _cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    break;
            }

            var tags = new HashSet<string>(context.CacheTags, StringComparer.Ordinal);
            if (definition.Cache is { } cache)
            {
                tags.UnionWith(StaticTags(definition, cache, ready.Attrs ?? default));
            }

            return new CachedBlock(html, [.. tags], [.. styles.Order(StringComparer.Ordinal)]);
        }

        private async ValueTask<Html> RenderContentAsync(BlockTree tree, IReadOnlyDictionary<string, object?> context, IReadOnlyDictionary<string, object?>? extra, HashSet<string> styles, string? hookAnchor)
        {
            var merged = new Dictionary<string, object?>(context, StringComparer.Ordinal);
            if (extra is not null)
            {
                foreach (var (key, value) in extra)
                    merged[key] = value;
            }
            var options = Options with { Context = merged, HookAnchor = hookAnchor };
            var projection = await ContentBodyProjection.CreateAsync(tree, options, _services, _cancellationToken).ConfigureAwait(false);
            var expanded = HookedBlocks.Expand(projection.Tree, _owner.HookIndex(), _owner._registry, _hooks, options);
            var rendered = await RenderChildrenAsync(expanded.Blocks, merged, null, styles, randomOrder: false).ConfigureAwait(false);
            var html = new Html(rendered.Value + projection.Suffix);
            return hookAnchor == BlockHookAnchors.PostContent
                ? await ProcessShortcodesAsync(html, merged, mark: true).ConfigureAwait(false) : html;
        }

        /// <summary>清洗保存的外壳，再把已知子块渲染到对应位置。</summary>
        private async ValueTask<Html> RenderUnknownAsync(Block block, IReadOnlyDictionary<string, object?> context, HashSet<string> styles)
        {
            if (WordPressFallback.Parts(block) is not { } parts)
                return await RenderChildrenAsync(block.Children, context, null, styles, randomOrder: false).ConfigureAwait(false);

            var children = new string[block.Children.Count];
            for (var i = 0; i < children.Length; i++)
                children[i] = (await RenderAsync(block.Children[i], context, i, styles).ConfigureAwait(false)).Value;
            return new Html(WordPressFallback.Compose(parts, children, _richText ?? RichTextSanitizer.Default));
        }

        /// <summary>按需渲染子区块（<see cref="BlockDefinition.RendersChildren"/>）：在上下文之上另加 <paramref name="extra"/>。</summary>
        private async ValueTask<Html> RenderChildrenAsync(IReadOnlyList<Block> children, IReadOnlyDictionary<string, object?> context, IReadOnlyDictionary<string, object?>? extra, HashSet<string> styles, bool randomOrder)
        {
            if (children.Count == 0)
            {
                return Html.Empty;
            }

            if (extra is { Count: > 0 })
            {
                var merged = new Dictionary<string, object?>(context, StringComparer.Ordinal);
                foreach (var (key, value) in extra)
                {
                    merged[key] = value;
                }

                context = merged;
            }

            var builder = new StringBuilder(256);
            // 先按文档顺序执行钩子、绑定和缓存，再改变图库访客页的展示顺序。
            if (randomOrder && children.Count > 1)
            {
                var rendered = new Html[children.Count];
                for (var i = 0; i < children.Count; i++)
                    rendered[i] = await RenderAsync(children[i], context, i, styles).ConfigureAwait(false);
                Random.Shared.Shuffle(rendered);
                foreach (var child in rendered)
                    builder.Append(child.Value);
                return new Html(builder.ToString());
            }
            for (var i = 0; i < children.Count; i++)
            {
                builder.Append((await RenderAsync(children[i], context, i, styles).ConfigureAwait(false)).Value);
            }

            return new Html(builder.ToString());
        }

        /// <summary>
        /// 绑定：按 <see cref="Block.Bindings"/> 问数据源，把值换进属性。只换定义里有的属性、登记过的数据源；数据源给 <see langword="null"/>、
        /// 类型对不上或者出错就保留原值（出错记日志）。字符串绑到富文本：数据源说是 HTML 的按行内白名单清洗，不是的先编码。
        /// </summary>
        private async ValueTask<JsonElement> BindAsync(BlockDefinition definition, Block block, JsonElement attrs, IReadOnlyDictionary<string, object?> context)
        {
            JsonObject? node = null;
            var page = _owner._http?.HttpContext?.Features.Get<IPageCacheFeature>();
            foreach (var (name, binding) in block.Bindings!)
            {
                if (definition.Attribute(name) is not { } attribute)
                {
                    continue;
                }

                if (binding.Source == PatternOverrides.Source)
                {
                    ApplyPatternOverride(name, attribute);
                    continue;
                }

                page?.AddTag(BlockBindingHooks.TagFor(binding.Source));
                if (_bindings?.Find(binding.Source) is not { } source)
                {
                    continue;
                }

                BlockBindingValue? value;
                try
                {
                    var input = new BlockBindingContext(block, name, binding, context, _services, _cancellationToken)
                    {
                        TrackDependency = page is null ? null : dependency => page.AddTag(BlockBindingHooks.TagFor(source.Name, dependency)),
                    };
                    if (source.Name is BlockBindingSources.Field or BlockBindingSources.Content && input.ContentId is > 0)
                        page?.AddTag(CacheTags.Content(input.ContentId.Value));
                    if (source.Name == BlockBindingSources.Content && binding.Arg("key") == "format")
                        page?.AddTag(CacheTags.Terms);
                    value = await source.GetValue(input).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    BlocksLog.BindingFailed(_owner._log, block.Type, name, binding.Source, ex.Message);
                    continue;
                }

                Apply(name, attribute, value);
            }

            if (block.Bindings!.GetValueOrDefault(PatternOverrides.Default)?.Source == PatternOverrides.Source &&
                context.GetValueOrDefault(PatternRefBlock.OverridesKey) is JsonElement)
            {
                foreach (var slot in PatternOverrides.Slots)
                {
                    if (slot.Type == block.Type && !block.Bindings.ContainsKey(slot.Local) && definition.Attribute(slot.Local) is { } attribute)
                        ApplyPatternOverride(slot.Local, attribute);
                }
            }

            return node is null ? attrs : JsonSerializer.SerializeToElement(node, BlockRenderer.JsonOptions);

            void ApplyPatternOverride(string name, BlockAttributeDefinition attribute)
            {
                if (block.Name is not { Length: > 0 } label ||
                    context.GetValueOrDefault(PatternRefBlock.OverridesKey) is not JsonElement { ValueKind: JsonValueKind.Object } overrides ||
                    !overrides.TryGetProperty(label, out var fields) || fields.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                var slot = Array.Find(PatternOverrides.Slots, item => item.Type == block.Type && item.Local == name);
                if (slot.Native is null || !fields.TryGetProperty(slot.Native, out var raw))
                    return;

                if (attribute.Type == BlockAttributeType.Media
                    ? raw.ValueKind == JsonValueKind.Number && raw.TryGetInt64(out var media) && media is > 0 and <= 9_007_199_254_740_991
                    : raw.ValueKind == JsonValueKind.String)
                {
                    // 空链接是实例明确移除链接，仍应覆盖原件。
                    if (attribute.Type == BlockAttributeType.Url && raw.GetString() == "")
                        Write(name, JsonValue.Create("")!);
                    else
                        Apply(name, attribute, new BlockBindingValue(raw, IsHtml: true));
                }
            }

            void Apply(string name, BlockAttributeDefinition attribute, BlockBindingValue? value)
            {
                if (value is not null && Coerce(block.Type, attribute, value) is { } coerced)
                    Write(name, coerced);
            }

            void Write(string name, JsonNode value)
            {
                node ??= JsonNode.Parse(attrs.ValueKind == JsonValueKind.Object ? attrs.GetRawText() : "{}") as JsonObject ?? [];
                node[name] = value;
            }
        }

        /// <summary>数据源的值 → 属性值：文字类要字符串（数字也行，转成文字），整数、布尔、媒体照类型；地址只认 http / https、站内路径、mailto、tel。</summary>
        private JsonNode? Coerce(string blockType, BlockAttributeDefinition attribute, BlockBindingValue value)
        {
            var raw = value.Value;
            string? text = raw.ValueKind switch
            {
                JsonValueKind.String => raw.GetString(),
                JsonValueKind.Number => raw.GetRawText(),
                _ => null,
            };
            switch (attribute.Type)
            {
                case BlockAttributeType.RichText when text is not null:
                    if (attribute.Plain)
                    {
                        return JsonValue.Create(text);
                    }

                    return JsonValue.Create(value.IsHtml ? _richText?.SanitizeBlockInline(text) ?? Html.Escape(text) : Html.Escape(text));
                case BlockAttributeType.Text or BlockAttributeType.Enum or BlockAttributeType.Color when text is not null:
                    return JsonValue.Create(text);
                case BlockAttributeType.Url when text == "" && blockType is "core/navigation-link" or "core/navigation-submenu":
                    return JsonValue.Create("");
                case BlockAttributeType.Url when text == "" && blockType == "core/image" && attribute.Name == "src":
                    return JsonValue.Create("");
                case BlockAttributeType.Url when text is not null:
                    return JsonValue.Create(BlockSchema.NavigationUrl(text, allowRelativePath: false));
                case BlockAttributeType.Number:
                    return raw.ValueKind == JsonValueKind.Number ? JsonValue.Create(raw.GetDouble())
                        : text is not null && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var real) ? JsonValue.Create(real)
                        : null;
                case BlockAttributeType.WholeNumber or BlockAttributeType.Media or BlockAttributeType.Ref:
                    return raw.ValueKind == JsonValueKind.Number && raw.TryGetInt64(out var number) ? JsonValue.Create(number)
                        : text is not null && long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? JsonValue.Create(parsed)
                        : null;
                case BlockAttributeType.Boolean:
                    return raw.ValueKind is JsonValueKind.True or JsonValueKind.False ? JsonValue.Create(raw.GetBoolean()) : null;
                case BlockAttributeType.RichText or BlockAttributeType.Text or BlockAttributeType.Enum or BlockAttributeType.Color or BlockAttributeType.Url:
                    return null;
                case BlockAttributeType.List:
                    return raw.ValueKind == JsonValueKind.Array ? JsonNode.Parse(raw.GetRawText()) : null;
                case BlockAttributeType.Record:
                    return raw.ValueKind == JsonValueKind.Object ? JsonNode.Parse(raw.GetRawText()) : null;
                default:
                    return null;
            }
        }

        private BlockRenderer Renderer(Type type)
        {
            if (!_renderers.TryGetValue(type, out var renderer))
            {
                renderer = (BlockRenderer)ActivatorUtilities.GetServiceOrCreateInstance(_services, type);
                _renderers[type] = renderer;
            }

            return renderer;
        }

        /// <summary>缓存键：区块名 + 定义版本 + 属性 + 子树 + vary 声明的上下文（与当前用户）。</summary>
        private string CacheKey(BlockDefinition definition, Block ready, BlockCache cache, IReadOnlyDictionary<string, object?> context)
        {
            var material = new StringBuilder();
            material.Append(ready.Attrs?.GetRawText() ?? "{}");
            // 父块缓存也可能含有文本子块；只有选择器集合变化才需重新渲染 HTML。
            if (_scopeCacheKey is not null)
                material.Append("|scopes=").Append(_scopeCacheKey);
            if (_viewportCacheKey is not null)
                material.Append("|viewport=").Append(_viewportCacheKey);
            material.Append("|visibility=").Append(ready.Visibility?.GetRawText() ?? "unset");
            material.Append("|name=").Append(ready.Name?.Length ?? -1).Append(':').Append(ready.Name);
            if (context.GetValueOrDefault(PatternRefBlock.OverridesKey) is JsonElement { ValueKind: JsonValueKind.Object } overrides)
                material.Append("|pattern-overrides=").Append(overrides.GetRawText());
            if (ready.Children.Count > 0)
            {
                material.Append('|').Append(new BlockTree { Blocks = ready.Children }.ToJson());
            }

            foreach (var vary in cache.Vary)
            {
                if (vary.StartsWith("context:", StringComparison.Ordinal))
                {
                    material.Append('|').Append(vary).Append('=').Append(context.TryGetValue(vary["context:".Length..], out var value) ? value?.ToString() : "");
                }
                else if (string.Equals(vary, "user", StringComparison.Ordinal))
                {
                    material.Append("|user=").Append(_services.GetService<ICurrentUser>()?.Id?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
                }
            }

            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material.ToString())));
            return $"block:{definition.Name}:v{definition.Version}:{hash}";
        }

        /// <summary>定义声明的失效标签：<c>block:{名字}</c> + <c>cache.tags</c> 模板（<c>{attrs.x}</c> 换成属性值，缺的跳过）。</summary>
        private static List<string> StaticTags(BlockDefinition definition, BlockCache cache, JsonElement attrs)
        {
            var tags = new List<string> { "block:" + definition.Name };
            foreach (var template in cache.Tags)
            {
                var resolved = Expand(template, attrs);
                if (resolved is not null)
                {
                    tags.Add(resolved);
                }
            }

            return tags;
        }

        private static string? Expand(string template, JsonElement attrs)
        {
            var result = new StringBuilder();
            var index = 0;
            while (index < template.Length)
            {
                var open = template.IndexOf("{attrs.", index, StringComparison.Ordinal);
                if (open < 0)
                {
                    result.Append(template, index, template.Length - index);
                    break;
                }

                var close = template.IndexOf('}', open);
                if (close < 0)
                {
                    return null;
                }

                result.Append(template, index, open - index);
                var name = template[(open + 7)..close];
                if (attrs.ValueKind != JsonValueKind.Object || !attrs.TryGetProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.Object or JsonValueKind.Array)
                {
                    return null;
                }

                result.Append(value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
                index = close + 1;
            }

            return result.ToString();
        }

        private static Dictionary<string, object?> Extend(IReadOnlyDictionary<string, object?> context, IReadOnlyList<string> keys, JsonElement attrs)
        {
            var extended = new Dictionary<string, object?>(context, StringComparer.Ordinal);
            foreach (var key in keys)
            {
                if (attrs.ValueKind == JsonValueKind.Object && attrs.TryGetProperty(key, out var value))
                {
                    extended[key] = value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Number => value.TryGetInt64(out var integer) ? integer : value.GetDouble(),
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.Null or JsonValueKind.Undefined => null,
                        _ => value.Clone(),
                    };
                }
            }

            return extended;
        }
    }

    /// <summary>缓存里的一块：HTML 与这块的缓存标签。</summary>
    private sealed record CachedBlock(Html Html, IReadOnlyList<string> Tags, IReadOnlyList<string> Styles);

    /// <summary>什么都解析不出来的容器：没有 Shell 时让 <see cref="ActivatorUtilities"/> 走无参构造。</summary>
    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }

    /// <summary>单次渲染的深度与节点总数预算，贯穿嵌套区块、文章正文与样板渲染防止深层或指数级展开。</summary>
    internal sealed class RenderBudget
    {
        internal const string Key = "netpress.renderBudget";
        internal const string DepthKey = "netpress.renderDepth";
        internal const int MaxDepth = 64;
        internal const int MaxBlocks = 4096;

        internal int Count;
    }
}
