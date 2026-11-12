using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

internal static partial class PatternWorkspaceEndpoints
{
    public const string DownloadSelectionPath = "/admin/_actions/pattern-selection";

    private static async Task<IResult> DownloadSelectionAsync(HttpContext http, PatternWorkspaceService workspace,
        ICapabilityChecker capabilities, CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated != true)
            return Results.Unauthorized();
        if (!await capabilities.HasAsync(http.User, Capabilities.SiteThemes, ct))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (workspace.Writer is not { } writer)
            return Results.NotFound();

        var ids = new HashSet<long>();
        var requested = http.Request.Query["id"];
        if (requested.Count is < 1 or > 100)
            return Results.BadRequest();
        foreach (var value in requested)
        {
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 || !ids.Add(id))
                return Results.BadRequest();
        }

        var patterns = (await workspace.ListAsync(ct))
            .Where(pattern => pattern.Source == BlockPatternSource.User && pattern.ContentId is { } id && ids.Contains(id)).ToArray();
        if (patterns.Length != ids.Count)
            return Results.NotFound();

        http.Response.Headers.CacheControl = "no-store";
        if (patterns is [var item])
        {
            return Results.File(await ExportJsonAsync(writer, item.Title, item.Content, item.Synced, ct),
                "application/json", ExportStem(item.Title) + ".json");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var output = new MemoryStream();
        try
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var pattern in patterns)
                {
                    var stem = ExportStem(pattern.Title);
                    var file = stem + ".json";
                    for (var index = 2; !names.Add(file); index++)
                        file = stem + "-" + index.ToString(CultureInfo.InvariantCulture) + ".json";
                    await using var entry = zip.CreateEntry(file).Open();
                    await entry.WriteAsync(await ExportJsonAsync(writer, pattern.Title, pattern.Content, pattern.Synced, ct), ct);
                }
            }
            output.Position = 0;
            return Results.File(output, "application/zip", "patterns-export.zip");
        }
        catch
        {
            await output.DisposeAsync();
            throw;
        }
    }

    private static async Task<byte[]> ExportJsonAsync(IWordPressBlockWriter writer, string title, BlockTree body, bool synced, CancellationToken ct)
    {
        var document = new JsonObject
        {
            ["__file"] = "wp_block",
            ["title"] = title,
            ["content"] = await writer.WriteAsync(body, ct),
            ["syncStatus"] = synced ? "" : PatternContent.Unsynced,
        };
        return Encoding.UTF8.GetBytes(document.ToJsonString());
    }

    private static string ExportStem(string title)
    {
        var stem = string.Concat(title.ToLowerInvariant().Take(100).Select(static c => char.IsLetterOrDigit(c) ? c : '-')).Trim('-');
        return stem.Length == 0 ? "pattern" : stem;
    }
}
