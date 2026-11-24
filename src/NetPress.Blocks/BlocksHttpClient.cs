using System.Net;
using NetPress.Kernel.Networking;

namespace NetPress.Blocks;

/// <summary>区块渲染子系统共用的受限外呼连接池（禁代理与自动跳转，启用公开地址 SSRF 连接校验）。</summary>
internal sealed class BlocksHttpClient : IDisposable
{
    private readonly SocketsHttpHandler _handler = new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 32,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectCallback = DownloadConnection.ConnectPublicAsync,
    };

    /// <summary>基于共享连接池创建独立的 <see cref="HttpClient"/>，释放客户端时不会关闭共享池。</summary>
    internal HttpClient CreateClient(TimeSpan? timeout = null) =>
        new(_handler, disposeHandler: false)
        {
            Timeout = timeout ?? Timeout.InfiniteTimeSpan,
        };

    /// <inheritdoc />
    public void Dispose() => _handler.Dispose();
}
