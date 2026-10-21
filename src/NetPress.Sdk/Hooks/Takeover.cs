namespace NetPress.Hooks;

/// <summary>接管钩子处理器的返回值：是否处理了，以及处理结果。</summary>
/// <typeparam name="TResult">结果类型。</typeparam>
/// <param name="Handled">是否已处理。为 <see langword="false"/> 时交给下一个处理器或核心默认实现。</param>
/// <param name="Value">处理结果；未处理时为默认值。</param>
public readonly record struct Takeover<TResult>(bool Handled, TResult? Value);

/// <summary>构造 <see cref="Takeover{TResult}"/> 的辅助方法。</summary>
public static class Takeover
{
    /// <summary>声明「我处理了」，并给出结果。</summary>
    /// <typeparam name="TResult">结果类型。</typeparam>
    /// <param name="value">结果。</param>
    /// <returns>已处理的接管结果。</returns>
    public static Takeover<TResult> Handled<TResult>(TResult value) => new(true, value);

    /// <summary>声明「我不处理」，交给下一个处理器或核心默认实现。</summary>
    /// <typeparam name="TResult">结果类型。</typeparam>
    /// <returns>未处理的接管结果。</returns>
    public static Takeover<TResult> Unhandled<TResult>() => default;
}
