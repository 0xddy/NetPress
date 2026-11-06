using System.Text.Json;

namespace NetPress.Media;

/// <summary>已冻结的原生扩展名与 MIME 清单；允许登记不代表浏览器能够预览或解码该格式。</summary>
internal static class NativeMediaTypes
{
    internal static IReadOnlyDictionary<string, string> Extensions { get; } = Read();
    internal static IEnumerable<string> MimeTypes => Extensions.Values.Distinct(StringComparer.Ordinal);
    internal static bool Privileged(string mime) => mime is "text/html" or "application/javascript";
    internal static bool DownloadOnly(string mime) => !mime.StartsWith("image/", StringComparison.Ordinal) &&
        !mime.StartsWith("audio/", StringComparison.Ordinal) && !mime.StartsWith("video/", StringComparison.Ordinal) &&
        !mime.StartsWith("text/", StringComparison.Ordinal) && mime is not ("application/pdf" or "application/javascript");

    internal static Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider ContentTypes()
    {
        var types = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        foreach (var (extension, mime) in Extensions)
            types.Mappings[extension] = mime;
        types.Mappings[".m4a"] = "audio/mp4";
        types.Mappings[".m4b"] = "audio/mp4";
        return types;
    }

    private static Dictionary<string, string> Read()
    {
        using var input = typeof(NativeMediaTypes).Assembly.GetManifestResourceStream("NetPress.Media.NativeFileTypes.json")!;
        using var document = JsonDocument.Parse(input);
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in document.RootElement.EnumerateObject())
        {
            foreach (var extension in rule.Name.Split('|'))
                entries.Add("." + extension, rule.Value.GetString()!);
        }
        return entries;
    }
}
