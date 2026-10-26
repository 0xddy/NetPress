namespace NetPress.Admin.Endpoints;

/// <summary>导入 / 导出页用到的 REST 地址（端点在 API 子系统里）。</summary>
internal static class TransferPaths
{
    /// <summary>导出端点（GET，查询串照 WordPress export.php 的字段名）。</summary>
    public const string Export = "/api/v1/admin/export";
}
