using System.Text.Json;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Transfer;

/// <summary>WordPress 内容导入的扩展。</summary>
public static class WxrHooks
{
    /// <summary>新内容保存前，将来源私有元数据转换为目标类型已声明的字段。常规保存负责字段验证。</summary>
    public static readonly AsyncFilterHook<IReadOnlyDictionary<string, JsonElement>, WxrContentFieldsContext> ContentFields = new("wxr.content-fields");
}

/// <summary>单篇新内容的导入上下文。</summary>
/// <param name="type">目标内容类型。</param>
/// <param name="metadata">来源私有元数据，保留原始键和值及重复条目。</param>
/// <param name="mapAssignedTermId">依据来源分类法和数字 ID 查找该内容已关联的本地术语。</param>
/// <param name="reportProblem">向本次导入报告添加一条局部问题。</param>
public sealed class WxrContentFieldsContext(ContentTypeDefinition type, IReadOnlyList<KeyValuePair<string, string>> metadata,
    Func<string, long, long?> mapAssignedTermId, Action<string> reportProblem)
{
    /// <summary>目标内容类型及其字段定义。</summary>
    public ContentTypeDefinition Type { get; } = type;

    /// <summary>来源私有元数据。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Metadata { get; } = metadata;

    /// <summary>仅有唯一可靠映射且术语已关联此内容时返回本地 ID。</summary>
    public Func<string, long, long?> MapAssignedTermId { get; } = mapAssignedTermId;

    /// <summary>记录该内容的一条导入问题。</summary>
    public Action<string> ReportProblem { get; } = reportProblem;
}
