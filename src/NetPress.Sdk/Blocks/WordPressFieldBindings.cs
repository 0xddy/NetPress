using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Blocks;

/// <summary>区块树同时保存可运行的字段绑定和外来声明。读取历史树和导入新文件使用同一组映射。</summary>
internal static class WordPressFieldBindings
{
    private const string NativeSource = "core/post-meta";
    private const string Opaque = "wpBindingDeclarations";

    private static readonly (string Type, string Native, string Local)[] Slots =
    [
        ("core/paragraph", "content", "text"), ("core/heading", "content", "text"),
        ("core/list-item", "content", "text"),
        ("core/image", "url", "src"), ("core/image", "alt", "alt"), ("core/image", "caption", "caption"),
        ("core/image", "id", "media"), ("core/image", "title", "title"),
        ("core/button", "text", "text"), ("core/button", "url", "url"),
        ("core/button", "linkTarget", "target"), ("core/button", "rel", "rel"),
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
            if (slot.Local is not null && value is JsonObject { Count: 2 } declaration &&
                declaration["source"] is JsonValue source && source.TryGetValue<string>(out var id) && id == NativeSource &&
                declaration["args"] is JsonObject args && args["key"] is JsonValue key &&
                key.TryGetValue<string>(out var field) && IsPublicKey(field))
            {
                bindings ??= block.Bindings is null ? new(StringComparer.Ordinal) : new(block.Bindings, StringComparer.Ordinal);
                // 旧副本可能同时带显式绑定。保留作者最后的选择，同时消费过时的影子声明。
                bindings.TryAdd(slot.Local, new BlockBinding { Source = BlockBindingSources.Field, Args = ToElement(args) });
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
        return declarations is { Count: > 0 } ? declarations : null;
    }

    private static bool IsPublicKey(string? key) => !string.IsNullOrWhiteSpace(key) && !key.StartsWith('_');

    private static JsonElement ToElement(JsonObject node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        return document.RootElement.Clone();
    }
}
