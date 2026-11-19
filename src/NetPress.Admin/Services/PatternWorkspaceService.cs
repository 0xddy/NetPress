using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Localization;
using NetPress.Blocks;
using NetPress.Contents;
using NetPress.Users;

namespace NetPress.Admin.Services;

internal sealed class PatternWorkspaceService(
    IBlockPatterns patterns,
    IContentTypeRegistry types,
    IContentStore contents,
    IContentAuthorizer authorizer,
    IStringLocalizerFactory localizers,
    IWordPressBlockReader? reader = null,
    IWordPressBlockWriter? writer = null)
{
    public static string PreviewUrl(string name, bool thumbnail = false)
    {
        var query = QueryString.Create("name", name);
        return Endpoints.PatternWorkspaceEndpoints.PreviewPath + (thumbnail ? query.Add("thumbnail", "true") : query);
    }

    public IReadOnlyList<string> BrowseCapabilities() => [Capabilities.SiteThemes, .. ManageCapabilities()];

    public IReadOnlyList<string> ManageCapabilities() =>
        types.Find(PatternContent.Type) is { } type
            ? [Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Edit), Capabilities.Content(type.EffectiveCapabilityType, Capabilities.EditOthers)]
            : [];

    public string? CreateCapability() => types.Find(PatternContent.Type) is { } type
        ? Capabilities.Content(type.EffectiveCapabilityType, Capabilities.Create) : null;

    public IWordPressBlockReader? Reader => reader;

    public IWordPressBlockWriter? Writer => writer;

    public async ValueTask<IReadOnlyList<BlockPattern>> ListAsync(CancellationToken ct) =>
        [.. (await patterns.ListAsync(cancellationToken: ct)).Select(Localize)];

    public async ValueTask<IReadOnlyList<BlockPatternCategory>> CategoriesAsync(CancellationToken ct) =>
        await patterns.CategoriesAsync(ct);

    public async ValueTask<BlockPattern?> FindAsync(string name, CancellationToken ct) =>
        (await patterns.ListAsync(cancellationToken: ct)).FirstOrDefault(entry => entry.Name == name);

    public async ValueTask<(int? Edit, int? Trash)> VersionsAsync(BlockPattern pattern, ClaimsPrincipal user, bool checkTrash, CancellationToken ct)
    {
        if (pattern.Source != BlockPatternSource.User || pattern.ContentId is not { } id ||
            await contents.GetAsync(id, ct) is not { Type: PatternContent.Type } item)
        {
            return (null, null);
        }
        return (await authorizer.CanAsync(user, ContentOperation.Edit, item, ct) ? item.Version : null,
            checkTrash && await authorizer.CanAsync(user, ContentOperation.Delete, item, ct) ? item.Version : null);
    }

    public async ValueTask<IReadOnlyDictionary<string, IReadOnlyList<long>>> CopyCategoriesAsync(BlockPattern pattern, CancellationToken ct) =>
        pattern.ContentId is { } id && await contents.GetAsync(id, ct) is { Type: PatternContent.Type } item
            ? item.Terms
            : new Dictionary<string, IReadOnlyList<long>>(StringComparer.Ordinal);

    private BlockPattern Localize(BlockPattern pattern)
    {
        if (pattern.Source == BlockPatternSource.User)
            return pattern;
        var translator = localizers.Create(pattern.Owner, string.Empty);
        return pattern with
        {
            Title = translator[pattern.Title].Value,
            Description = pattern.Description is { } description ? translator[description].Value : null,
            Keywords = [.. pattern.Keywords.Select(keyword => translator[keyword].Value)],
        };
    }
}
