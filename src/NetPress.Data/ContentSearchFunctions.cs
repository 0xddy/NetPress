using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace NetPress.Data;

/// <summary>内容检索与跨库 JSON 判断的数据库函数。</summary>
public static class ContentSearchFunctions
{
    /// <summary>统一大小写。SQLite 使用托管 Unicode 转换，PostgreSQL 与 MySQL 使用原生 lower。</summary>
    /// <param name="text">原始文本。</param>
    /// <returns>用于匹配的文本。</returns>
    public static string? Fold(string? text) => text?.ToLowerInvariant();

    /// <summary>返回 JSON 容器的元素个数；供 MySQL 在原生 JSON 列上判断非空对象或数组。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <returns>元素或成员数量。</returns>
    public static int JsonLength(string? json) => CountJsonElements(json, null);

    /// <summary>返回 JSON 指定路径的元素个数；供 MySQL 判断如 <c>$.blocks</c> 非空。</summary>
    /// <param name="json">JSON 文本。</param>
    /// <param name="path">JSON 路径（如 <c>$.blocks</c>）。</param>
    /// <returns>元素数量。</returns>
    public static int JsonLengthAt(string? json, string path) => CountJsonElements(json, path);

    private static int CountJsonElements(string? json, string? path)
    {
        if (string.IsNullOrWhiteSpace(json))
            return 0;
        using var document = JsonDocument.Parse(json);
        var target = document.RootElement;
        if (path == "$.blocks" && target.ValueKind == JsonValueKind.Object && target.TryGetProperty("blocks", out var blocks))
            target = blocks;
        return target.ValueKind switch
        {
            JsonValueKind.Object => target.GetPropertyCount(),
            JsonValueKind.Array => target.GetArrayLength(),
            _ => 1,
        };
    }

    internal static void Configure(ModelBuilder builder, string? provider)
    {
        builder.HasDbFunction(typeof(ContentSearchFunctions).GetMethod(nameof(Fold))!)
            .HasName(provider == ModelConventions.SqliteProvider ? "np_search_fold" : "lower")
            .IsBuiltIn();
        if (provider == ModelConventions.MySqlProvider)
        {
            builder.HasDbFunction(typeof(ContentSearchFunctions).GetMethod(nameof(JsonLength))!)
                .HasName("JSON_LENGTH")
                .IsBuiltIn();
            builder.HasDbFunction(typeof(ContentSearchFunctions).GetMethod(nameof(JsonLengthAt))!)
                .HasName("JSON_LENGTH")
                .IsBuiltIn();
        }
    }
}
