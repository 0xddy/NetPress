using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NetPress.Blocks;

/// <summary>
/// 区块渲染的分发器：解析 → 按名字在 <see cref="IBlockRegistry"/> 里找定义 → 补缺省值与版本迁移 → 先渲染子区块 →
/// 解析定义声明的 <see cref="BlockRenderer"/> 并调用 → 拼起来。没有定义的类型、以及定义里 <see cref="BlockRenderKind.None"/>
/// 或 <see cref="BlockRenderKind.Liquid"/> 的区块，本周前台不输出（Liquid 模板、钩子、缓存与 supports 包装是第 3 周的事）。
/// </summary>
/// <remarks>
/// 生命周期的局限：它是 Shell 单例，<see cref="BlockRenderContext.Services"/> 拿到的是 Shell 根容器而不是请求作用域，
/// 所以区块渲染器现在只能注入单例服务。第 3 周把渲染搬到作用域服务上之后这条限制消失。
/// </remarks>
public sealed class CoreBlockRenderer : IBlockRenderer
{
    private static readonly IReadOnlyDictionary<string, object?> EmptyContext = new Dictionary<string, object?>(StringComparer.Ordinal);

    private readonly IBlockRegistry _registry;
    private readonly IServiceProvider _services;
    private readonly ConcurrentDictionary<Type, BlockRenderer> _renderers = new();
    private readonly ILogger? _log;

    /// <summary>创建分发器。</summary>
    /// <param name="registry">区块注册表；不给时用只含核心区块的缺省注册表（单元测试与没有 Shell 容器的场合）。</param>
    /// <param name="services">Shell 根容器；不给时渲染器只能用无参构造。</param>
    public CoreBlockRenderer(IBlockRegistry? registry = null, IServiceProvider? services = null)
    {
        _registry = registry ?? CoreBlocks.Default;
        _services = services ?? EmptyServices.Instance;
        _log = _services.GetService<ILoggerFactory>()?.CreateLogger<CoreBlockRenderer>();
        SupportedTypes = [.. _registry.All.Where(static d => d.Render.Kind == BlockRenderKind.Renderer).Select(static d => d.Name)];
    }

    /// <inheritdoc />
    public IReadOnlyList<string> SupportedTypes { get; }

    /// <inheritdoc />
    public Html Render(BlockTree tree)
    {
        var pending = RenderAsync(tree, CancellationToken.None);
        if (pending.IsCompletedSuccessfully)
        {
            return pending.Result;
        }

        // 核心区块的渲染器都是同步的，所以这条路本周走不到。插件的异步渲染器要等第 3 周的作用域渲染服务与异步入口。
        throw new NotSupportedException("这棵区块树里有异步的区块渲染器，同步的 Render 不支持；请改用 RenderAsync");
    }

    /// <summary>异步渲染整棵树。</summary>
    /// <param name="tree">区块树。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>HTML。</returns>
    public async ValueTask<Html> RenderAsync(BlockTree tree, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (tree.IsEmpty)
        {
            return Html.Empty;
        }

        var builder = new StringBuilder(1024);
        foreach (var block in tree.Blocks)
        {
            builder.Append((await RenderBlockAsync(block, cancellationToken).ConfigureAwait(false)).Value);
        }

        return new Html(builder.ToString());
    }

    private async ValueTask<Html> RenderBlockAsync(Block block, CancellationToken cancellationToken)
    {
        if (_registry.Find(block.Type) is not { } definition)
        {
            return Html.Empty;
        }

        if (definition.Render.Kind != BlockRenderKind.Renderer || definition.Render.RendererType is not { } type)
        {
            return Html.Empty;
        }

        var migrated = BlockSchema.Migrate(definition, block);
        var ready = new Block
        {
            Id = migrated.Id,
            Type = migrated.Type,
            Attrs = BlockSchema.ApplyDefaults(definition, migrated.Attrs),
            Version = migrated.Version,
            Children = migrated.Children,
        };

        var children = new Html[ready.Children.Count];
        for (var i = 0; i < children.Length; i++)
        {
            children[i] = await RenderBlockAsync(ready.Children[i], cancellationToken).ConfigureAwait(false);
        }

        var renderer = _renderers.GetOrAdd(type, static (key, services) => (BlockRenderer)ActivatorUtilities.GetServiceOrCreateInstance(services, key), _services);
        var context = new BlockRenderContext(ready, definition, children, EmptyContext, _services, cancellationToken);
        try
        {
            return await renderer.RenderAsync(context).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            // 属性与渲染器声明的类型对不上（老内容、手写 JSON）：这一块不输出，保持阶段 2「读不出就当没有」的宽容
            BlocksLog.AttributesUnreadable(_log, block.Type, ex.Message);
            return Html.Empty;
        }
    }

    /// <summary>什么都解析不出来的容器：没有 Shell 时让 <see cref="ActivatorUtilities"/> 走无参构造。</summary>
    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
