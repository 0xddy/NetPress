using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Blocks;

/// <summary>区块树同时保存可运行的字段绑定和外来声明。读取历史树和导入新文件使用同一组映射。</summary>
internal static class WordPressFieldBindings
{
    private const string NativeSource = "core/post-meta";
    private const string FormatSource = "twentytwentyfive/format";
    private const string Opaque = "wpBindingDeclarations";

    private static readonly (string Type, string Native, string Local)[] Slots =
    [
        .. PatternOverrides.Slots,
        ("core/details", "summary", "summary"), ("core/accordion-heading", "title", "title"),
        ("core/file", "fileName", "fileName"), ("core/file", "href", "href"),
        ("core/file", "textLinkHref", "textLinkHref"), ("core/file", "downloadButtonText", "downloadButtonText"),
    ];

    private static JsonElement? OpaqueDeclarations(Block block) => block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
        attrs.TryGetProperty(Opaque, out var declarations) && declarations.ValueKind == JsonValueKind.Object ? declarations : null;

    internal static bool HasDeclarations(Block block) => block.Bindings is { Count: > 0 } || OpaqueDeclarations(block).HasValue;

    internal static void Restore(Block block)
    {
        if (OpaqueDeclarations(block) is not { } raw)
            return;
        try
        {
            Read(block, JsonNode.Parse(raw.GetRawText())!.AsObject(), stored: true);
        }
        catch (ArgumentException)
        {
            // JsonElement 可以保留重复键，JsonObject 不能。歧义声明保留在旧树中，不执行也不中断读取。
        }
    }

    internal static void Read(Block block, JsonObject declarations, bool stored = false)
    {
        Dictionary<string, BlockBinding>? bindings = null;
        JsonObject? remaining = null;
        foreach (var (name, value) in declarations)
        {
            var slot = Array.Find(Slots, slot => slot.Type == block.Type && slot.Native == name);
            var local = slot.Local;
            BlockBinding? binding = null;
            if (value is JsonObject { Count: 1 } pattern && pattern["source"] is JsonValue source &&
                source.TryGetValue<string>(out var id) && id == PatternOverrides.Source &&
                PatternOverrides.Slots.Any(item => item.Type == block.Type && (name == PatternOverrides.Default || item.Native == name)))
            {
                local = name == PatternOverrides.Default ? name : local;
                binding = new BlockBinding { Source = PatternOverrides.Source };
            }
            else if (local is not null)
            {
                binding = Parse(block.Type, value);
            }
            if (local is not null && binding is not null)
            {
                bindings ??= block.Bindings is null ? new(StringComparer.Ordinal) : new(block.Bindings, StringComparer.Ordinal);
                // 旧副本可能同时带显式绑定。保留作者最后的选择，同时消费过时的影子声明。
                bindings.TryAdd(local, binding);
            }
            else
            {
                remaining ??= new JsonObject();
                remaining[name] = value?.DeepClone();
            }
        }
        if (stored && bindings is null)
            return;
        if (stored || remaining is not null)
        {
            var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
            if (remaining is null)
                attrs.Remove(Opaque);
            else
                attrs[Opaque] = remaining;
            block.Attrs = ToElement(attrs);
        }
        if (bindings is not null)
            block.Bindings = bindings;
    }

    private static BlockBinding? Parse(string type, JsonNode? value)
    {
        if (type == "core/paragraph" && value is JsonObject { Count: 1 } format && format["source"] is JsonValue formatSource
            && formatSource.TryGetValue<string>(out var formatId) && formatId == FormatSource)
        {
            return new BlockBinding { Source = BlockBindingSources.Content, Args = ToElement(new JsonObject { ["key"] = "format" }) };
        }

        if (value is not JsonObject { Count: 2 } declaration || declaration["source"] is not JsonValue source ||
            !source.TryGetValue<string>(out var id) || declaration["args"] is not JsonObject args)
        {
            return null;
        }
        if (id == NativeSource && args["key"] is JsonValue key && key.TryGetValue<string>(out var field) && IsPublicKey(field))
            return new BlockBinding { Source = BlockBindingSources.Field, Args = ToElement(args) };
        if (type == "core/post-date" && id == "core/post-data" && args.Count == 1 &&
            args["field"] is JsonValue date && date.TryGetValue<string>(out var name) && name is "date" or "modified")
        {
            return new BlockBinding { Source = BlockBindingSources.Content, Args = ToElement(new JsonObject { ["key"] = name }) };
        }
        return null;
    }

    internal static JsonObject? Write(Block block)
    {
        JsonObject? declarations = null;
        if (OpaqueDeclarations(block) is { } raw)
        {
            declarations = new JsonObject();
            foreach (var declaration in raw.EnumerateObject())
                declarations[declaration.Name] = JsonNode.Parse(declaration.Value.GetRawText());
        }
        if (block.Bindings is { Count: > 0 } bindings)
        {
            if (bindings.GetValueOrDefault(PatternOverrides.Default)?.Source == PatternOverrides.Source &&
                PatternOverrides.Slots.Any(slot => slot.Type == block.Type))
            {
                declarations ??= new JsonObject();
                declarations[PatternOverrides.Default] = new JsonObject { ["source"] = PatternOverrides.Source };
            }
            foreach (var (type, native, local) in Slots)
            {
                if (type != block.Type || !bindings.TryGetValue(local, out var binding))
                    continue;
                JsonObject declaration;
                if (binding.Source == BlockBindingSources.Field && IsPublicKey(binding.Arg("key")) && binding.Args is { } args)
                    declaration = new JsonObject { ["source"] = NativeSource, ["args"] = JsonNode.Parse(args.GetRawText()) };
                else if (type == "core/post-date" && binding.Source == BlockBindingSources.Content && binding.Arg("key") is "date" or "modified")
                    declaration = new JsonObject { ["source"] = "core/post-data", ["args"] = new JsonObject { ["field"] = binding.Arg("key") } };
                else if (type == "core/paragraph" && binding.Source == BlockBindingSources.Content && binding.Arg("key") == "format")
                    declaration = new JsonObject { ["source"] = FormatSource };
                else if (binding.Source == PatternOverrides.Source && PatternOverrides.Slots.Contains((type, native, local)))
                    declaration = new JsonObject { ["source"] = PatternOverrides.Source };
                else
                    continue;
                declarations ??= new JsonObject();
                declarations[native] = declaration;
            }
        }
        return declarations is { Count: > 0 } ? declarations : null;
    }

    private static bool IsPublicKey(string? key) => !string.IsNullOrWhiteSpace(key) && !key.StartsWith('_');

    private static JsonElement ToElement(JsonObject node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }
}
