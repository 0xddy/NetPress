namespace NetPress.Search;

/// <summary>解析后的单个查询词项。</summary>
/// <param name="Text">去除引号与前缀符号后的词项文本。</param>
/// <param name="IsPhrase">是否为双引号包裹的短语。</param>
/// <param name="IsExcluded">是否带负号排除前缀。</param>
public sealed record SearchQueryTerm(string Text, bool IsPhrase = false, bool IsExcluded = false);

/// <summary>解析后的完整搜索查询。</summary>
/// <param name="Terms">按出现顺序排列的词项集合。</param>
public sealed record SearchParsedQuery(IReadOnlyList<SearchQueryTerm> Terms)
{
    /// <summary>空查询。</summary>
    public static SearchParsedQuery Empty { get; } = new([]);

    /// <summary>正向检索词项。</summary>
    public IEnumerable<SearchQueryTerm> Positive => Terms.Where(static t => !t.IsExcluded);

    /// <summary>排除词项。</summary>
    public IEnumerable<SearchQueryTerm> Excluded => Terms.Where(static t => t.IsExcluded);
}

/// <summary>分词用途模式。</summary>
public enum SearchTokenizeMode
{
    /// <summary>写入倒排索引时的文本切分。</summary>
    Index,

    /// <summary>执行检索查询时的词项切分。</summary>
    Query,
}

/// <summary>多语种分词上下文：向分词器传递区域性、字段名与模式信息。</summary>
/// <param name="Locale">内容或查询区域性（如 <c>zh-CN</c>、<c>en-US</c>），未知时为 <see langword="null"/>。</param>
/// <param name="Field">当前正在分析的字段名（如 <c>title</c>、<c>body</c>、<c>terms</c>），未知时为 <see langword="null"/>。</param>
/// <param name="Mode">分词模式（索引或查询）。</param>
public sealed record SearchTokenizeContext(string? Locale = null, string? Field = null, SearchTokenizeMode Mode = SearchTokenizeMode.Index);

/// <summary>
/// 可替换的多语种搜索分词器契约。
/// 插件可在清单声明 <c>"replaces": ["NetPress.Search.ISearchTokenizer"]</c> 以接入词典分词、拼音分词等自定义分词器。
/// </summary>
public interface ISearchTokenizer
{
    /// <summary>分词器与词典版本标识（升级词典或算法后变更此值可通知宿主评估索引重建）。</summary>
    string Version => "1";

    /// <summary>将原始文本切分为用于建立倒排索引的有序词元序列。</summary>
    /// <param name="text">原始文本。</param>
    /// <returns>规范化后的有序词元列表。</returns>
    IReadOnlyList<string> TokenizeForIndex(string? text);

    /// <summary>将单个查询词或短语切分为用于匹配的规范化词元序列。</summary>
    /// <param name="text">查询词项文本。</param>
    /// <returns>规范化后的有序词元列表。</returns>
    IReadOnlyList<string> TokenizeForQuery(string? text);

    /// <summary>携带语言与字段上下文切分文本；默认委托至 <see cref="TokenizeForIndex"/> 或 <see cref="TokenizeForQuery"/>。</summary>
    /// <param name="text">待切分文本。</param>
    /// <param name="context">分词上下文。</param>
    /// <returns>规范化后的有序词元列表。</returns>
    IReadOnlyList<string> Tokenize(string? text, SearchTokenizeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Mode == SearchTokenizeMode.Query ? TokenizeForQuery(text) : TokenizeForIndex(text);
    }

    /// <summary>将原始用户输入解析为短语、正向词与排除词结构。</summary>
    /// <param name="query">用户原始检索串。</param>
    /// <returns>解析结果。</returns>
    SearchParsedQuery ParseQuery(string? query);
}
