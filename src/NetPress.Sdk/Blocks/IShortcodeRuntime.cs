namespace NetPress.Blocks;

/// <summary>简码处理器；内容尚未递归执行，处理器返回可信 HTML，并经上下文登记缓存依赖和渲染资源。</summary>
/// <param name="tag">实际匹配的标签。</param>
/// <param name="attributes">小写的具名属性。</param>
/// <param name="arguments">按原顺序保存的位置参数。</param>
/// <param name="content">包裹内容；自闭合或没有结束标签时为空。需要嵌套执行时显式调用运行时。</param>
/// <param name="context">当前文章上下文与同一渲染管线。</param>
/// <returns>处理器输出。</returns>
public delegate ValueTask<Html> ShortcodeHandler(string tag, IReadOnlyDictionary<string, string> attributes, IReadOnlyList<string> arguments, string? content, BlockRenderContext context);

/// <summary>简码的不可变登记信息。</summary>
/// <param name="tag">标签。</param>
/// <param name="handler">处理器。</param>
/// <param name="pluginId">登记者；由注册表写入。</param>
public sealed class ShortcodeDefinition(string tag, ShortcodeHandler handler, string pluginId)
{
    /// <summary>标签，区分大小写。</summary>
    public string Tag { get; } = tag;
    /// <summary>异步处理器。</summary>
    public ShortcodeHandler Handler { get; } = handler;
    /// <summary>登记插件。</summary>
    public string PluginId { get; } = pluginId;
}

/// <summary>每个 Shell 的简码注册表；构建期登记，冻结后只读。替换时先显式移除旧登记。</summary>
public interface IShortcodeRegistry : IRegistry
{
    /// <summary>按登记顺序排列的标签。</summary>
    IReadOnlyList<ShortcodeDefinition> All { get; }
    /// <summary>查找标签。</summary>
    /// <param name="tag">标签。</param>
    /// <returns>登记信息或空。</returns>
    ShortcodeDefinition? Find(string tag);
    /// <summary>登记处理器；重复标签抛异常。</summary>
    /// <param name="tag">标签。</param>
    /// <param name="handler">处理器。</param>
    void Add(string tag, ShortcodeHandler handler);
    /// <summary>显式移除。</summary>
    /// <param name="tag">标签。</param>
    /// <returns>是否移除了已有登记。</returns>
    bool Remove(string tag);
}

/// <summary>对已经清洗过的内容执行已登记简码；未知标签保留，处理结果不在同一轮自动再次执行。</summary>
public interface IShortcodeRuntime
{
    /// <summary>执行一轮简码，沿用传入的文章上下文；嵌套调用有深度限制。</summary>
    /// <param name="html">已清洗的 HTML 或简码文本。</param>
    /// <param name="context">同一渲染上下文。</param>
    /// <returns>执行结果。</returns>
    ValueTask<Html> RenderAsync(string html, BlockRenderContext context);
}
