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
using NetPress.Users;

namespace NetPress.Blocks;

/// <summary>
/// 区块渲染管线（18「渲染管线」的七步）：解析 → 属性（缺省值、版本迁移、<see cref="BlockHooks.Attributes"/>）→ 上下文（父区块按
/// <see cref="BlockDefinition.ProvidesContext"/> 下传）→ 缓存 / <see cref="BlockHooks.Takeover"/> → 渲染（C# 渲染器或 Liquid 模板）→
/// supports 包装（<see cref="BlockWrapper"/>，由渲染器放到根元素上）+ <see cref="BlockHooks.Rendered"/> →
/// 资源（定义里的 <see cref="BlockDefinition.Style"/> / <see cref="BlockDefinition.ViewModule"/> 进本次请求的
/// <see cref="IAssetQueue"/>，句柄由 <see cref="BlockAssetContributor"/> 在 Shell 构建期登记）。
/// 没有定义的类型走 <see cref="BlockHooks.Unknown"/>，缺省什么都不输出。
/// </summary>
/// <remarks>
/// 它是 Shell 单例，但每次渲染从 <see cref="IHttpContextAccessor"/> 拿请求作用域（没有请求时用 Shell 根容器）：钩子、缓存、样式注册表、
/// 模板渲染器、渲染器本身都从那里解析，所以区块渲染器可以注入作用域服务（当前用户、DbContext）。渲染器按类型在一次渲染内复用。
/// </remarks>
public sealed class CoreBlockRenderer : IBlockRenderer
{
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
            Exception failure = (Exception?)task.Exception?.InnerException ?? (Exception?)task.Exception ?? new InvalidOperationException("区块渲染失败");
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        throw new NotSupportedException("这棵区块树里有异步的区块渲染器或模板，同步的 Render 不支持；请改用 RenderAsync");
    }

    /// <inheritdoc />
    public async ValueTask<Html> RenderAsync(BlockTree tree, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.IsEmpty)
        {
            return Html.Empty;
        }

        await using var run = new Run(this, options ?? BlockRenderOptions.Default, cancellationToken);
        var builder = new StringBuilder(1024);
        foreach (var block in tree.Blocks)
        {
            builder.Append((await run.RenderAsync(block, run.Options.Context).ConfigureAwait(false)).Value);
        }

        return new Html(builder.ToString());
    }

    /// <inheritdoc />
    public async ValueTask<BlockRenderResult> RenderBlockAsync(Block block, BlockRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(block);
        await using var run = new Run(this, options ?? BlockRenderOptions.Default, cancellationToken);
        var html = await run.RenderAsync(block, run.Options.Context).ConfigureAwait(false);
        return new BlockRenderResult(html, [.. run.Tags.Order(StringComparer.Ordinal)]);
    }

    /// <summary>一次渲染：请求作用域（没有请求就自己开一个作用域）、钩子、缓存、这次用到的渲染器实例、收集到的缓存标签。</summary>
    private sealed class Run : IAsyncDisposable
    {
        private readonly CoreBlockRenderer _owner;
        private readonly IServiceProvider _services;
        private readonly AsyncServiceScope? _scope;
        private readonly IHooks? _hooks;
        private readonly IObjectCache? _cache;
        private readonly IBlockStyleRegistry? _styles;
        private readonly IBlockTemplateRenderer? _templates;
        private readonly IAssetQueue? _queue;
        private readonly BlockRegistry? _assets;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<Type, BlockRenderer> _renderers = [];

        public Run(CoreBlockRenderer owner, BlockRenderOptions options, CancellationToken cancellationToken)
        {
            _owner = owner;
            Options = options;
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
            _cache = _services.GetService<IObjectCache>();
            _styles = _services.GetService<IBlockStyleRegistry>();
            _templates = _services.GetService<IBlockTemplateRenderer>();

            // 第七步「资源」：只有前台页面请求排队——预览不排（编辑器里是另一套资源），没有请求时（命令行、后台任务）
            // 根本没有页面可输出，也不去 new 一个没人读的队列。句柄表挂在核心的区块注册表上
            if (!options.Preview && owner._http?.HttpContext is not null)
            {
                _queue = _services.GetService<IAssetQueue>();
                _assets = owner._registry as BlockRegistry;
            }
        }

        public BlockRenderOptions Options { get; }

        /// <summary>这次渲染收集到的缓存标签（定义声明的 + 渲染器加的）。</summary>
        public HashSet<string> Tags { get; } = new(StringComparer.Ordinal);

        public ValueTask DisposeAsync() => _scope?.DisposeAsync() ?? default;

        public async ValueTask<Html> RenderAsync(Block block, IReadOnlyDictionary<string, object?> context)
        {
            // 1. 解析：没有定义的类型交给 Blocks.Unknown
            if (_owner._registry.Find(block.Type) is not { } definition)
            {
                return _hooks is null ? Html.Empty : _hooks.Apply(BlockHooks.Unknown, Html.Empty, new BlockUnknownArgs(block, Options));
            }

            // 2. 属性：迁移、缺省值、Blocks.Attributes
            var migrated = BlockSchema.Migrate(definition, block);
            var attrs = BlockSchema.ApplyDefaults(definition, migrated.Attrs);
            var args = new BlockHookArgs(migrated, definition, context, Options);
            if (_hooks is not null)
            {
                var editable = JsonNode.Parse(attrs.GetRawText()) as JsonObject ?? [];
                var filtered = await _hooks.ApplyAsync(BlockHooks.Attributes.For(definition.Name), editable, args, _cancellationToken).ConfigureAwait(false);
                attrs = JsonSerializer.SerializeToElement(filtered, BlockRenderer.JsonOptions);
            }

            var ready = new Block { Id = migrated.Id, Type = migrated.Type, Attrs = attrs, Version = migrated.Version, Children = migrated.Children };
            args = new BlockHookArgs(ready, definition, context, Options);

            // 3. 上下文：按 providesContext 把属性下传给子区块
            var childContext = definition.ProvidesContext.Count == 0 ? context : Extend(context, definition.ProvidesContext, attrs);

            // 4. 接管
            if (_hooks is not null)
            {
                var takeover = await _hooks.TakeoverAsync(BlockHooks.Takeover.For(definition.Name), args, _cancellationToken).ConfigureAwait(false);
                if (takeover.Handled)
                {
                    return Rendered(definition, takeover.Value, args);
                }
            }

            // 4. 缓存：定义声明了 cache、不是预览、有缓存服务才走
            Html html;
            if (definition.Cache is { } cache && !Options.Preview && _cache is not null)
            {
                var staticTags = StaticTags(definition, cache, attrs);
                var entry = await _cache.GetOrCreateAsync(
                    CacheKey(definition, ready, cache, childContext),
                    async _ => await RenderCoreAsync(definition, ready, childContext).ConfigureAwait(false),
                    staticTags,
                    cancellationToken: _cancellationToken).ConfigureAwait(false);
                Tags.UnionWith(entry.Tags);
                html = entry.Html;
            }
            else
            {
                var rendered = await RenderCoreAsync(definition, ready, childContext).ConfigureAwait(false);
                Tags.UnionWith(rendered.Tags);
                html = rendered.Html;
            }

            // 6. 过滤
            return Rendered(definition, html, args);
        }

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

            return _hooks is null ? html : _hooks.Apply(BlockHooks.Rendered.For(definition.Name), html, args);
        }

        /// <summary>5. 渲染：先子后父，渲染器或模板，带上 supports 包装；返回 HTML 与这块的缓存标签。</summary>
        private async ValueTask<CachedBlock> RenderCoreAsync(BlockDefinition definition, Block ready, IReadOnlyDictionary<string, object?> childContext)
        {
            var children = new Html[ready.Children.Count];
            for (var i = 0; i < children.Length; i++)
            {
                children[i] = await RenderAsync(ready.Children[i], childContext).ConfigureAwait(false);
            }

            var wrapper = BlockWrapper.Build(definition, ready.Attrs ?? default, _styles);
            var context = new BlockRenderContext(ready, definition, children, childContext, _services, _cancellationToken, wrapper, Options);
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

            return new CachedBlock(html, [.. tags]);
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
    private sealed record CachedBlock(Html Html, IReadOnlyList<string> Tags);

    /// <summary>什么都解析不出来的容器：没有 Shell 时让 <see cref="ActivatorUtilities"/> 走无参构造。</summary>
    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
