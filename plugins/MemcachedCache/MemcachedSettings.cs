using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using NetPress.Settings;

namespace NetPress.Plugins.MemcachedCache;

/// <summary>站点生效的连接；修订号隔离更新或停用前写入的数据。</summary>
internal sealed record MemcachedConfiguration
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 11211;
    public bool Enabled { get; set; }
    public Guid Revision { get; set; }
}

/// <summary>连接留空时继承部署默认值，仍保留新缓存代。</summary>
internal sealed record MemcachedSettingsDocument
{
    public MemcachedConfiguration? Connection { get; set; }
    public Guid Revision { get; set; }
}

/// <summary>站点设置优先于部署配置，清除覆盖后重新读取部署默认值。</summary>
internal sealed class MemcachedSettings(ISettingStore store, IDistributedLock gate, IConfiguration? configuration = null)
{
    internal const string Key = MemcachedCachePlugin.Id + ".connection";

    public async Task<MemcachedConfiguration?> ReadAsync(CancellationToken token)
    {
        var stored = await ReadDocumentAsync(token);
        var effective = stored?.Connection ?? DeploymentDefault();
        return effective is null ? null : effective with { Revision = stored?.Revision ?? Guid.Empty };
    }

    public async Task SaveAsync(string host, int port, bool enabled, CancellationToken token)
    {
        var connection = new MemcachedConfiguration { Host = host, Port = port, Enabled = enabled };
        await using var lease = await gate.AcquireAsync(Key, token);
        var stored = await ReadDocumentAsync(token);
        if (connection != stored?.Connection)
            await WriteAsync(connection, token);
    }

    public async Task ClearAsync(CancellationToken token)
    {
        await using var lease = await gate.AcquireAsync(Key, token);
        var stored = await ReadDocumentAsync(token);
        if (stored is not { Connection: null })
            await WriteAsync(null, token);
    }

    public async Task RotateAsync(CancellationToken token)
    {
        await using var lease = await gate.AcquireAsync(Key, token);
        var stored = await ReadDocumentAsync(token);
        if (stored is not null || DeploymentDefault() is not null)
            await WriteAsync(stored?.Connection, token);
    }

    private Task<MemcachedSettingsDocument?> ReadDocumentAsync(CancellationToken token) =>
        store.GetAsync(Key, MemcachedSettingsJson.Default.MemcachedSettingsDocument, token);

    private Task WriteAsync(MemcachedConfiguration? connection, CancellationToken token) =>
        store.SaveAsync(Key, JsonSerializer.SerializeToElement(new MemcachedSettingsDocument
        {
            Connection = connection,
            Revision = Guid.NewGuid(),
        }, MemcachedSettingsJson.Default.MemcachedSettingsDocument), MemcachedCachePlugin.Id, token);

    private MemcachedConfiguration? DeploymentDefault()
    {
        var endpoint = configuration?.GetConnectionString("memcached");
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate("tcp://" + endpoint.Trim(), UriKind.Absolute, out var server) ||
            server.Host.Length == 0 || server.UserInfo.Length != 0 || server.AbsolutePath != "/" ||
            server.Query.Length != 0 || server.Fragment.Length != 0 || server.Port == 0)
        {
            return null;
        }

        return new MemcachedConfiguration { Host = server.IdnHost, Port = server.Port < 0 ? 11211 : server.Port, Enabled = true };
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MemcachedSettingsDocument))]
internal sealed partial class MemcachedSettingsJson : JsonSerializerContext;
