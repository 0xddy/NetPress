using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;

namespace NetPress.Admin.Services;

/// <summary>
/// 列表页的地址状态（35 G2）：全部筛选、排序、分页都在查询串里，静态页靠链接与 GET 表单改它。
/// 读：<see cref="Parse"/>；写：<see cref="With"/> 改一个参数生成新地址（翻页、切标签、加减筛选芯片）。
/// </summary>
public sealed class ListQuery
{
    private readonly Dictionary<string, StringValues> _values;

    private ListQuery(string path, Dictionary<string, StringValues> values, int? defaultPageSize = null)
    {
        Path = path;
        _values = values;
        DefaultPageSize = defaultPageSize;
    }

    /// <summary>地址里没写 pageSize 时的每页条数（「显示选项」里存的）；没有为 <see langword="null"/>（20）。</summary>
    public int? DefaultPageSize { get; }

    /// <summary>路径（不含查询串）。</summary>
    public string Path { get; }

    /// <summary>页码（从 1 起）。</summary>
    public int Page => Number("page") is { } page && page > 0 ? page : 1;

    /// <summary>每页条数：地址里的 pageSize，没有就用「显示选项」的设置，再没有是 20；限 1–200。</summary>
    public int PageSize => Math.Clamp(Number("pageSize") ?? DefaultPageSize ?? 20, 1, AdminScreenOptions.MaxPerPage);

    /// <summary>带上「显示选项」里存的每页条数（不进地址，生成的链接里不会出现）。</summary>
    /// <param name="pageSize">每页条数。</param>
    /// <returns>新的查询状态。</returns>
    public ListQuery WithDefaultPageSize(int? pageSize) => new(Path, _values, pageSize);

    /// <summary>搜索词。</summary>
    public string? Search => Text("q");

    /// <summary>状态标签页：空为「全部」。</summary>
    public string? Status => Text("status");

    /// <summary>排序键：<c>published</c>（缺省）、<c>updated</c>、<c>title</c>、<c>field:{名}</c>；前面带 <c>-</c> 为倒序。</summary>
    public string? Order => Text("order");

    /// <summary>作者 ID。</summary>
    public long? Author => long.TryParse(Text("author"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>选中的开关式筛选 ID。</summary>
    public IReadOnlyList<string> Filters => _values.TryGetValue("filter", out var values) ? [.. values.Where(static v => !string.IsNullOrWhiteSpace(v))!] : [];

    /// <summary>某个分类法选中的术语 slug（查询串 <c>term.{分类法}</c>）。</summary>
    /// <param name="taxonomy">分类法名。</param>
    /// <returns>slug；没选为 <see langword="null"/>。</returns>
    public string? Term(string taxonomy) => Text("term." + taxonomy);

    /// <summary>读一个参数的文字；空白当没有。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>值。</returns>
    public string? Text(string key) => _values.TryGetValue(key, out var values) && values.Count > 0 && !string.IsNullOrWhiteSpace(values[^1]) ? values[^1]!.Trim() : null;

    internal IReadOnlyList<string> Values(string key) => _values.TryGetValue(key, out var values)
        ? [.. values.OfType<string>().Where(static value => !string.IsNullOrWhiteSpace(value))]
        : [];

    internal int RawCount(string key) => _values.TryGetValue(key, out var values) ? values.Count : 0;

    internal IEnumerable<string> Keys => _values.Keys;

    /// <summary>读一个整数参数。</summary>
    /// <param name="key">参数名。</param>
    /// <returns>值；不是整数为 <see langword="null"/>。</returns>
    public int? Number(string key) => int.TryParse(Text(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>从「路径?查询串」解析。</summary>
    /// <param name="pathAndQuery">当前地址的路径与查询串。</param>
    /// <returns>查询状态。</returns>
    public static ListQuery Parse(string pathAndQuery)
    {
        ArgumentNullException.ThrowIfNull(pathAndQuery);
        var i = pathAndQuery.IndexOf('?', StringComparison.Ordinal);
        var path = i < 0 ? pathAndQuery : pathAndQuery[..i];
        var query = i < 0 ? "" : pathAndQuery[i..];
        return new ListQuery(path, new Dictionary<string, StringValues>(QueryHelpers.ParseQuery(query), StringComparer.Ordinal));
    }

    /// <summary>当前地址（路径 + 查询串）。</summary>
    /// <returns>地址。</returns>
    public override string ToString() => Build(Path, _values);

    /// <summary>改一个参数生成新地址：值为 <see langword="null"/> 就去掉；改筛选条件时页码回到第一页（<paramref name="resetPage"/>）。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="value">新值。</param>
    /// <param name="resetPage">是否回到第一页。</param>
    /// <returns>新地址。</returns>
    public string With(string key, string? value, bool resetPage = true)
    {
        var copy = new Dictionary<string, StringValues>(_values, StringComparer.Ordinal);
        if (value is null)
        {
            copy.Remove(key);
        }
        else
        {
            copy[key] = value;
        }

        if (resetPage && key != "page")
        {
            copy.Remove("page");
        }

        return Build(Path, copy);
    }

    /// <summary>去掉一组参数（清除全部筛选）。</summary>
    /// <param name="keys">参数名。</param>
    /// <returns>新地址。</returns>
    public string Without(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var copy = new Dictionary<string, StringValues>(_values, StringComparer.Ordinal);
        foreach (var key in keys)
        {
            copy.Remove(key);
        }

        copy.Remove("page");
        return Build(Path, copy);
    }

    /// <summary>仅去掉某个多值参数中的指定值。</summary>
    /// <param name="key">参数名。</param>
    /// <param name="value">要移除的值。</param>
    /// <returns>新地址。</returns>
    public string WithoutValue(string key, string value) => WithoutValues([], [(key, value)]);

    /// <summary>去掉指定整键以及指定多值参数中的特定值。</summary>
    /// <param name="keys">要整体移除的参数名。</param>
    /// <param name="values">要逐值移除的参数名与值。</param>
    /// <returns>新地址。</returns>
    public string WithoutValues(IEnumerable<string> keys, IEnumerable<(string Key, string Value)> values)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(values);
        var copy = new Dictionary<string, StringValues>(_values, StringComparer.Ordinal);
        foreach (var key in keys)
        {
            copy.Remove(key);
        }

        foreach (var (key, value) in values)
        {
            if (!copy.TryGetValue(key, out var existing))
            {
                continue;
            }

            var remaining = existing.Where(v => !string.Equals(v, value, StringComparison.Ordinal)).ToArray();
            if (remaining.Length == 0)
            {
                copy.Remove(key);
            }
            else
            {
                copy[key] = remaining;
            }
        }

        copy.Remove("page");
        return Build(Path, copy);
    }

    /// <summary>除了翻页与每页条数之外的全部参数（GET 表单要原样带上的隐藏字段）。</summary>
    public IEnumerable<KeyValuePair<string, string>> Hidden()
    {
        foreach (var (key, values) in _values)
        {
            if (key is "page" or "pageSize" or "q")
            {
                continue;
            }

            foreach (var value in values)
            {
                if (value is not null)
                {
                    yield return new KeyValuePair<string, string>(key, value);
                }
            }
        }
    }

    private static string Build(string path, Dictionary<string, StringValues> values)
    {
        var builder = new System.Text.StringBuilder(path);
        var first = true;
        foreach (var (key, list) in values.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (var value in list)
            {
                if (string.IsNullOrEmpty(value))
                {
                    continue;
                }

                builder.Append(first ? '?' : '&').Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value));
                first = false;
            }
        }

        return builder.ToString();
    }
}
