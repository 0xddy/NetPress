namespace NetPress.Hooks;

/// <summary>
/// 钩子键的基类。钩子是有类型的静态对象：名字拼不错，参数类型由编译器检查。
/// 字符串名只用于诊断、日志、钩子目录、Webhook 和进程外桥接。
/// </summary>
public abstract class HookKey
{
    private protected HookKey(string name, HookKey? parent, string? key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        Parent = parent;
        Key = key;
    }

    /// <summary>字符串名，按领域用点分隔，如 <c>content.saved</c>。</summary>
    public string Name { get; }

    /// <summary>带键槽位所属的整体钩子；整体钩子本身为 <see langword="null"/>。</summary>
    public HookKey? Parent { get; }

    /// <summary>带键槽位的键（如内容类型 <c>post</c>）；整体钩子为 <see langword="null"/>。</summary>
    public string? Key { get; }

    /// <summary>是否带键槽位。</summary>
    public bool IsKeyed => Key is not null;

    /// <inheritdoc />
    public override string ToString() => Key is null ? Name : $"{Name}[{Key}]";
}
