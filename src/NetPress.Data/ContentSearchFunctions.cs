using Microsoft.EntityFrameworkCore;

namespace NetPress.Data;

/// <summary>内容检索的数据库文本函数。</summary>
public static class ContentSearchFunctions
{
    /// <summary>统一大小写。SQLite 使用托管 Unicode 转换，PostgreSQL 使用原生 lower。</summary>
    /// <param name="text">原始文本。</param>
    /// <returns>用于匹配的文本。</returns>
    public static string? Fold(string? text) => text?.ToLowerInvariant();

    internal static void Configure(ModelBuilder builder, string? provider) =>
        builder.HasDbFunction(typeof(ContentSearchFunctions).GetMethod(nameof(Fold))!)
            .HasName(provider == ModelConventions.SqliteProvider ? "np_search_fold" : "lower")
            .IsBuiltIn();
}
