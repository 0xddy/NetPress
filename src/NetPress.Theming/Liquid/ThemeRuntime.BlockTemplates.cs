using System.Collections.Concurrent;
using Fluid;
using NetPress.Blocks;
using NetPress.Themes;
using NetPress.Theming.Views;

namespace NetPress.Theming.Liquid;

public sealed partial class ThemeRuntime
{
    private ConcurrentDictionary<string, VisualTemplateDocument> _blockTemplates = new(StringComparer.Ordinal);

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
        var document = _cacheTemplates
            ? Volatile.Read(ref _blockTemplates).GetOrAdd(path, ReadBlockTemplate)
            : ReadBlockTemplate(path);
        VisualTemplateDocument ReadBlockTemplate(string key)
        {
            var file = Files.GetFileInfo(key);
            if (!file.Exists)
                throw new FileNotFoundException("Block template not found.", key);
            using var stream = file.CreateReadStream();
            using var reader = new StreamReader(stream);
            return VisualTemplateFormat.Read(reader.ReadToEnd());
        }
        var tree = document.Body;
        var page = Tags.Page(context);
        if (page?.Services?.GetService(typeof(IBlockRenderer)) is not IBlockRenderer renderer)
            throw new InvalidOperationException("Block templates require the block renderer.");
        var content = page.Request?.Content;
        var options = BlockContexts.For(content?.Ref, page, model: content);
        var tt5Theme = UsesTwentyTwentyFiveFrame;
        var tt5Frame = tt5Theme && document.Frame == VisualTemplateFormat.TwentyTwentyFiveFrame;
        var names = tree.Flatten().Where(static block => block.Type == "core/template-part")
            .Select(static block => block.GetString("slug")).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (names.Count != 0)
        {
            var values = new Dictionary<string, object?>(options.Context, StringComparer.Ordinal) { [ThemeTemplateParts.TemplateNamesKey] = names };
            if (tt5Frame && context.GetValue("site").ToObjectValue() is SiteView { PrivacyPolicyUrl: { Length: > 0 } privacy })
                values[ThemeTemplateParts.PrivacyKey] = privacy;
            options = options with
            {
                Context = values,
            };
        }
        var body = await renderer.RenderAsync(tree, options, cancellationToken).ConfigureAwait(false);
        context.SetValue("np_block_template_body", body);
        if (tt5Theme)
            context.SetValue("np_tt5_skip_link_label", Translate("跳到主内容"));
        context.SetValue("np_tt5_block_frame", tt5Frame);
        await Renderer.RenderViewAsync(writer, "internal/block-document.liquid", context).ConfigureAwait(false);
    }
}
