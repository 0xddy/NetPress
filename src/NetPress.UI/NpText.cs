using Microsoft.Extensions.Localization;

namespace NetPress.UI;

/// <summary>
/// 组件内置文案的出口：缺省是中文；宿主注册了 <see cref="IStringLocalizer{T}"/>（类型参数 <see cref="NpText"/>）就走翻译。
/// 组件里不出现写死的中文，全部经 <see cref="Get"/> 取。
/// </summary>
public sealed class NpText
{
    private static readonly Dictionary<string, string> ResourceKeys = new(StringComparer.Ordinal)
    {
        ["ok"] = Mark("Common.Confirm"),
        ["cancel"] = Mark("Common.Cancel"),
        ["close"] = Mark("Common.Close"),
        ["loading"] = Mark("Linkoptions.Loading"),
        ["saving"] = Mark("PublishButton.Saving"),
        ["search"] = Mark("Common.Search"),
        ["clear"] = Mark("RefControl.Clear"),
        ["remove"] = Mark("Taxonomies.Remove"),
        ["select"] = Mark("NpText.PleaseSelect"),
        ["noMatch"] = Mark("NpText.NoMatchingResults"),
        ["empty"] = Mark("NpText.NoContentYet"),
        ["retry"] = Mark("Preview.Retry"),
        ["previous"] = Mark("Querypagination.PreviousPage"),
        ["next"] = Mark("Querypagination.NextPage"),
        ["pageOf"] = Mark("NpText.PageOf"),
        ["pageBefore"] = Mark("NpText.Page"),
        ["pageAfter"] = Mark("NpText.Of"),
        ["currentPage"] = Mark("NpText.CurrentPage"),
        ["firstPage"] = Mark("NpText.Home"),
        ["lastPage"] = Mark("NpText.LastPage"),
        ["items"] = Mark("PatternsPanel.Items"),
        ["viewCount"] = Mark("Comments.Label"),
        ["skipToContent"] = Mark("NpText.SkipToMainContent"),
        ["postboxUp"] = Mark("NpText.MoveUpBox"),
        ["postboxDown"] = Mark("NpText.MoveDownBox"),
        ["postboxToggle"] = Mark("NpText.ShowOrHidePanel"),
        ["total"] = Mark("NpText.ItemsInTotal"),
        ["perPage"] = Mark("NpText.PerPage"),
        ["selectAll"] = Mark("NpText.SelectAllOnThisPage"),
        ["selected"] = Mark("NpText.Selected"),
        ["showPassword"] = Mark("Passwordfield.ShowPassword"),
        ["hidePassword"] = Mark("Passwordfield.HidePassword"),
        ["required"] = Mark("NpText.Required"),
        ["copy"] = Mark("PublishPanel.Copy"),
        ["copied"] = Mark("BlockToolbar.Copied"),
        ["openMenu"] = Mark("NpText.OpenMenu"),
        ["collapseMenu"] = Mark("NpText.CollapseMenu"),
        ["expandMenu"] = Mark("Sidebar.ExpandMenu"),
        ["dismiss"] = Mark("NpText.DismissThisNotice"),
        ["more"] = Mark("Common.More"),
        ["today"] = Mark("Datepicker.Today"),
        ["now"] = Mark("Rows.Now"),
        ["unread"] = Mark("NpText.Unread"),
        ["commandPalette"] = Mark("AdminCommandPalette.SearchContentOrTypeACommand"),
        ["reconnecting"] = Mark("AdminLayout.TheConnectionWasLostReconnecting"),
        ["offline"] = Mark("Connection.TheNetworkIsOfflineYourChangesAreKeptOnThis"),
        ["reload"] = Mark("NpText.RefreshThePage"),
        ["leaveConfirm"] = Mark("Leave.YouHaveUnsavedChangesAreYouSureYouWantTo"),
        ["save"] = Mark("Common.Save"),
        ["discard"] = Mark("NpText.DiscardChanges"),
        ["unsaved"] = Mark("NpText.YouHaveUnsavedChanges"),
        ["lastSaved"] = Mark("NpText.LastSaved"),
        ["errorSummary"] = Mark("NpText.ItemsNeedChanges"),
        ["increaseBy"] = Mark("AuditWriter.Increase"),
        ["decreaseBy"] = Mark("NpText.Decrease"),
        ["mediaSelect"] = Mark("MediaControl.Select"),
        ["mediaReplace"] = Mark("MediaControl.Replace"),
        ["mediaRemove"] = Mark("MediaControl.Remove"),
        ["crumbs"] = Mark("NpText.Location"),
        ["screenOptions"] = Mark("NpText.ScreenOptions"),
        ["mainMenu"] = Mark("NpText.MainMenu"),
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

        var resourceKey = ResourceKey(key);
        var text = NpTextDefaults.Values.TryGetValue(resourceKey, out var value) ? value : key;
        return arguments.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.CurrentCulture, text, arguments);
    }

    /// <summary>取得组件短键对应的稳定资源键。</summary>
    public static string ResourceKey(string key) => ResourceKeys.GetValueOrDefault(key, key);

    /// <summary>取一条文案（索引器写法）。</summary>
    /// <param name="key">键。</param>
    /// <returns>文案。</returns>
    public string this[string key] => Get(key);
}
