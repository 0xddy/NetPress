using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fluid;
using NetPress.Blocks;
using NetPress.Themes;

namespace NetPress.Theming.Liquid;

/// <summary>执行主题外壳并捕获它实际选择的区块样板与共享区域。</summary>
internal sealed partial class VisualTemplateSource(ThemeRuntime runtime) : IVisualTemplateSource
{
    internal const string CaptureKey = "NetPress.VisualTemplateSource";

    public async Task<VisualTemplateDocument?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!IsTopLevelTemplate(path))
            return null;
        var file = runtime.Files.GetFileInfo(path);
        if (!file.Exists)
            return null;
        if (path.EndsWith(".json", StringComparison.Ordinal))
        {
            using var stream = file.CreateReadStream();
            using var reader = new StreamReader(stream);
            return VisualTemplateFormat.Read(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        }

        if (runtime.Theme?.Id != VisualTemplateFormat.TwentyTwentyFiveFrame || runtime.Overrides.GetFileInfo(path).Exists ||
            runtime.Overrides.Paths.Any(static file => file is "layouts/base.liquid" or "layouts/document.liquid" or "parts/header.liquid" or "parts/footer.liquid"))
        {
            return null;
        }

        var capture = new Capture();
        var context = new TemplateContext(runtime.Options.TemplateOptions) { AllowModelMembers = false };
        context.SetValue("theme", runtime.CreateThemeView());
        context.AmbientValues[CaptureKey] = capture;
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        cancellationToken.ThrowIfCancellationRequested();
        await runtime.Renderer.RenderViewAsync(writer, path, context).ConfigureAwait(false);
        var match = TwentyTwentyFiveShell().Match(writer.ToString());
        if (!match.Success || capture.Trees.Count != 1 || match.Groups["blocks"].Value != "0")
            return null;

        var body = new List<Block>();
        if (match.Groups["header"].Success)
            body.Add(Part("header", match.Groups["header"].Value, "site-header"));
        var main = capture.Trees[0].Blocks.ToList();
        if (match.Groups["sidebar"].Success)
            main.Add(Part("aside", match.Groups["sidebar"].Value, "theme-sidebar"));
        body.Add(new Block
        {
            Id = "np-template-main",
            Type = "core/group",
            Children = main,
            Attrs = JsonSerializer.SerializeToElement(new { anchor = "main", className = "np-template-main" }),
        });
        if (match.Groups["footer"].Success)
            body.Add(Part("footer", match.Groups["footer"].Value, "site-footer"));
        return new(new BlockTree { Blocks = body }) { Frame = VisualTemplateFormat.TwentyTwentyFiveFrame };
    }

    internal static bool IsTopLevelTemplate(string path) => path.StartsWith("templates/", StringComparison.Ordinal) &&
        TemplateValidator.IsAllowedPath(path) && !path.AsSpan("templates/".Length).ContainsAny('/', '\\');

    private static Block Part(string tag, string name, string className) => new()
    {
        Id = "np-template-" + tag,
        Type = "core/template-part",
        Attrs = JsonSerializer.SerializeToElement(new { slug = name, tagName = tag, className }),
    };

    // 只转换这个主题已知的文档结构。额外的 HTML、脚本或修改过的外壳继续走源码编辑。
    [GeneratedRegex("""
        <body\s+class="\s*np-twentytwentyfive">\s*<a\s+class="skip-link"(?:\s+data-np-skip-link)?\s+href="\#main">[^<]*</a>\s*
        (?:<header\s+class="site-header">\s*<!--np-region:(?<header>[a-z0-9-]+)-->\s*</header>\s*)?
        <div\s+id="main"\s+tabindex="-1">\s*<!--np-blocks:(?<blocks>\d+)-->\s*
        (?:<aside\s+class="theme-sidebar">\s*<!--np-region:(?<sidebar>[a-z0-9-]+)-->\s*</aside>\s*)?
        </div>\s*(?:<footer\s+class="site-footer">\s*<!--np-region:(?<footer>[a-z0-9-]+)-->\s*</footer>\s*)?\s*</body>
        """, RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant, 500)]
    private static partial Regex TwentyTwentyFiveShell();

    internal sealed class Capture
    {
        internal List<BlockTree> Trees { get; } = [];

        internal string Add(BlockTree tree)
        {
            var index = Trees.Count;
            Trees.Add(tree);
            return "<!--np-blocks:" + index.ToString(CultureInfo.InvariantCulture) + "-->";
        }
    }
}
