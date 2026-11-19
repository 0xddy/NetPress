using NetPress.Blocks;

namespace NetPress.Themes;

/// <summary>页面模板的区块和选填的作者信息。</summary>
/// <param name="Body">整页区块树。</param>
public sealed record VisualTemplateDocument(BlockTree Body)
{
    /// <summary>主题选择的文档框架。</summary>
    public string? Frame { get; init; }

    /// <summary>自定义模板名称。</summary>
    public string? Title { get; init; }

    /// <summary>作者为此模板提供的纯文本说明。</summary>
    public string? Description { get; init; }

    /// <summary>首次保存此模板覆盖的账号；旧记录可能没有作者。</summary>
    public long? AuthorId { get; init; }

    /// <summary>可手动分配到的内容类型。空表示走请求模板层级。</summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = [];
}

/// <summary>读取当前主题可在画布中编辑的模板结构。</summary>
public interface IVisualTemplateSource
{
    /// <summary>读取已发布的区块模板，或按当前主题选项提取主题自带的区块结构。</summary>
    /// <param name="path">模板相对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>画布文档；非区块模板为 <see langword="null"/>。</returns>
    Task<VisualTemplateDocument?> ReadAsync(string path, CancellationToken cancellationToken = default);
}
