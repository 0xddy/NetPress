using System.Text.Json;
using NetPress.Contents;
using NetPress.Hooks;

namespace NetPress.Rendering;

/// <summary>内容编辑器的文档级扩展。</summary>
public static class ContentEditorHooks
{
    /// <summary>给当前内容类型添加文档面板。字段仍由内容类型和常规保存管线管理。</summary>
    public static readonly AsyncFilterHook<IReadOnlyList<ContentEditorPanel>, ContentTypeDefinition> Panels = new("content-editor.panels");
}

/// <summary>内容编辑器的一个文档面板。</summary>
/// <param name="PluginId">插件的 ID。</param>
/// <param name="Id">同一插件内唯一的面板 ID。</param>
/// <param name="Title">面板标题，由宿主本地化。</param>
/// <param name="Module">插件资源目录内的模块路径。</param>
/// <param name="Fields">面板可编辑的已声明字段名。</param>
public sealed record ContentEditorPanel(string PluginId, string Id, string Title, string Module, IReadOnlyList<string> Fields)
{
    /// <summary>在此编辑会话中连通用表单也应隐藏的字段。保存权限仍由字段所有者校验。</summary>
    public IReadOnlyList<string> HiddenFields { get; init; } = [];

    /// <summary>可选的插件样式资源路径。</summary>
    public string? Style { get; init; }

    /// <summary>
    /// 可选的发布前检查模块（插件资源路径）。读取同一编辑会话的即时数据，可返回文档面板，不能修改字段或拦截发布。
    /// </summary>
    public string? PrePublishModule { get; init; }

    /// <summary>可选的经典编辑页模块。它在原生内容表单内挂载，使用后台模块上下文和同一份 <see cref="Data"/>。保存仍由宿主管理。</summary>
    public string? ClassicModule { get; init; }

    /// <summary>传给编辑器面板的公开配置。这里不应包含秘密。</summary>
    public JsonElement? Data { get; init; }
}
