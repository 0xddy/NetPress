using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Routing;

/// <summary>固定链接生成时使用的扩展点。</summary>
public static class PermalinkHooks
{
    /// <summary>
    /// 选择固定链接中分类法段使用的已关联术语 ID，以分类法名为键。
    /// 无效选择回退到宿主默认术语。处理器同步执行，仅读取传入的内容快照。
    /// </summary>
    public static readonly KeyedFilterHook<long, Content> PrimaryTerm = new("permalink.primary-term");
}
