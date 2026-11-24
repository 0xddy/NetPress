namespace NetPress.Plugins.TotalCache;

internal static class CdnObjectKeys
{
    internal static string Probe(CdnConnection connection) => For(connection, $"/_netpress-probe/{Guid.NewGuid():N}.txt");

    internal static string For(CdnConnection connection, string path)
    {
        var prefix = connection.Options["KeyPrefix"]?.Trim('/') ?? "";
        var key = prefix.Length == 0 ? path : "/" + prefix + path;
        var decoded = Uri.UnescapeDataString(key);
        if (decoded is not { Length: > 0 and <= 1024 } || decoded[0] != '/' || decoded.EndsWith('/')
            || decoded.Contains("//", StringComparison.Ordinal) || decoded.AsSpan().IndexOfAny('?', '#', '\\') >= 0
            || decoded.Any(char.IsControl) || decoded.Split('/').Any(static part => part is "." or ".."))
        {
            throw new CdnProviderException("CDN 对象路径无效。");
        }
        return decoded[1..];
    }
}
