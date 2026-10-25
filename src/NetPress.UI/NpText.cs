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
        ["ok"] = "确定",
        ["cancel"] = "取消",
        ["close"] = "关闭",
        ["loading"] = "正在加载…",
        ["saving"] = "正在保存…",
        ["search"] = "搜索",
        ["clear"] = "清除",
        ["remove"] = "移除 {0}",
        ["select"] = "请选择",
        ["noMatch"] = "没有匹配的结果",
        ["empty"] = "还没有内容",
        ["retry"] = "重试",
        ["previous"] = "上一页",
        ["next"] = "下一页",
        ["pageOf"] = "第 {0} 页 / 共 {1} 页",
        ["pageBefore"] = "第",
        ["pageAfter"] = "页，共 {0} 页",
        ["currentPage"] = "当前页",
        ["firstPage"] = "首页",
        ["lastPage"] = "尾页",
        ["items"] = "{0} 项",
        ["viewCount"] = "（{0}）",
        ["skipToContent"] = "跳至主内容",
        ["postboxUp"] = "上移：{0}框",
        ["postboxDown"] = "下移：{0}框",
        ["postboxToggle"] = "显示或隐藏面板：{0}",
        ["total"] = "共 {0} 条",
        ["perPage"] = "每页",
        ["selectAll"] = "全选本页",
        ["selected"] = "已选 {0} 项",
        ["showPassword"] = "显示密码",
        ["hidePassword"] = "隐藏密码",
        ["required"] = "必填",
        ["copy"] = "复制",
        ["copied"] = "已复制",
        ["openMenu"] = "打开菜单",
        ["collapseMenu"] = "收起菜单",
        ["expandMenu"] = "展开菜单",
        ["dismiss"] = "关闭这条提示",
        ["more"] = "更多",
        ["today"] = "今天",
        ["now"] = "现在",
        ["unread"] = "{0} 条未读",
        ["commandPalette"] = "搜索内容，或输入命令…",
        ["reconnecting"] = "连接已断开，正在重连…",
        ["offline"] = "网络已断开。改动保留在本页，恢复后再保存。",
        ["reload"] = "刷新页面",
        ["leaveConfirm"] = "有未保存的改动，确定离开？",
        ["save"] = "保存",
        ["discard"] = "放弃改动",
        ["unsaved"] = "有未保存的改动",
        ["lastSaved"] = "上次保存 {0}",
        ["errorSummary"] = "有 {0} 处需要修改",
        ["increaseBy"] = "加 {0}",
        ["decreaseBy"] = "减 {0}",
        ["mediaSelect"] = "选择",
        ["mediaReplace"] = "更换",
        ["mediaRemove"] = "移除",
    };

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
