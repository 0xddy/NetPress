namespace NetPress.Hooks;

/// <summary>
/// 可否决的事件参数。「保存之前」这类钩子的处理器调用 <see cref="Veto"/> 即中止操作，
/// 消息返回给编辑器或 API。否决不是异常，是正常流程。
/// </summary>
public abstract record VetoableArgs
{
    private List<string>? _reasons;

    /// <summary>是否已被否决。</summary>
    public bool IsVetoed => _reasons is { Count: > 0 };

    /// <summary>全部否决理由，按否决顺序。</summary>
    public IReadOnlyList<string> VetoReasons => _reasons ?? (IReadOnlyList<string>)[];

    /// <summary>否决本次操作。</summary>
    /// <param name="reason">给用户看的理由。</param>
    public void Veto(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        (_reasons ??= []).Add(reason);
    }
}
