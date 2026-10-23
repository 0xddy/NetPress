namespace NetPress.UI;

/// <summary>按钮的外观变体（规范 C1）。所有组件里同一个意思用同一个参数名 <c>Variant</c>，不用 Type / Kind / Style。</summary>
public enum NpVariant
{
    /// <summary>默认：白底描边。</summary>
    Default,

    /// <summary>主要：石墨底，一页只有一个。</summary>
    Primary,

    /// <summary>幽灵：无底无边，工具条里的次要操作。</summary>
    Ghost,

    /// <summary>危险：红底，不可恢复的操作。</summary>
    Danger,

    /// <summary>安静的危险：红字描边，行内的危险操作。</summary>
    DangerQuiet,

    /// <summary>文字：下划线链接样式。</summary>
    Text,
}

/// <summary>控件尺寸：只对应规范 F3 的四档控件高度；默认 <see cref="Md"/>。</summary>
public enum NpSize
{
    /// <summary>超小（只有图标按钮用）。</summary>
    Xs,

    /// <summary>小。</summary>
    Sm,

    /// <summary>中（默认）。</summary>
    Md,

    /// <summary>大。</summary>
    Lg,
}

/// <summary>状态色调：哪种对象状态用哪个色调只看规范 F1 的「对象状态对照」；页面不能自己挑颜色，组件不接受颜色字符串。</summary>
public enum NpTone
{
    /// <summary>中性。</summary>
    Neutral,

    /// <summary>成功 / 已发布 / 已启用。</summary>
    Success,

    /// <summary>警告 / 待审 / 观察期。</summary>
    Warning,

    /// <summary>危险 / 失败 / 已熔断。</summary>
    Danger,

    /// <summary>信息 / 定时 / 可更新。</summary>
    Info,
}

/// <summary>枚举 → 规范类名修饰的对照。</summary>
public static class NpClasses
{
    /// <summary>按钮变体的修饰类。</summary>
    /// <param name="variant">变体。</param>
    /// <returns>修饰类；默认变体为 <see langword="null"/>。</returns>
    public static string? Button(NpVariant variant) => variant switch
    {
        NpVariant.Primary => "np-btn--primary",
        NpVariant.Ghost => "np-btn--ghost",
        NpVariant.Danger => "np-btn--danger",
        NpVariant.DangerQuiet => "np-btn--danger-quiet",
        NpVariant.Text => "np-btn--link",
        _ => null,
    };

    /// <summary>尺寸修饰：<c>{block}--sm</c>、<c>{block}--lg</c>、<c>{block}--xs</c>；中号没有修饰。</summary>
    /// <param name="block">块名，如 <c>np-btn</c>。</param>
    /// <param name="size">尺寸。</param>
    /// <returns>修饰类；中号为 <see langword="null"/>。</returns>
    public static string? Size(string block, NpSize size) => size switch
    {
        NpSize.Xs => block + "--xs",
        NpSize.Sm => block + "--sm",
        NpSize.Lg => block + "--lg",
        _ => null,
    };

    /// <summary>色调修饰：<c>{block}--success</c> 等；中性没有修饰。</summary>
    /// <param name="block">块名，如 <c>np-badge</c>。</param>
    /// <param name="tone">色调。</param>
    /// <returns>修饰类；中性为 <see langword="null"/>。</returns>
    public static string? Tone(string block, NpTone tone) => tone switch
    {
        NpTone.Success => block + "--success",
        NpTone.Warning => block + "--warning",
        NpTone.Danger => block + "--danger",
        NpTone.Info => block + "--info",
        _ => null,
    };

    /// <summary>拼类名：跳过空项，用一个空格连接。</summary>
    /// <param name="classes">类名。</param>
    /// <returns>类属性值。</returns>
    public static string Join(params ReadOnlySpan<string?> classes)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var c in classes)
        {
            if (string.IsNullOrEmpty(c))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>把透传属性里的 <c>class</c> 取出来拼到组件类名后面（透传属性只用于 id、data-*、aria-* 和布局类，不能拿来改外观）。</summary>
    /// <param name="attributes">透传属性。</param>
    /// <returns>额外的类名；没有为 <see langword="null"/>。</returns>
    public static string? Extra(IReadOnlyDictionary<string, object>? attributes) =>
        attributes is not null && attributes.TryGetValue("class", out var value) ? value?.ToString() : null;
}
