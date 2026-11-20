using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Services;

/// <summary>解析站点和用户设置。地址参数只在允许切换时生效。</summary>
internal sealed class ClassicEditorSelection(IServiceProvider services)
{
    public const string Classic = "classic";
    public const string Block = "block";
    public const string Site = "site";
    public const string DefaultField = "editor-default";
    public const string SwitchField = "editor-switch";
    public const string PreferenceField = "editor-preference";

    public IClassicEditor? Plugin { get; } = services.GetService<IClassicEditor>();

    private Task<ClassicEditorSettings>? _settings;

    public Task<ClassicEditorSettings> ReadAsync(CancellationToken cancellationToken) =>
        _settings ??= Plugin?.ReadSettingsAsync(cancellationToken) ?? Task.FromResult(new ClassicEditorSettings(false));

    public async Task<bool> CanSwitchAsync(ContentTypeDefinition type, CancellationToken cancellationToken) =>
        SupportsClassic(type) && (await ReadAsync(cancellationToken)).AllowSwitching;

    public async Task<string> ResolveAsync(ContentTypeDefinition type, Content? content, ClaimsPrincipal user, string? requested, CancellationToken cancellationToken)
    {
        if (!SupportsClassic(type) || Plugin is null)
            return Block;

        var settings = await ReadAsync(cancellationToken);
        if (!settings.AllowSwitching)
            return settings.DefaultToClassic ? Classic : Block;
        if (requested is Classic or Block)
            return requested;
        if (content is not null && await Plugin.ReadLastEditorAsync(content, cancellationToken) is { } lastClassic)
        {
            return lastClassic ? Classic : Block;
        }
        if (content is { Body.IsEmpty: false })
            return ContentEditService.HasStructuredBody(content) ? Block : Classic;

        var preference = user.GetUserId() is { } id ? await Plugin.ReadPreferenceAsync(id, cancellationToken) : null;
        return (preference ?? settings.DefaultToClassic) ? Classic : Block;
    }

    private static bool SupportsClassic(ContentTypeDefinition type) => !type.BlockEditorOnly && type.Has(ContentFeature.Body);
}
