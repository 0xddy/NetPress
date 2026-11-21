using Microsoft.AspNetCore.Components;
using NetPress.Contents;

namespace NetPress.Admin;

/// <summary>站点启用经典编辑器插件时采用的编辑器设置。</summary>
/// <param name="DefaultToClassic">站点默认打开经典编辑器。</param>
/// <param name="AllowSwitching">允许用户保存个人默认值和切换单篇内容的编辑器。</param>
public sealed record ClassicEditorSettings(bool DefaultToClassic = true, bool AllowSwitching = false);

/// <summary>经典编辑器插件注册的表单与设置。宿主负责内容授权、选择和写入。</summary>
public interface IClassicEditor
{
    /// <summary>将宿主提供的编辑控件与保存处理器接入经典表单。</summary>
    RenderFragment Form(RenderFragment content, EventCallback onSubmit, string leaveMessage, string? autosaveUrl);

    /// <summary>读取站点默认值与切换权限。</summary>
    Task<ClassicEditorSettings> ReadSettingsAsync(CancellationToken cancellationToken);

    /// <summary>保存经过宿主授权和校验的站点设置。</summary>
    Task SaveSettingsAsync(ClassicEditorSettings settings, CancellationToken cancellationToken);

    /// <summary>读取全体作者共用的单篇编辑器记忆；旧插件或尚无记录时返回空。</summary>
    Task<bool?> ReadLastEditorAsync(Content content, CancellationToken cancellationToken) => Task.FromResult<bool?>(null);

    /// <summary>记住经授权实际打开已有内容的编辑器，不修改内容版本。</summary>
    Task RememberEditorAsync(Content content, bool classic, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>标记本请求将由指定编辑器新建的类型，插件在该内容的创建事务中记录编辑器。</summary>
    void SetCreationEditor(string contentType, bool classic) { }

    /// <summary>读取个人默认值。空值表示使用站点默认。</summary>
    Task<bool?> ReadPreferenceAsync(long userId, CancellationToken cancellationToken);

    /// <summary>保存宿主确认的当前用户默认值。空值表示使用站点默认。</summary>
    Task SavePreferenceAsync(long userId, bool? classic, CancellationToken cancellationToken);
}
