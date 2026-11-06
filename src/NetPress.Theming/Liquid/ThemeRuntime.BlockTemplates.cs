using System.Collections.Concurrent;
using Fluid;
using NetPress.Blocks;
using NetPress.Theming.Views;

namespace NetPress.Theming.Liquid;

public sealed partial class ThemeRuntime
{
    private ConcurrentDictionary<string, BlockTree> _blockTemplates = new(StringComparer.Ordinal);

    /// <summary>区块模板先渲染主体并收集资源，再输出系统文档；Liquid 模板沿用原有布局执行。</summary>
    internal async Task RenderPageTemplateAsync(TextWriter writer, string path, TemplateContext context, CancellationToken cancellationToken)
    {
        if (!path.EndsWith(".json", StringComparison.Ordinal))
        {
            await Renderer.RenderViewAsync(writer, path, context).ConfigureAwait(false);
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!path.StartsWith("templates/", StringComparison.Ordinal) || !TemplateValidator.IsAllowedPath(path))
            throw new FileNotFoundException("Invalid block template path.", path);
        var tree = Volatile.Read(ref _blockTemplates).GetOrAdd(path, key =>
        {
            var file = Files.GetFileInfo(key);
            if (!file.Exists)
                throw new FileNotFoundException("Block template not found.", key);
            using var stream = file.CreateReadStream();
            using var reader = new StreamReader(stream);
            return TemplateValidator.ParseBlockTemplate(reader.ReadToEnd());
        });
        var page = Tags.Page(context);
        if (page?.Services?.GetService(typeof(IBlockRenderer)) is not IBlockRenderer renderer)
            throw new InvalidOperationException("Block templates require the block renderer.");
        var content = page.Request?.Content;
        var body = await renderer.RenderAsync(tree, BlockContexts.For(content?.Ref, page, model: content), cancellationToken).ConfigureAwait(false);
        context.SetValue("np_block_template_body", body);
        await Renderer.RenderViewAsync(writer, "internal/block-document.liquid", context).ConfigureAwait(false);
    }
}
