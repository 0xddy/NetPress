namespace NetPress.Routing;

/// <summary>固定链接路由器可选的精简读取能力；未声明该能力的实现继续接收完整内容。</summary>
public interface ISlugPermalinkRouter : IPermalinkRouter
{
    /// <summary>指定类型仅凭类型和 slug 即可生成与完整内容完全相同的固定链接时返回 true。</summary>
    /// <param name="type">内容类型。</param>
    /// <returns>是否无需正文、日期、作者、字段和术语等其他内容数据。</returns>
    bool CanLinkBySlug(string type);
}
