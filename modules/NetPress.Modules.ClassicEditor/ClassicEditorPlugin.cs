using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin;
using NetPress.Settings;

namespace NetPress.Modules.ClassicEditor;

/// <summary>启用经典编辑表单并提供站点和用户级设置。</summary>
public sealed class ClassicEditorPlugin : Plugin
{
    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<IClassicEditor, ClassicEditor>();
    }
}

internal sealed class ClassicEditor(ISettingStore store) : IClassicEditor
{
    private const string Key = "netpress.classic-editor";

    public RenderFragment Form(RenderFragment content, EventCallback onSubmit, string leaveMessage, string? autosaveUrl) => builder =>
    {
        // 只渲染框架组件和宿主内容。可卸载的插件程序集类型无需进入 Blazor 组件缓存。
        builder.OpenElement(0, "form");
        builder.AddAttribute(1, "method", "post");
        builder.AddAttribute(2, "id", "np-edit");
        builder.AddAttribute(3, "class", "pg-edit-form");
        builder.AddAttribute(4, "data-np-editor", "");
        builder.AddAttribute(5, "data-np-confirm-leave", leaveMessage);
        builder.AddAttribute(6, "data-np-autosave", autosaveUrl);
        builder.AddAttribute(7, "onsubmit", onSubmit);
        builder.AddNamedEvent("onsubmit", "edit");
        builder.OpenComponent<AntiforgeryToken>(8);
        builder.CloseComponent();
        builder.AddContent(9, content);
        builder.CloseElement();
    };

    public async Task<ClassicEditorSettings> ReadSettingsAsync(CancellationToken cancellationToken) =>
        await store.GetAsync(Key, ClassicEditorJsonContext.Default.ClassicEditorSettings, cancellationToken) ?? new();

    public Task SaveSettingsAsync(ClassicEditorSettings settings, CancellationToken cancellationToken) =>
        store.SaveAsync(Key, JsonSerializer.SerializeToElement(settings, ClassicEditorJsonContext.Default.ClassicEditorSettings), Key, cancellationToken);

    public async Task<bool?> ReadPreferenceAsync(long userId, CancellationToken cancellationToken) =>
        (await store.GetAsync(UserKey(userId), cancellationToken))?.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };

    public async Task SavePreferenceAsync(long userId, bool? classic, CancellationToken cancellationToken)
    {
        if (classic is { } value)
            await store.SaveAsync(UserKey(userId), JsonSerializer.SerializeToElement(value, ClassicEditorJsonContext.Default.Boolean), Key, cancellationToken);
        else
            await store.DeleteAsync(UserKey(userId), cancellationToken);
    }

    private static string UserKey(long userId) => Key + ".user." + userId.ToString(CultureInfo.InvariantCulture);
}

[JsonSerializable(typeof(ClassicEditorSettings))]
[JsonSerializable(typeof(bool))]
internal sealed partial class ClassicEditorJsonContext : JsonSerializerContext;
