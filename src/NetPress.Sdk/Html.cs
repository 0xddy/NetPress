namespace NetPress;

/// <summary>
/// 一段可信的 HTML：由核心或插件生成、已经转义或清洗过，模板输出时不再编码。
/// 普通字符串在 <c>{{ }}</c> 里一律 HTML 编码；只有这个类型原样输出。
/// </summary>
/// <param name="Value">HTML 文本。</param>
public readonly record struct Html(string Value)
{
    /// <summary>空 HTML。</summary>
    public static Html Empty { get; } = new("");

    /// <summary>是否为空。</summary>
    public bool IsEmpty => string.IsNullOrEmpty(Value);

    /// <inheritdoc />
    public override string ToString() => Value ?? "";
}
