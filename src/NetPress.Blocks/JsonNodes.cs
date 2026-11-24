using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Blocks;

/// <summary>区块内部 JsonNode 与 JsonElement 转换辅助。</summary>
internal static class JsonNodes
{
    /// <summary>将 <see cref="JsonNode"/> 直接转为独立的 <see cref="JsonElement"/>。</summary>
    internal static JsonElement ToElement(JsonNode node) =>
        JsonSerializer.SerializeToElement(node, BlockRenderer.JsonOptions);
}
