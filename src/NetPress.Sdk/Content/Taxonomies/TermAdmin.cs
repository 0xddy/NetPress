using System.Text.Json;

namespace NetPress.Contents.Taxonomies;

/// <summary>已有术语的后台表单面板。使用宿主生成的字段和正常的术语保存入口。</summary>
/// <param name="PluginId">登记面板的插件 ID。</param>
/// <param name="Id">同一插件内唯一的面板 ID。</param>
/// <param name="Title">由插件翻译目录本地化的标题。</param>
/// <param name="Fields">面板使用的已声明字段。宿主仅交付当前用户可编辑的字段。</param>
public sealed record TermAdminPanel(string PluginId, string Id, string Title, IReadOnlyList<string> Fields)
{
    /// <summary>可选的插件模块地址。模块在字段组旁挂载，失败时原生字段和提交操作仍可使用。</summary>
    public string? Module { get; init; }

    /// <summary>可选的插件样式资源路径。</summary>
    public string? Style { get; init; }

    /// <summary>传给模块的配置。数据会写入页面，应由插件按当前用户权限筛选。</summary>
    public JsonElement? Data { get; init; }
}

/// <summary>后台术语列表当前页的数据，供计算列一次读取。</summary>
/// <param name="Taxonomy">列表的分类法。</param>
/// <param name="Terms">按当前查询得到的一页术语。</param>
public sealed record TermAdminList(TaxonomyDefinition Taxonomy, IReadOnlyList<Term> Terms);

/// <summary>术语列表的计算列，可在屏幕选项隐藏。单元格按纯文字呈现。</summary>
/// <param name="PluginId">登记计算列的插件 ID。</param>
/// <param name="Id">同一插件内唯一的列 ID。</param>
/// <param name="Label">由插件翻译目录本地化的列标题。</param>
/// <param name="Values">术语 ID 到单元格文字的映射。可省略无值的术语。</param>
public sealed record TermAdminColumn(string PluginId, string Id, string Label, IReadOnlyDictionary<long, string> Values);
