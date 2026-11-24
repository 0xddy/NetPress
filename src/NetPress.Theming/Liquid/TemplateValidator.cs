using System.Text.RegularExpressions;
using Fluid;
using NetPress.Themes;

namespace NetPress.Theming.Liquid;

/// <summary><see cref="ITemplateValidator"/>：用主题运行时的解析器解析；布局必须有 <c>{% head %}</c>、<c>{% footer %}</c>、<c>{% renderbody %}</c>；<c>raw</c> 与内联脚本给提示。</summary>
public sealed partial class TemplateValidator : ITemplateValidator
{
    /// <summary>允许的路径前缀与扩展名。</summary>
    public static readonly IReadOnlyList<(string Prefix, string Extension)> AllowedPaths =
    [
        ("templates/", ".liquid"),
        ("templates/", ".json"),
        ("parts/", ".liquid"),
        ("layouts/", ".liquid"),
        ("blocks/", ".liquid"),
        ("patterns/", ".json"),
    ];

    private readonly ThemeRuntime _runtime;

    /// <summary>创建校验器。</summary>
    /// <param name="runtime">主题运行时（解析器）。</param>
    public TemplateValidator(ThemeRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        _runtime = runtime;
    }

    /// <summary>路径是否在允许的范围内（<see cref="AllowedPaths"/>，不含 <c>..</c>）。</summary>
    /// <param name="path">相对路径。</param>
    /// <returns>允许为 <see langword="true"/>。</returns>
    public static bool IsAllowedPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var normalized = LayeredFileProvider.Normalize(path);
        return !normalized.Contains("..", StringComparison.Ordinal) && !normalized.StartsWith('/') && AllowedPaths.Any(a => normalized.StartsWith(a.Prefix, StringComparison.Ordinal) && normalized.EndsWith(a.Extension, StringComparison.Ordinal) && normalized.Length > a.Prefix.Length + a.Extension.Length);
    }

    /// <inheritdoc />
    public TemplateValidationResult Validate(string path, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var errors = new List<string>();
        var warnings = new List<string>();
        var normalized = LayeredFileProvider.Normalize(path ?? "");
        if (!IsAllowedPath(normalized))
        {
            errors.Add("路径只能是 templates/、parts/、layouts/、blocks/ 下的 .liquid 或 templates/、patterns/ 下的 .json");
            return new TemplateValidationResult(errors, warnings);
        }

        if (normalized.EndsWith(".json", StringComparison.Ordinal))
        {
            try
            {
                _ = normalized.StartsWith("templates/", StringComparison.Ordinal) ? ParseBlockTemplate(content) : Blocks.BlockTree.Parse(content);
            }
            catch (System.Text.Json.JsonException ex)
            {
                errors.Add((normalized.StartsWith("templates/", StringComparison.Ordinal) ? "模板不是合法的区块树 JSON：" : "样板不是合法的区块树 JSON：") + ex.Message);
            }

            return new TemplateValidationResult(errors, warnings);
        }

        if (!_runtime.Options.Parser.TryParse(content, out _, out var error))
        {
            errors.Add("模板无法解析：" + error);
        }

        if (normalized.StartsWith("layouts/", StringComparison.Ordinal))
        {
            foreach (var required in new[] { "head", "footer", "renderbody" })
            {
                if (!TagPattern(required).IsMatch(content))
                {
                    errors.Add($"布局必须有 {{% {required} %}}");
                }
            }
        }

        if (RawFilter().IsMatch(content))
        {
            warnings.Add("用了 raw 过滤器：输出不经编码，确认来源可信");
        }

        if (content.Contains("<script", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("模板里有内联脚本：建议放到主题资源文件并按需排队");
        }

        return new TemplateValidationResult(errors, warnings);
    }

    /// <summary>页面区块模板必须显式携带版本和区块数组，避免错误文档被默认为空模板。</summary>
    internal static Blocks.BlockTree ParseBlockTemplate(string content)
    {
        using var document = System.Text.Json.JsonDocument.Parse(content);
        return ParseBlockTemplate(document.RootElement);
    }

    internal static Blocks.BlockTree ParseBlockTemplate(System.Text.Json.JsonElement root)
    {
        if (root.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !root.TryGetProperty("v", out var version) || version.ValueKind != System.Text.Json.JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1 ||
            !root.TryGetProperty("blocks", out var blocks) || blocks.ValueKind != System.Text.Json.JsonValueKind.Array)
        {
            throw new System.Text.Json.JsonException("Expected template v=1 and blocks array.");
        }
        ValidateBlocks(blocks);
        return System.Text.Json.JsonSerializer.Deserialize(root, Blocks.BlockTreeJsonContext.Default.BlockTree) ?? Blocks.BlockTree.Empty;

        static void ValidateBlocks(System.Text.Json.JsonElement blocks)
        {
            foreach (var block in blocks.EnumerateArray())
            {
                if (block.ValueKind != System.Text.Json.JsonValueKind.Object || !block.TryGetProperty("type", out var type) ||
                    type.ValueKind != System.Text.Json.JsonValueKind.String || string.IsNullOrWhiteSpace(type.GetString()))
                {
                    throw new System.Text.Json.JsonException("Expected a template block with a nonempty type.");
                }
                if (block.TryGetProperty("children", out var children) && children.ValueKind != System.Text.Json.JsonValueKind.Null)
                {
                    if (children.ValueKind != System.Text.Json.JsonValueKind.Array)
                        throw new System.Text.Json.JsonException("Expected a template block children array.");
                    ValidateBlocks(children);
                }
            }
        }
    }

    private static Regex TagPattern(string name) => new($@"\{{%-?\s*{name}\b", RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\|\s*raw\b", RegexOptions.CultureInvariant)]
    private static partial Regex RawFilter();
}
