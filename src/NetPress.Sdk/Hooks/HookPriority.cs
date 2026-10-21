namespace NetPress.Hooks;

/// <summary>处理器优先级。数字越小越早执行，与 WordPress 习惯一致。</summary>
public static class HookPriority
{
    /// <summary>默认优先级 10。</summary>
    public const int Default = 10;

    /// <summary>较早执行（5）。</summary>
    public const int Early = 5;

    /// <summary>较晚执行（20）。</summary>
    public const int Late = 20;
}
