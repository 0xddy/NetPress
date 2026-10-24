using System.Collections.Concurrent;
using System.Globalization;
using Fluid;
using Microsoft.Extensions.Logging;
using NetPress.Blocks;
using NetPress.Theming.Views;

namespace NetPress.Theming.Liquid;

/// <summary>
/// <see cref="IBlockTemplateRenderer"/>：用主题的 Fluid 解析器与选项渲染区块的 Liquid 模板，所以过滤器（<c>t</c>、<c>asset_url</c>）、
/// 标签（<c>{% asset %}</c>）与翻译表跟页面模板里完全一样。
/// 查找顺序是「主题层叠里的 <c>blocks/{命名空间}/{名字}.liquid</c>（覆盖层 → 子主题 → 父主题 → 插件 → 核心）→ 定义里的
/// <see cref="BlockRender.Template"/>（<c>block.json</c> 读出来的绝对路径）」，所以主题能覆盖任何区块的模板。
/// 解析结果按路径缓存并比对修改时间（与片段缓存 <see cref="ThemeTemplateCache"/> 同一套判断：精确相等，因为覆盖层的时间可能比主题文件早）；
/// <see cref="ThemeRuntime.Invalidate"/> 清掉查找缓存后，下一次拿到的修改时间不同就重新解析。
/// 模板找不到按路径只警告一次；解析或渲染出错记日志并返回空，不让整页失败。
/// </summary>
public sealed class LiquidBlockTemplateRenderer : IBlockTemplateRenderer
{
    private readonly ThemeRuntime _runtime;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, (DateTimeOffset LastModified, IFluidTemplate Template)> _templates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _warned = new(StringComparer.Ordinal);

    /// <summary>创建渲染器。</summary>
    /// <param name="runtime">主题运行时（解析器、选项、层叠文件提供者）。</param>
    /// <param name="logger">日志。</param>
    public LiquidBlockTemplateRenderer(ThemeRuntime runtime, ILogger<LiquidBlockTemplateRenderer> logger)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(logger);
        _runtime = runtime;
        _logger = logger;
    }

    /// <summary>主题里覆盖某个区块模板的相对路径（<c>core/quote</c> → <c>blocks/core/quote.liquid</c>）。</summary>
    /// <param name="blockName">区块名（<c>命名空间/名字</c>）。</param>
    /// <returns>相对路径。</returns>
    public static string ThemePathFor(string blockName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockName);
        return "blocks/" + LayeredFileProvider.Normalize(blockName) + ".liquid";
    }

    /// <summary>
    /// 主题层叠里有没有这个区块的模板覆盖。渲染管线用它决定「主题的 <c>blocks/*.liquid</c> 优先于定义里的 C# 渲染器」：
    /// 没有覆盖才走 <see cref="BlockRenderKind.Renderer"/>。
    /// </summary>
    /// <param name="blockName">区块名。</param>
    /// <returns>有覆盖为 <see langword="true"/>。</returns>
    public bool HasThemeTemplate(string blockName)
    {
        var path = ThemePathFor(blockName);
        return TemplateValidator.IsAllowedPath(path) && _runtime.Files.GetFileInfo(path).Exists;
    }

    /// <inheritdoc />
    public async ValueTask<Html> RenderAsync(BlockTemplateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (await LocateAsync(request.Definition, cancellationToken).ConfigureAwait(false) is not { } source)
        {
            var missing = ThemePathFor(request.Definition.Name);
            if (_warned.TryAdd(missing, true))
            {
                ThemingLog.BlockTemplateMissing(_logger, request.Definition.Name, missing);
            }

            return Html.Empty;
        }

        IFluidTemplate template;
        if (_templates.TryGetValue(source.Path, out var cached) && cached.LastModified == source.LastModified)
        {
            template = cached.Template;
        }
        else
        {
            if (!_runtime.Options.Parser.TryParse(source.Text, out var parsed, out var error))
            {
                if (_warned.TryAdd(source.Path + "\n" + source.LastModified.UtcTicks.ToString(CultureInfo.InvariantCulture), true))
                {
                    ThemingLog.BlockTemplateUnparsable(_logger, request.Definition.Name, source.Path, error ?? "");
                }

                return Html.Empty;
            }

            template = parsed;
            _templates[source.Path] = (source.LastModified, template);
        }

        try
        {
            using var writer = new StringWriter(CultureInfo.InvariantCulture);
            await template.RenderAsync(writer, ThemeRuntime.Encoder, Context(request)).ConfigureAwait(false);
            return new Html(writer.ToString());
        }
        catch (Exception ex) when (ex is FluidException or ParseException or InvalidOperationException or FormatException or IOException)
        {
            ThemingLog.BlockTemplateFailed(_logger, request.Definition.Name, source.Path, ex);
            return Html.Empty;
        }
    }

    /// <summary>模板里能看到的东西：<c>block</c>（id、type、wrapper_attributes、attrs）、<c>attrs</c>、<c>children</c>、<c>context</c>。</summary>
    private TemplateContext Context(BlockTemplateRequest request)
    {
        var inner = request.Context;
        var attrs = JsonValues.ToObject(inner.Attrs) ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        var visible = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in inner.Context)
        {
            if (!string.Equals(key, PageContext.AmbientKey, StringComparison.Ordinal))
            {
                visible[key] = value;
            }
        }

        var context = new TemplateContext(_runtime.Options.TemplateOptions) { AllowModelMembers = false };
        context.SetValue("block", new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = inner.Block.Id,
            ["type"] = inner.Block.Type,
            ["wrapper_attributes"] = new Html(inner.Wrapper()),
            ["attrs"] = attrs,
        });
        context.SetValue("attrs", attrs);
        context.SetValue("children", inner.ChildrenHtml);
        context.SetValue("context", visible);
        if (inner.Context.TryGetValue(PageContext.AmbientKey, out var ambient) && ambient is PageContext page)
        {
            context.AmbientValues[PageContext.AmbientKey] = page;   // {% asset %} / {% csrf %} 要它
        }

        return context;
    }

    /// <summary>先在主题层叠里找 <c>blocks/{命名空间}/{名字}.liquid</c>，没有再用定义里的模板文件。</summary>
    private async ValueTask<TemplateSource?> LocateAsync(BlockDefinition definition, CancellationToken cancellationToken)
    {
        var path = ThemePathFor(definition.Name);
        if (TemplateValidator.IsAllowedPath(path))
        {
            var file = _runtime.Files.GetFileInfo(path);
            if (file.Exists)
            {
                using var stream = file.CreateReadStream();
                using var reader = new StreamReader(stream);
                var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                return new TemplateSource(path, file.LastModified, text);
            }
        }

        if (definition.Render is { Kind: BlockRenderKind.Liquid, Template: { Length: > 0 } template } && File.Exists(template))
        {
            var text = await File.ReadAllTextAsync(template, cancellationToken).ConfigureAwait(false);
            return new TemplateSource(template, File.GetLastWriteTimeUtc(template), text);
        }

        return null;
    }

    /// <summary>找到的模板：路径（缓存键与日志都用它）、修改时间、内容。</summary>
    private readonly record struct TemplateSource(string Path, DateTimeOffset LastModified, string Text);
}
