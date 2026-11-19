using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Plugins.TotalCache;

/// <summary>保留 Drive 文件夹层级，由部署指定的只读 HTTP 网关负责交付文件。</summary>
internal sealed class GoogleDriveObjectProvider(CdnHttp http) : ICdnObjectProvider, IDisposable
{
    private const string FolderType = "application/vnd.google-apps.folder";
    private const string FilesPath = "files";
    private readonly SemaphoreSlim _writes = new(1, 1);

    public bool Handles(string provider) => provider == "google_drive";

    public async Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var session = await AuthenticateAsync(connection, cancellationToken);
        var rootUri = HttpObjectRequests.AppendPath(session.Api, $"files/{session.Folder}?fields=id,mimeType,trashed&supportsAllDrives=true");
        using var request = Request(session, HttpMethod.Get, rootUri);
        using var response = await http.SendAsync(request, cancellationToken);
        using var root = await HttpObjectRequests.ReadJsonAsync(response, cancellationToken);
        if (root.RootElement.Text("mimeType") != FolderType || root.RootElement.Property("trashed").ValueKind == JsonValueKind.True)
            throw new CdnProviderException("Google Drive 的部署目录不可用。");

        var key = CdnObjectKeys.Probe(connection);
        await using var data = new MemoryStream([1]);
        var file = new CdnObject(key, data, "application/octet-stream", data.Length, "no-store");
        var names = HttpObjectRequests.SplitKey(key);
        await _writes.WaitAsync(cancellationToken);
        try
        {
            var parent = await ResolveParentAsync(session, names, true, cancellationToken);
            var id = await PutAsync(session, parent!, names[^1], null, file, cancellationToken);
            await DeleteFileAsync(session, id, cancellationToken);
        }
        finally
        {
            _writes.Release();
        }
    }

    public async Task UploadAsync(CdnConnection connection, CdnObject file, CancellationToken cancellationToken)
    {
        var names = HttpObjectRequests.SplitKey(file.Key);
        await _writes.WaitAsync(cancellationToken);
        try
        {
            var session = await AuthenticateAsync(connection, cancellationToken);
            var parent = await ResolveParentAsync(session, names, true, cancellationToken);
            var target = await FindAsync(session, parent!, names[^1], cancellationToken);
            if (target is { IsBinaryFile: false })
                throw new CdnProviderException("Google Drive 文件名已被其他类型的对象占用。");

            await PutAsync(session, parent!, names[^1], target?.Id, file, cancellationToken);
        }
        finally
        {
            _writes.Release();
        }
    }

    public async Task DeleteAsync(CdnConnection connection, string key, CancellationToken cancellationToken)
    {
        var names = HttpObjectRequests.SplitKey(key);
        await _writes.WaitAsync(cancellationToken);
        try
        {
            var session = await AuthenticateAsync(connection, cancellationToken);
            var parent = await ResolveParentAsync(session, names, false, cancellationToken);
            if (parent is null)
                return;

            var target = await FindAsync(session, parent, names[^1], cancellationToken);
            if (target is { IsBinaryFile: true })
                await DeleteFileAsync(session, target.Id, cancellationToken);
        }
        finally
        {
            _writes.Release();
        }
    }

    public void Dispose() => _writes.Dispose();

    private async Task<string?> ResolveParentAsync(Session session, string[] names, bool create, CancellationToken cancellationToken)
    {
        var parent = session.Folder;
        for (var index = 0; index < names.Length - 1; index++)
        {
            var name = names[index];
            var folder = await FindAsync(session, parent, name, cancellationToken);
            if (folder is not null)
            {
                if (folder.MimeType != FolderType)
                    throw new CdnProviderException("Google Drive 目录名已被文件占用。");
                parent = folder.Id;
            }
            else if (create)
            {
                parent = await CreateFolderAsync(session, parent, name, cancellationToken);
            }
            else
            {
                return null;
            }
        }

        return parent;
    }

    private async Task<string> CreateFolderAsync(Session session, string parent, string name, CancellationToken cancellationToken)
    {
        using var request = Request(session, HttpMethod.Post,
            HttpObjectRequests.AppendPath(session.Api, "files?fields=id&supportsAllDrives=true"));
        request.Content = HttpObjectRequests.JsonContent(new JsonObject
        {
            ["name"] = name,
            ["mimeType"] = FolderType,
            ["parents"] = new JsonArray(JsonValue.Create(parent)),
        });
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadIdAsync(response, cancellationToken);
    }

    private async Task<Item?> FindAsync(Session session, string parent, string name, CancellationToken cancellationToken)
    {
        var escapedName = name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);
        var filter = Uri.EscapeDataString($"'{parent}' in parents and trashed = false and name = '{escapedName}'");
        var path = $"files?fields=nextPageToken,files(id,mimeType)&pageSize=100&supportsAllDrives=true&includeItemsFromAllDrives=true&q={filter}";
        string? nextPage = null;
        Item? found = null;
        do
        {
            var address = HttpObjectRequests.AppendPath(session.Api, nextPage is null ? path : path + "&pageToken=" + Uri.EscapeDataString(nextPage));
            using var request = Request(session, HttpMethod.Get, address);
            using var response = await http.SendAsync(request, cancellationToken);
            using var json = await HttpObjectRequests.ReadJsonAsync(response, cancellationToken);
            var result = json.RootElement;
            var files = result.Property("files");
            if (files.ValueKind != JsonValueKind.Array)
                throw new CdnProviderException("Google Drive 未返回有效的文件查询结果。");

            foreach (var file in files.EnumerateArray())
            {
                if (found is not null)
                    throw new CdnProviderException("Google Drive 目录包含重名对象。");
                found = new Item(RequireId(file.Text("id")), file.Text("mimeType") ?? "");
            }

            nextPage = result.Text("nextPageToken");
        }
        while (!string.IsNullOrEmpty(nextPage));

        return found;
    }

    private async Task<string> PutAsync(Session session, string parent, string name, string? id, CdnObject file,
        CancellationToken cancellationToken)
    {
        var metadata = new JsonObject { ["name"] = name, ["mimeType"] = file.ContentType };
        if (id is null)
            metadata["parents"] = new JsonArray(JsonValue.Create(parent));
        if (file.CacheControl is not null || id is not null)
        {
            metadata["appProperties"] = new JsonObject { ["netpressCacheControl"] = JsonValue.Create(file.CacheControl) };
        }

        var method = id is null ? HttpMethod.Post : HttpMethod.Patch;
        var path = id is null ? FilesPath : $"{FilesPath}/{id}";
        const string query = "&fields=id&supportsAllDrives=true";
        if (file.Length > 5L * 1024 * 1024)
        {
            using var start = Request(session, method, HttpObjectRequests.AppendPath(session.Upload, path + "?uploadType=resumable" + query));
            start.Content = HttpObjectRequests.JsonContent(metadata);
            start.Headers.Add("X-Upload-Content-Type", file.ContentType);
            start.Headers.Add("X-Upload-Content-Length", file.Length.ToString(CultureInfo.InvariantCulture));
            using var opened = await http.SendAsync(start, cancellationToken);
            var location = RequireUploadSession(session.Upload, opened.Headers.Location);
            using var put = Request(session, HttpMethod.Put, location);
            put.Content = HttpObjectRequests.Content(file);
            using var uploaded = await http.SendAsync(put, cancellationToken);
            return await ReadIdAsync(uploaded, cancellationToken);
        }

        using var request = Request(session, method, HttpObjectRequests.AppendPath(session.Upload, path + "?uploadType=multipart" + query));
        request.Content = new MultipartContent("related")
        {
            HttpObjectRequests.JsonContent(metadata),
            HttpObjectRequests.Content(file),
        };
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadIdAsync(response, cancellationToken);
    }

    private async Task DeleteFileAsync(Session session, string id, CancellationToken cancellationToken)
    {
        using var request = Request(session, HttpMethod.Delete,
            HttpObjectRequests.AppendPath(session.Api, $"files/{id}?supportsAllDrives=true"));
        using var response = await http.SendAsync(request, HttpStatusCode.NotFound, cancellationToken);
    }

    private async Task<Session> AuthenticateAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var folder = RequireId(connection.Require("FolderId"));
        var api = connection.Endpoint("ApiEndpoint", "https://www.googleapis.com/drive/v3");
        var upload = connection.Endpoint("UploadEndpoint", "https://www.googleapis.com/upload/drive/v3");
        using var request = new HttpRequestMessage(HttpMethod.Post,
            connection.Endpoint("TokenEndpoint", "https://oauth2.googleapis.com/token"));
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = connection.Require("ClientId"),
            ["client_secret"] = connection.Require("ClientSecret"),
            ["refresh_token"] = connection.Require("RefreshToken"),
        });
        using var response = await http.SendAsync(request, cancellationToken);
        using var json = await HttpObjectRequests.ReadJsonAsync(response, cancellationToken);
        var token = json.RootElement.Text("access_token");
        if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsWhiteSpace) || token.Any(char.IsControl))
            throw new CdnProviderException("Google OAuth 未返回有效的访问令牌。");

        return new Session(api, upload, folder, token);
    }

    private static async Task<string> ReadIdAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        using var json = await HttpObjectRequests.ReadJsonAsync(response, cancellationToken);
        return RequireId(json.RootElement.Text("id"));
    }

    private static HttpRequestMessage Request(Session session, HttpMethod method, Uri address)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        return request;
    }

    private static Uri RequireUploadSession(Uri endpoint, Uri? location)
    {
        if (location is not { IsAbsoluteUri: true } || !location.IsWellFormedOriginalString() ||
            !string.Equals(location.Scheme, endpoint.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(location.IdnHost, endpoint.IdnHost, StringComparison.OrdinalIgnoreCase) ||
            location.Port != endpoint.Port || location.UserInfo.Length > 0 || location.Fragment.Length > 0)
        {
            throw new CdnProviderException("Google Drive 未返回有效的上传会话地址。");
        }

        return location;
    }

    private static string RequireId(string? id) => id is { Length: > 0 } &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
        ? id
        : throw new CdnProviderException("Google Drive 目录或文件标识无效。");

    private sealed record Session(Uri Api, Uri Upload, string Folder, string Token);

    private sealed record Item(string Id, string MimeType)
    {
        internal bool IsBinaryFile => MimeType.Length > 0 && !MimeType.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal);
    }
}
