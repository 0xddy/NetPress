using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetPress.Localization.Po;

namespace NetPress.Localization.Extraction;

/// <summary>校验核心资源，以中文 PO 为唯一维护源生成各宿主的中文回退表。</summary>
public static partial class CatalogCompiler
{
    /// <summary>检查重复、未知、缺失、复数形与中英文占位符；不能再从稳定键推断占位符。</summary>
    public static IReadOnlyList<string> Validate(PoCatalog template, PoCatalog chinese, PoCatalog english)
    {
        var errors = new List<string>();
        foreach (var (name, catalog) in new[] { ("POT", template), ("zh-CN", chinese), ("en-US", english) })
        {
            foreach (var entry in catalog.Entries)
            {
                if (!StableKeyPattern().IsMatch(entry.Id) || (entry.PluralId is not null && !StableKeyPattern().IsMatch(entry.PluralId)))
                {
                    errors.Add($"{name} 非稳定语义键：{entry.Key}");
                }
            }

            foreach (var group in catalog.Entries.GroupBy(static e => e.Key, StringComparer.Ordinal).Where(static g => g.Count() > 1))
            {
                errors.Add($"{name} 重复键：{group.Key}");
            }

            if (name == "POT")
            {
                continue;
            }

            if (catalog.Header("Language") != name)
            {
                errors.Add($"{name} 的 Language 头不正确");
            }

            foreach (var entry in catalog.Entries)
            {
                if (!template.TryGet(entry.Context, entry.Id, out _))
                {
                    errors.Add($"{name} 未知键：{entry.Key}");
                }
            }

            foreach (var entry in template.Entries)
            {
                if (!catalog.TryGet(entry.Context, entry.Id, out var translated))
                {
                    errors.Add($"{name} 缺失键：{entry.Key}");
                    continue;
                }

                if (translated.PluralId != entry.PluralId)
                {
                    errors.Add($"{name} 复数键不一致：{entry.Key}");
                }

                var count = entry.PluralId is null ? 1 : catalog.Plural.Count;
                if (translated.IsFuzzy || translated.Translations.Count != count || translated.Translations.Any(string.IsNullOrEmpty))
                {
                    errors.Add($"{name} 译文或复数形式不全：{entry.Key}");
                }
            }
        }

        foreach (var entry in chinese.Entries)
        {
            if (!english.TryGet(entry.Context, entry.Id, out var translated) || entry.Translations.Count == 0)
            {
                continue;
            }

            // 两形资源逐形比较；中文只有一形时，它是英文各形的占位符基准。
            // “一个插件可更新”这类单数句可以不带数量，复数句仍需保留 {0}。
            for (var index = 0; index < translated.Translations.Count; index++)
            {
                var form = translated.Translations[index];
                var source = entry.Translations[Math.Min(index, entry.Translations.Count - 1)];
                if (!Placeholders(source).SetEquals(Placeholders(form)))
                {
                    errors.Add($"中英文占位符不一致：{entry.Key} → {form}");
                }
            }
        }

        return errors;
    }

    /// <summary>生成 SDK 回退表，键遵循 gettext 上下文约定。</summary>
    public static string RenderSdk(PoCatalog chinese) => RenderCSharp(chinese.Entries, "NetPress.Localization", "SourceMessages", true);

    /// <summary>UI 无需引用 SDK，只保留 NpText 的中文默认文案。</summary>
    public static string RenderUi(PoCatalog chinese) => RenderUi(chinese, chinese);

    /// <summary>按当前 POT 的源码位置选取 UI 文案，译文来自中文 PO。</summary>
    public static string RenderUi(PoCatalog chinese, PoCatalog template) => RenderCSharp(
        FromSources(chinese, template, static file => file == "src/NetPress.UI/NpText.cs"), "NetPress.UI", "NpTextDefaults", false);

    /// <summary>浏览器只携带 TS / TSX 出处的资源，保留上下文、复数形与 PO 规则。</summary>
    public static string RenderScript(PoCatalog chinese) => RenderScript(chinese, chinese);

    /// <summary>按当前 POT 的源码位置选取浏览器文案，保留中文 PO 的译文和复数规则。</summary>
    public static string RenderScript(PoCatalog chinese, PoCatalog template)
    {
        var entries = FromSources(chinese, template, static file =>
                file.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) || PotExtractor.IsSharedLabelMetadata(file))
            .OrderBy(static e => e.Key, StringComparer.Ordinal).ToArray();
        var builder = new StringBuilder("/** 自动生成：中文 PO 为唯一维护源，请运行 i18n compile。 */\nexport const sourceMessages: Record<string, string> = {\n");
        foreach (var entry in entries)
        {
            builder.Append("  ").Append(Quote(entry.Key)).Append(": ").Append(Quote(entry.Translations[0])).Append(",\n");
        }

        builder.Append("};\n\nexport const sourcePlurals: Record<string, {forms: string[], rule: string}> = {\n");
        foreach (var entry in entries.Where(static e => e.PluralId is not null))
        {
            builder.Append("  ").Append(Quote(entry.Key)).Append(": {forms: [")
                .AppendJoin(", ", entry.Translations.Select(Quote)).Append("], rule: ").Append(Quote(chinese.Plural.Expression)).Append("},\n");
        }

        return builder.Append("};\n").ToString();
    }

    private static string RenderCSharp(IEnumerable<PoEntry> entries, string ns, string type, bool forms)
    {
        var valueType = forms ? "string[]" : "string";
        var builder = new StringBuilder("// <auto-generated/>\n// 中文 PO 为唯一维护源，请运行 i18n compile。\nnamespace ");
        builder.Append(ns).Append(";\ninternal static class ").Append(type)
            .Append("\n{\n    internal static readonly System.Collections.Generic.IReadOnlyDictionary<string, ").Append(valueType)
            .Append("> Values = new System.Collections.Generic.Dictionary<string, ").Append(valueType).Append(">(System.StringComparer.Ordinal)\n    {\n");
        foreach (var entry in entries.OrderBy(static e => e.Key, StringComparer.Ordinal))
        {
            builder.Append("        [").Append(Quote(forms ? entry.Key : entry.Id)).Append("] = ");
            if (forms)
            {
                builder.Append('[').AppendJoin(", ", entry.Translations.Select(Quote)).Append(']');
            }
            else
            {
                builder.Append(Quote(entry.Translations[0]));
            }

            builder.Append(",\n");
        }

        return builder.Append("    };\n}\n").ToString();
    }

    private static IEnumerable<PoEntry> FromSources(PoCatalog chinese, PoCatalog template, Func<string, bool> include) =>
        chinese.Entries.Where(e => template.TryGet(e.Context, e.Id, out var source) && source.References.Any(r => include(ReferenceFile(r))));

    private static string ReferenceFile(string reference)
    {
        var colon = reference.LastIndexOf(':');
        return (colon < 0 ? reference : reference[..colon]).Replace('\\', '/');
    }

    // JSON 字符串转义同时适用于 C# 与 TypeScript，控制符（包括 U+0004）不会写入源码。
    private static string Quote(string value) => JsonSerializer.Serialize(value);

    private static HashSet<string> Placeholders(string value) => PlaceholderPattern().Matches(value)
        .Select(static m => m.Value).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"(?<!\{)\{\d+(?:,[^}:]+)?(?::[^}]+)?\}(?!\})|%(?:\d+\$)?[dsf]")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9]*(\.[A-Za-z0-9]+)+\z")]
    private static partial Regex StableKeyPattern();
}
