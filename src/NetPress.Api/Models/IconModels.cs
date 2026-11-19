namespace NetPress.Api.Models;

/// <summary>编辑器可选择的安全图标。</summary>
public sealed class IconResponse
{
    /// <summary>完整名称。</summary>
    public string Name { get; set; } = "";
    /// <summary>本地化名称。</summary>
    public string Label { get; set; } = "";
    /// <summary>已清洗的 SVG。</summary>
    public string Content { get; set; } = "";
    /// <summary>集合标识。</summary>
    public string Collection { get; set; } = "";
}

/// <summary>编辑器的图标集合页签。</summary>
public sealed class IconCollectionResponse
{
    /// <summary>集合标识。</summary>
    public string Slug { get; set; } = "";
    /// <summary>本地化名称。</summary>
    public string Label { get; set; } = "";
    /// <summary>本地化说明。</summary>
    public string Description { get; set; } = "";
}

