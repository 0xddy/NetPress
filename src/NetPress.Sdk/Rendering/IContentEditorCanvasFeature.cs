namespace NetPress.Rendering;

/// <summary>经过逐条编辑授权的页面目录画布。</summary>
public interface IContentEditorCanvasFeature
{
    /// <summary>在画布中编辑的内容 ID。</summary>
    long ContentId { get; }

    /// <summary>只渲染标题和正文区块。</summary>
    bool ContentOnly { get; }
}
