using Microsoft.Extensions.Localization;

namespace NetPress.UI;

/// <summary>
/// 组件内置文案的出口：缺省是中文；宿主注册了 <see cref="IStringLocalizer{T}"/>（类型参数 <see cref="NpText"/>）就走翻译。
/// 组件里不出现写死的中文，全部经 <see cref="Get"/> 取。
/// </summary>
public sealed class NpText
{
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.Ordinal)
    {
        ["ok"] = Mark("确定"),
        ["cancel"] = Mark("取消"),
        ["close"] = Mark("关闭"),
        ["loading"] = Mark("正在加载…"),
        ["saving"] = Mark("正在保存…"),
        ["search"] = Mark("搜索"),
        ["clear"] = Mark("清除"),
        ["remove"] = Mark("移除 {0}"),
        ["select"] = Mark("请选择"),
        ["noMatch"] = Mark("没有匹配的结果"),
        ["empty"] = Mark("还没有内容"),
        ["retry"] = Mark("重试"),
        ["previous"] = Mark("上一页"),
        ["next"] = Mark("下一页"),
        ["pageOf"] = Mark("第 {0} 页 / 共 {1} 页"),
        ["pageBefore"] = Mark("第"),
        ["pageAfter"] = Mark("页，共 {0} 页"),
        ["currentPage"] = Mark("当前页"),
        ["firstPage"] = Mark("首页"),
        ["lastPage"] = Mark("尾页"),
        ["items"] = Mark("{0} 项"),
        ["viewCount"] = Mark("（{0}）"),
        ["skipToContent"] = Mark("跳至主内容"),
        ["postboxUp"] = Mark("上移：{0}框"),
        ["postboxDown"] = Mark("下移：{0}框"),
        ["postboxToggle"] = Mark("显示或隐藏面板：{0}"),
        ["total"] = Mark("共 {0} 条"),
        ["perPage"] = Mark("每页"),
        ["selectAll"] = Mark("全选本页"),
        ["selected"] = Mark("已选 {0} 项"),
        ["showPassword"] = Mark("显示密码"),
        ["hidePassword"] = Mark("隐藏密码"),
        ["required"] = Mark("必填"),
        ["copy"] = Mark("复制"),
        ["copied"] = Mark("已复制"),
        ["openMenu"] = Mark("打开菜单"),
        ["collapseMenu"] = Mark("收起菜单"),
        ["expandMenu"] = Mark("展开菜单"),
        ["dismiss"] = Mark("关闭这条提示"),
        ["more"] = Mark("更多"),
        ["today"] = Mark("今天"),
        ["now"] = Mark("现在"),
        ["unread"] = Mark("{0} 条未读"),
        ["commandPalette"] = Mark("搜索内容，或输入命令…"),
        ["reconnecting"] = Mark("连接已断开，正在重连…"),
        ["offline"] = Mark("网络已断开。改动保留在本页，恢复后再保存。"),
        ["reload"] = Mark("刷新页面"),
        ["leaveConfirm"] = Mark("有未保存的改动，确定离开？"),
        ["save"] = Mark("保存"),
        ["discard"] = Mark("放弃改动"),
        ["unsaved"] = Mark("有未保存的改动"),
        ["lastSaved"] = Mark("上次保存 {0}"),
        ["errorSummary"] = Mark("有 {0} 处需要修改"),
        ["increaseBy"] = Mark("加 {0}"),
        ["decreaseBy"] = Mark("减 {0}"),
        ["mediaSelect"] = Mark("选择"),
        ["mediaReplace"] = Mark("更换"),
        ["mediaRemove"] = Mark("移除"),
        ["crumbs"] = Mark("位置"),
        ["screenOptions"] = Mark("显示选项"),
        ["mainMenu"] = Mark("主菜单"),
    };

    /// <summary>把原文标成「要翻译」但此刻不翻译、原样返回：组件库不引用 SDK，提取工具靠这个名字找到原文。</summary>
    /// <param name="text">原文。</param>
    /// <returns>原文本身。</returns>
    private static string Mark(string text) => text;

    private readonly IStringLocalizer<NpText>? _localizer;

    /// <summary>创建；没有本地化器时用缺省中文。</summary>
    /// <param name="localizer">本地化器。</param>
    public NpText(IStringLocalizer<NpText>? localizer = null)
    {
        _localizer = localizer;
    }

    /// <summary>缺省（中文）文案，静态上下文里用。</summary>
    public static NpText Default { get; } = new();

    /// <summary>取一条文案。</summary>
    /// <param name="key">键。</param>
    /// <param name="arguments">格式化参数。</param>
    /// <returns>文案；没有这个键时返回键本身。</returns>
    public string Get(string key, params object[] arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (_localizer is not null)
        {
            var localized = _localizer[key, arguments];
            if (!localized.ResourceNotFound)
            {
                return localized.Value;
            }
        }

        var text = Defaults.TryGetValue(key, out var value) ? value : key;
        return arguments.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.CurrentCulture, text, arguments);
    }

    /// <summary>取一条文案（索引器写法）。</summary>
    /// <param name="key">键。</param>
    /// <returns>文案。</returns>
    public string this[string key] => Get(key);
}
