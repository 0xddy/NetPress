namespace NetPress.Contents;

/// <summary><c>Query.Expression</c> 钩子里可用的、与数据库无关的内容行扩展（17「两层查询钩子」）。</summary>
public static class ContentRowQueryExtensions
{
    /// <summary>
    /// 按可查询字段过滤：与 <see cref="ContentQuery.WhereField"/> 同义，但作用在表达式层。只是在表达式树里留一个占位，
    /// 由内容存储按查询的内容类型翻译成索引表的子查询；字段不可查询时查询执行抛 <see cref="ContentException"/>。
    /// </summary>
    /// <param name="source">内容行。</param>
    /// <param name="field">字段名。</param>
    /// <param name="op">比较符。</param>
    /// <param name="value">比较值：字符串、数字、布尔、时间或整数。</param>
    /// <returns>追加了条件的内容行。</returns>
    public static IQueryable<IContentRow> WhereField(this IQueryable<IContentRow> source, string field, FieldOp op, object value)
    {
        ArgumentNullException.ThrowIfNull(source);
        var filter = FieldFilter.Of(field, op, value);
        var name = filter.Field;
        var text = filter.Value;
        return source.Where(r => ContentFieldMatch.Matches(r, name, op, text));
    }
}

/// <summary>字段匹配的占位：只在内容查询的表达式树里出现，由内容存储翻译成索引表的子查询；在内存里直接调用会抛异常。</summary>
public static class ContentFieldMatch
{
    /// <summary>占位：内容 <paramref name="row"/> 的字段 <paramref name="field"/> 的索引值是否满足 <paramref name="op"/> <paramref name="value"/>。</summary>
    /// <param name="row">内容行。</param>
    /// <param name="field">字段名。</param>
    /// <param name="op">比较符。</param>
    /// <param name="value">比较值（<see cref="FieldFilter.Value"/> 的文本形式）。</param>
    /// <returns>不会返回：总是抛异常。</returns>
    /// <exception cref="NotSupportedException">总是。</exception>
    public static bool Matches(IContentRow row, string field, FieldOp op, string value)
    {
        _ = row;
        _ = field;
        _ = op;
        _ = value;
        throw new NotSupportedException("ContentFieldMatch.Matches 只能出现在内容查询的表达式里，由内容存储翻译成 SQL");
    }
}
