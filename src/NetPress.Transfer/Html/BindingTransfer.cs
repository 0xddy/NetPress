using System.Text.Json;
using System.Text.Json.Nodes;
using NetPress.Blocks;

namespace NetPress.Transfer.Html;

/// <summary>转换两端都支持的字段绑定。其余声明随普通扩展属性往返，不交给本站数据源执行。</summary>
internal static class BindingTransfer
{
    private const string NativeSource = "core/post-meta";
    private const string Opaque = "wpBindingDeclarations";

    private static readonly (string Type, string Native, string Local)[] Slots =
    [
        ("core/paragraph", "content", "text"), ("core/heading", "content", "text"),
        ("core/image", "url", "src"), ("core/image", "alt", "alt"), ("core/image", "caption", "caption"),
        ("core/button", "text", "text"), ("core/button", "url", "url"),
    ];

    internal static JsonObject? Declarations(JsonObject? attributes) =>
        (attributes?["metadata"] as JsonObject)?["bindings"] as JsonObject;

    private static JsonElement? OpaqueDeclarations(Block block) => block.Attrs is { ValueKind: JsonValueKind.Object } attrs &&
        attrs.TryGetProperty(Opaque, out var declarations) && declarations.ValueKind == JsonValueKind.Object ? declarations : null;

    internal static bool HasDeclarations(Block block) => block.Bindings is { Count: > 0 } || OpaqueDeclarations(block).HasValue;

    internal static void Import(Block block, JsonObject? attributes)
    {
        if (Declarations(attributes) is not { Count: > 0 } declarations)
            return;
        var bindings = new Dictionary<string, BlockBinding>(StringComparer.Ordinal);
        var opaque = new JsonObject();
        foreach (var (name, value) in declarations)
        {
            var slot = Array.Find(Slots, slot => slot.Type == block.Type && slot.Native == name);
            if (slot.Local is not null && value is JsonObject { Count: 2 } declaration &&
                declaration["source"] is JsonValue source && source.TryGetValue<string>(out var id) && id == NativeSource &&
                declaration["args"] is JsonObject args && args["key"] is JsonValue key &&
                key.TryGetValue<string>(out var field) && IsPublicKey(field))
            {
                bindings[slot.Local] = new BlockBinding { Source = BlockBindingSources.Field, Args = JsonSerializer.SerializeToElement(args) };
            }
            else
            {
                opaque[name] = value?.DeepClone();
            }
        }
        if (bindings.Count > 0)
            block.Bindings = bindings;
        if (opaque.Count > 0)
        {
            var attrs = block.Attrs is { ValueKind: JsonValueKind.Object } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : new JsonObject();
            attrs[Opaque] = opaque;
            block.Attrs = JsonSerializer.SerializeToElement(attrs);
        }
    }

    internal static string? Export(Block block, string? attributes)
    {
        var declarations = OpaqueDeclarations(block) is { } raw ? JsonNode.Parse(raw.GetRawText())!.AsObject() : null;
        if (block.Bindings is { Count: > 0 } bindings)
        {
            foreach (var (type, native, local) in Slots)
            {
                if (type != block.Type || !bindings.TryGetValue(local, out var binding) || binding.Source != BlockBindingSources.Field ||
                    !IsPublicKey(binding.Arg("key")) || binding.Args is not { } args)
                {
                    continue;
                }
                declarations ??= new JsonObject();
                declarations[native] = new JsonObject { ["source"] = NativeSource, ["args"] = JsonNode.Parse(args.GetRawText()) };
            }
        }
        if (declarations is not { Count: > 0 })
            return attributes;
        var result = attributes is null ? new JsonObject() : JsonNode.Parse(attributes)!.AsObject();
        if (result["metadata"] is not JsonObject metadata)
            result["metadata"] = metadata = new JsonObject();
        metadata["bindings"] = declarations;
        return result.ToJsonString().Replace("--", "\\u002d\\u002d", StringComparison.Ordinal);
    }

    private static bool IsPublicKey(string? key) => !string.IsNullOrWhiteSpace(key) && !key.StartsWith('_');
}
