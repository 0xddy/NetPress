using System.Text.Json;

namespace NetPress.Blocks;

/// <summary>正文里的原版查询分页身份，供渲染和 WXR 公开正文共用。</summary>
internal static class WordPressQueryPagination
{
    internal static bool UsesWordPressPagination(Block block)
    {
        if (block.Attrs is not { ValueKind: JsonValueKind.Object } attrs ||
            !attrs.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object ||
            !query.TryGetProperty("inherit", out var inherit) ||
            inherit.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        // 旧版 WXR 投影代表本站独立查询。新版显式保留原版分组，允许原版再次编辑 query。
        return !attrs.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object ||
            !metadata.TryGetProperty("netpressQuery", out var projection) || projection.ValueKind != JsonValueKind.Object ||
            projection.TryGetProperty("wordpressPagination", out var flag) && flag.ValueKind == JsonValueKind.True;
    }

    internal static int? SavedId(Block block) => block.GetInt32("queryId", -1) is >= 0 and var id ? id : null;
}
