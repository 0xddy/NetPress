namespace NetPress.Themes;

/// <summary>当前主题下分隔符对话框的样式值与设置行版本。版本用于防止覆盖另一位编辑者的修改。</summary>
public sealed class SeparatorStyleState
{
    /// <summary>活动主题 ID。</summary>
    public string Theme { get; set; } = "";

    /// <summary>当前设置行版本；尚未创建时为 -1。</summary>
    public int Version { get; set; }

    /// <summary>作者在对话框中看到的有效值。</summary>
    public IReadOnlyDictionary<string, string> Values { get; set; } = new Dictionary<string, string>();

    /// <summary>主题和变体的默认值；删除用户层的外边距后回到这些值。</summary>
    public IReadOnlyDictionary<string, string> Inherited { get; set; } = new Dictionary<string, string>();
}

/// <summary>读取和按版本更新当前主题的分隔符默认样式。</summary>
public interface ISeparatorGlobalStyles
{
    /// <summary>读取当前主题的合并样式。</summary>
    Task<SeparatorStyleState> GetAsync(CancellationToken cancellationToken);

    /// <summary>将已经校验的样式写入指定主题；主题或设置版本已变化时返回空引用。</summary>
    Task<SeparatorStyleState?> ApplyAsync(string theme, int version, IReadOnlyDictionary<string, string> changes, CancellationToken cancellationToken);
}
