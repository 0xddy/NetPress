using System.Globalization;
using FluentFTP;

namespace NetPress.Plugins.TotalCache;

internal sealed class FtpCdnObjectProvider : ICdnObjectProvider
{
    public bool Handles(string provider) => provider == "ftp";

    public async Task ProbeAsync(CdnConnection connection, CancellationToken cancellationToken)
    {
        var key = CdnObjectKeys.Probe(connection);
        using var content = new MemoryStream("NetPress"u8.ToArray());
        await UploadAsync(connection, new CdnObject(key, content, "text/plain", content.Length, "no-store"), cancellationToken);
        await DeleteAsync(connection, key, cancellationToken);
    }

    public async Task UploadAsync(CdnConnection connection, CdnObject file, CancellationToken cancellationToken)
    {
        using var client = Client(connection);
        await client.Connect(cancellationToken);
        var path = RemotePath(connection, file.Key);
        var temporary = $"{path}.netpress-{Guid.NewGuid():N}";
        var uploaded = false;
        try
        {
            var status = await client.UploadStream(file.Content, temporary, FtpRemoteExists.NoCheck, createRemoteDir: true, token: cancellationToken);
            if (status != FtpStatus.Success || !await client.MoveFile(temporary, path, FtpRemoteExists.Overwrite, cancellationToken))
                throw new CdnProviderException("FTP 服务未确认发布此文件。");
            uploaded = true;
        }
        finally
        {
            if (!uploaded && client.IsConnected && !cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (await client.FileExists(temporary, cancellationToken))
                        await client.DeleteFile(temporary, cancellationToken);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // 保留原始上传异常，不让清理失败掩盖主因。
                }
            }
        }
    }

    public async Task DeleteAsync(CdnConnection connection, string key, CancellationToken cancellationToken)
    {
        using var client = Client(connection);
        await client.Connect(cancellationToken);
        var path = RemotePath(connection, key);
        if (await client.FileExists(path, cancellationToken))
            await client.DeleteFile(path, cancellationToken);
    }

    private static string RemotePath(CdnConnection connection, string key) =>
        "/" + string.Join('/', new[] { connection.Options["Root"]?.Trim('/'), key }.Where(static part => !string.IsNullOrEmpty(part)));

    private static AsyncFtpClient Client(CdnConnection connection)
    {
        var encryption = connection.Options["Encryption"] switch
        {
            null or "explicit" => FtpEncryptionMode.Explicit,
            "implicit" => FtpEncryptionMode.Implicit,
            "none" => FtpEncryptionMode.None,
            _ => throw new CdnProviderException("FTP 加密模式无效。"),
        };
        var port = int.TryParse(connection.Options["Port"], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value : encryption == FtpEncryptionMode.Implicit ? 990 : 21;
        var config = new FtpConfig
        {
            EncryptionMode = encryption,
            ConnectTimeout = 5000,
            ReadTimeout = 10000,
            DataConnectionConnectTimeout = 5000,
            DataConnectionReadTimeout = 10000,
        };
        return new AsyncFtpClient(connection.Require("Host"), connection.Require("Username"), connection.Require("Password"), port, config);
    }
}
