using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Fluid;
using Fluid.Ast;
using Fluid.Parser;
using Fluid.ViewEngine;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Caching;
using Parlot.Fluent;

namespace NetPress.Theming.Liquid;

public sealed partial class ThemeRuntime
{
    internal const string FragmentBlockKey = "np.fragment-block";
    private const string FragmentTemplateKey = "np.fragment-template";
    private const string FragmentSourceKey = "np.fragment-source";
    private static readonly ConditionalWeakTable<ParseContext, SourceDigest> FragmentSources = new();

    internal static bool HasFragmentStylePreview(HttpContext http) => http.Features.Get<RequestStylePreview>() is not null;

    internal static IFluidTemplate WrapFragmentTemplate(string path, IFluidTemplate template) =>
        new FluidTemplate(new FragmentTemplateScope(path, template));

    private void RegisterFragmentCache(FluidViewParser parser)
    {
        parser.RegisterExpressionBlock("cache", RenderFragmentAsync);
        // 位置和摘要取自 Fluid 实际解析的文本，同路径并发更新时也不会给旧语法树贴上新版本。
        parser.RegisteredTags["cache"] = parser.RegisteredTags["cache"].Then<Statement>((parse, statement) =>
            new FragmentSourceScope(statement, FragmentSources.GetValue(parse, static source =>
                new SourceDigest(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(source.Scanner.Buffer))))),
                parse.Scanner.Cursor.Offset));
        foreach (var name in new[] { "assign", "capture", "cycle", "increment", "decrement", "ifchanged", "layout", "section", "query", "macro", "from" })
        {
            if (parser.RegisteredTags.TryGetValue(name, out var tag))
                parser.RegisteredTags[name] = tag.Then<Statement>(static statement => new FragmentEffect(statement));
        }
    }

    private async ValueTask<Completion> RenderFragmentAsync(Expression expression, IReadOnlyList<Statement> statements,
        TextWriter writer, TextEncoder encoder, TemplateContext context)
    {
        var value = (await expression.EvaluateAsync(context)).ToStringValue();
        if (Tags.Page(context) is not { CacheFragments: true } page
            || page.Services?.GetService<IPublicReadCache>() is not { } cache
            || context.AmbientValues.GetValueOrDefault(FragmentTemplateKey) is not string templatePath
            || context.AmbientValues.GetValueOrDefault(FragmentSourceKey) is not FragmentSourceScope source
            || context.AmbientValues.TryGetValue(FragmentBlockKey, out var block) && block is not string { Length: > 0 }
            || !TryFragmentKey(value, out var group, out var key))
        {
            return await statements.RenderStatementsAsync(writer, encoder, context);
        }

        var identity = JsonSerializer.Serialize<string[]>([
            Theme?.Id ?? "", templatePath, source.Digest.Value, source.Offset.ToString(CultureInfo.InvariantCulture), block as string ?? "", key,
        ]);
        var cancellationToken = page.CancellationToken;
        var entry = await cache.OpenAsync(PublicReadAreas.Fragment, identity, group, cancellationToken);
        if (entry is null)
            return await statements.RenderStatementsAsync(writer, encoder, context);

        // 命中整页会让片段清理失效。只有公开读取策略真的选择片段时才排除整页。
        page.DocumentCache?.Exclude();
        // 外层片段不能复用子片段的输出，否则独立清除子片段组后仍会返回旧内容。
        page.MarkFragmentEffect();
        if (await entry.ReadAsync(cancellationToken) is { } cached)
        {
            await writer.WriteAsync(Encoding.UTF8.GetString(cached));
            return Completion.Normal;
        }

        var effects = page.FragmentEffects;
        var assets = page.Assets.Queue.MutationVersion;
        using var buffer = new StringWriter(writer.FormatProvider);
        var completion = await statements.RenderStatementsAsync(buffer, encoder, context);
        var output = buffer.ToString();
        await writer.WriteAsync(output);
        if (completion == Completion.Normal && effects == page.FragmentEffects && assets == page.Assets.Queue.MutationVersion
            && !output.Contains(page.Assets.Nonce, StringComparison.Ordinal)
            && (page.ReadCreatedCsrfToken?.Invoke() is not { Length: > 0 } token || !output.Contains(token, StringComparison.Ordinal)))
        {
            page.StageFragment(entry, output);
        }
        return completion;
    }

    private static bool TryFragmentKey(string value, out string group, out string key)
    {
        var separator = value.IndexOf(':', StringComparison.Ordinal);
        group = separator < 0 ? "default" : value[..separator];
        key = separator < 0 ? value : value[(separator + 1)..];
        return group is not ("." or "..") && group.Length is > 0 and <= 64
            && group.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_')
            && key.Length <= 256 && !string.IsNullOrWhiteSpace(key);
    }

    private sealed record SourceDigest(string Value);

    private sealed class FragmentSourceScope(Statement statement, SourceDigest digest, int offset) : Statement
    {
        public SourceDigest Digest { get; } = digest;
        public int Offset { get; } = offset;

        public override async ValueTask<Completion> WriteToAsync(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var values = context.AmbientValues;
            var hadPrevious = values.TryGetValue(FragmentSourceKey, out var previous);
            values[FragmentSourceKey] = this;
            try
            {
                return await statement.WriteToAsync(writer, encoder, context);
            }
            finally
            {
                if (hadPrevious)
                    values[FragmentSourceKey] = previous!;
                else
                    values.Remove(FragmentSourceKey);
            }
        }
    }

    // 由 Fluid 的 TemplateParsed 回调安装，view、layout、include 和 render 各自带实际逻辑路径。
    private sealed class FragmentTemplateScope(string path, IFluidTemplate template) : Statement
    {
        public override async ValueTask<Completion> WriteToAsync(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            var values = context.AmbientValues;
            var hadPrevious = values.TryGetValue(FragmentTemplateKey, out var previous);
            if (hadPrevious)
                Tags.Page(context)?.MarkFragmentEffect(); // 外层片段不能掩盖另一个模板的独立失效。
            values[FragmentTemplateKey] = path;
            try
            {
                await template.RenderAsync(writer, encoder, context);
                return Completion.Normal;
            }
            finally
            {
                if (hadPrevious)
                    values[FragmentTemplateKey] = previous!;
                else
                    values.Remove(FragmentTemplateKey);
            }
        }
    }

    private sealed class FragmentEffect(Statement statement) : Statement
    {
        public override ValueTask<Completion> WriteToAsync(TextWriter writer, TextEncoder encoder, TemplateContext context)
        {
            Tags.Page(context)?.MarkFragmentEffect();
            return statement.WriteToAsync(writer, encoder, context);
        }
    }
}
