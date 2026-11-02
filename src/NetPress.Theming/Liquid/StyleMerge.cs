using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Theming.Liquid;

/// <summary>
/// <c>theme.json</c> 的分层合并（16「分层合并」「子主题」）：对象深度合并（后面的覆盖前面的），元素带 <c>slug</c> 的数组按 slug 合并（同 slug 覆盖，新 slug 追加，保持原顺序），其余数组与标量整体替换。
/// 层的顺序：核心默认 → 父主题 → 子主题 → 风格变体 → 用户全局样式。
/// </summary>
public static class StyleMerge
{
    /// <summary>合并若干层。</summary>
    /// <param name="layers">从底到顶；<see langword="null"/> 或非对象的层跳过。</param>
    /// <returns>合并结果；一层都没有为 <see langword="null"/>。</returns>
    public static JsonElement? Merge(IEnumerable<JsonElement?> layers)
    {
        ArgumentNullException.ThrowIfNull(layers);
        JsonObject? result = null;
        foreach (var layer in layers)
        {
            if (layer is not { ValueKind: JsonValueKind.Object } element)
            {
                continue;
            }

            var node = JsonObject.Create(element) ?? new JsonObject();
            result = result is null ? node : MergeObjects(result, node);
        }

        return result is null ? null : JsonSerializer.SerializeToElement(result, JsonNodeContext.Default.JsonObject);
    }

    /// <summary>取对象里的一段（<c>color.palette</c> 这种点路径）。</summary>
    /// <param name="element">对象。</param>
    /// <param name="path">点路径。</param>
    /// <returns>值；没有为 <see langword="null"/>。</returns>
    public static JsonElement? Get(JsonElement? element, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var current = element;
        foreach (var segment in path.Split('.'))
        {
            if (current is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(segment, out var next))
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    private static JsonObject MergeObjects(JsonObject target, JsonObject source)
    {
        foreach (var (name, value) in source)
        {
            // 更换引用的背景附件时，旧图的 ID 和标题不能随新 URL 继承。
            if (name == "backgroundImage" && source.Parent is JsonObject blocks && ReferenceEquals(blocks["core/quote"], source))
            {
                target[name] = value?.DeepClone();
            }
            else if (value is JsonObject sourceObject && target[name] is JsonObject targetObject)
            {
                MergeObjects(targetObject, sourceObject);
            }
            else if (value is JsonArray sourceArray && target[name] is JsonArray targetArray && HasSlugs(sourceArray) && HasSlugs(targetArray))
            {
                target[name] = MergeBySlug(targetArray, sourceArray);
            }
            else
            {
                target[name] = value?.DeepClone();
            }
        }

        return target;
    }

    private static bool HasSlugs(JsonArray array) =>
        array.Count > 0 && array.All(static item => item is JsonObject obj && obj["slug"] is JsonValue slug && slug.TryGetValue<string>(out _));

    private static JsonArray MergeBySlug(JsonArray target, JsonArray source)
    {
        var result = new List<JsonObject>(target.Count + source.Count);
        foreach (var item in target)
        {
            result.Add((JsonObject)item!.DeepClone());
        }

        foreach (var item in source)
        {
            var incoming = (JsonObject)item!;
            var slug = incoming["slug"]!.GetValue<string>();
            var index = result.FindIndex(existing => existing["slug"]!.GetValue<string>() == slug);
            if (index >= 0)
            {
                result[index] = MergeObjects(result[index], (JsonObject)incoming.DeepClone());
            }
            else
            {
                result.Add((JsonObject)incoming.DeepClone());
            }
        }

        return new JsonArray([.. result.Cast<JsonNode?>()]);
    }
}

/// <summary><see cref="JsonObject"/> 的源生成上下文。</summary>
[System.Text.Json.Serialization.JsonSerializable(typeof(JsonObject))]
internal sealed partial class JsonNodeContext : System.Text.Json.Serialization.JsonSerializerContext;
