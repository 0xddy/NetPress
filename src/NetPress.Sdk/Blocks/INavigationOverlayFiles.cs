namespace NetPress.Blocks;

/// <summary>主题 parts 目录提供的导航覆盖层文件，通过与 WXR 相同的解析器得到区块树。</summary>
public interface INavigationOverlayFiles
{
    /// <summary>列出主题及其父主题声明为 navigation-overlay 的模板，返回别名和显示标题。</summary>
    Task<IReadOnlyDictionary<string, string>> ListAsync(string theme, CancellationToken cancellationToken = default);

    /// <summary>读取活动主题链内指定模板的作者原文；不存在时为空。</summary>
    Task<BlockTree?> ReadAsync(string theme, string slug, CancellationToken cancellationToken = default);
}

/// <summary>读取 WordPress 带区块注释的模板正文。</summary>
public interface IWordPressBlockReader
{
    /// <summary>解析正文中的区块与作者属性。</summary>
    BlockTree Read(string markup);
}
