using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetPress.Kernel.IO;
using NetPress.Kernel.Networking;
using NetPress.Kernel.Plugins;
using NuGet.Common;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Packaging.Signing;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace NetPress.Kernel.Packages;

/// <summary>nupkg 里 nuspec 的几项；没有 nuspec 的 zip 读不出来。</summary>
/// <param name="Id">包 ID。</param>
/// <param name="Version">版本（规范化字符串）。</param>
/// <param name="PackageTypes">声明的 NuGet packageType 名（主题包为 <see cref="PackagePipeline.ThemePackageType"/>）；没声明为空。</param>
/// <param name="Tags">标签（空格或逗号分隔拆开）。</param>
public sealed record PackageNuspec(string Id, string Version, IReadOnlyList<string> PackageTypes, IReadOnlyList<string> Tags);

/// <summary>跨源查询包版本的结果（区分「源返回无更新」与「源请求失败」）。</summary>
/// <param name="Versions">全部可用源返回的版本条目。</param>
/// <param name="FailedSources">本次查询中请求失败的源名称。</param>
public sealed record PackageVersionsResult(IReadOnlyList<PluginPackageInfo> Versions, IReadOnlyList<string> FailedSources);

/// <summary>
/// 落到本地临时文件的包（上传的，或从源下载的）：带 SHA-256 与大小，释放时删掉临时文件。
/// 拿不到或校验不过时 <see cref="Error"/> 不为空，临时文件已经删了，不要再读。
/// </summary>
public sealed class SpooledPackage : IDisposable
{
    internal SpooledPackage(string filePath, string? sha256, long length, string source, string? version, PluginAuditFinding? error)
    {
        FilePath = filePath;
        Sha256 = sha256;
        Length = length;
        Source = source;
        Version = version;
        Error = error;
    }

    /// <summary>临时文件路径；失败时为空串。</summary>
    public string FilePath { get; }

    /// <summary>包文件的 SHA-256（小写十六进制）；超过大小上限、没取到时为 <see langword="null"/>。</summary>
    public string? Sha256 { get; }

    /// <summary>包大小（字节）。</summary>
    public long Length { get; }

    /// <summary>来源：上传为 <c>upload</c>，从地址下载为去掉用户信息的地址（<see cref="PackagePipeline.UrlSource"/>），否则源的名字（<c>Plugins:Sources</c>）。</summary>
    public string Source { get; }

    /// <summary>从源取时选中的版本（规范化）；上传与从地址下载为 <see langword="null"/>。</summary>
    public string? Version { get; }

    /// <summary>失败原因（码 <c>too-large</c>、<c>hash</c>、<c>source</c>、<c>not-found</c>、<c>host-version</c>、<c>package-mismatch</c>；从地址下载还有 <c>url</c>、<c>private-address</c>、<c>download</c>）；成功为 <see langword="null"/>。</summary>
    public PluginAuditFinding? Error { get; }

    /// <summary>是否拿到了、并通过了大小与哈希校验。</summary>
    public bool Succeeded => Error is null;

    /// <summary>市场源声明的期望包 ID（强校验模式下非空）。</summary>
    internal string? ExpectedId { get; init; }

    /// <summary>市场源声明的期望规范化版本号（强校验模式下非空）。</summary>
    internal string? ExpectedVersion { get; init; }

    /// <summary>市场源声明的期望包字节数（强校验模式下 &gt; 0）。</summary>
    internal long? ExpectedSize { get; init; }

    /// <summary>是否为市场源强制身份核验模式（要求包内 nuspec 与 plugin.json 的 id/version/size 与索引完全一致，且不可被 Force 越过）。</summary>
    internal bool StrictIdentity { get; init; }

    /// <summary>打开临时文件读。</summary>
    /// <returns>只读流。</returns>
    public FileStream OpenRead() => new(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);

    /// <inheritdoc />
    public void Dispose()
    {
        if (FilePath.Length > 0)
        {
            PackagePipeline.TryDeleteFile(FilePath);
        }
    }

    internal static SpooledPackage Failed(string code, string message, string source, string? sha256 = null) =>
        new("", sha256, 0, source, null, new PluginAuditFinding(PluginAuditSeverity.Error, code, message));
}

/// <summary>解包选项。</summary>
public sealed class PackageExtractOptions
{
    /// <summary>
    /// 要平铺到根的 <c>lib/{tfm}/</c> 前缀（如 <c>lib/net10.0/</c>）：其下条目去掉前缀解到根，别的 <c>lib/</c> 条目不解；
    /// <see langword="null"/> 时 <c>lib/</c> 原样解。按剥掉 <see cref="StripPrefix"/> 之后的条目名比较。
    /// </summary>
    public string? LibPrefix { get; init; }

    /// <summary>要剥掉的唯一顶级目录（如 <c>my-theme/</c>，见 <see cref="PackagePipeline.FindTopFolder"/>）：只解这个目录下的条目并去掉前缀；<see langword="null"/> 不剥。</summary>
    public string? StripPrefix { get; init; }

    /// <summary>不解的条目（完整条目名，<c>/</c> 分隔，如审计找出的共享程序集副本）。</summary>
    public IReadOnlySet<string>? Excluded { get; init; }

    /// <summary>给了就在换上之前往暂存目录里写包副本（<c>package.nupkg</c>）与 <c>install.json</c>，换上的目录一出现就是完整的。</summary>
    public InstalledPackageInfo? Metadata { get; init; }

    /// <summary>目标目录就绪后验证并提交。返回失败或抛异常时把上一份目录放回。</summary>
    internal Func<Task<PluginAuditFinding?>>? Apply { get; init; }
}

/// <summary>解包结果。</summary>
/// <param name="Succeeded">是否已换上。</param>
/// <param name="Directory">目标目录。</param>
/// <param name="Replaced">目标目录原来就有（同版本重装），已整个换掉。</param>
/// <param name="Files">解出的文件数。</param>
/// <param name="Error">失败原因（码 <c>layout</c>：路径越界或不是合法的 zip；<c>too-large</c>：文件数或解开后的大小超限；<c>locked</c>：旧目录被占用换不掉）。</param>
public sealed record PackageExtractResult(bool Succeeded, string Directory, bool Replaced, int Files, PluginAuditFinding? Error);

/// <summary>
/// 插件包与主题包共用的包管线（宿主单例，配置读 <c>Plugins:*</c>）：落盘（SHA-256、大小上限、期望哈希）→ 从源取包（最新稳定版，
/// 没有就最新预发布版，或指定版本），或从地址下载（<see cref="DownloadAsync"/>）→ 签名（<c>RequireSignedPackages</c>、<c>TrustedSigners</c>、证书链）→ nuspec（id、version、packageTypes）→
/// 程序集审计（共享程序集的私有副本、主程序集引用的 SDK 主版本、私有依赖查漏洞库）→ 安全解包（越界保护、跳过 NuGet 的元数据条目、
/// 可选 <c>lib/{tfm}/</c> 平铺与剥掉唯一顶级目录、文件数与解开大小上限；先解到同级的暂存目录再整体换上）→ 包副本与 <c>install.json</c>。
/// 清单、布局与种类专有的审计（插件的依赖与冲突、主题的父主题）由调用方做。从地址下载用的 HTTP 客户端第一次用到时才建，随管线释放。
/// </summary>
/// <param name="options">插件选项（信任、源、大小、同步共用）。</param>
/// <param name="logger">日志。</param>
/// <param name="time">时钟（缺省为 <see cref="TimeProvider.System"/>，供市场索引缓存使用）。</param>
public sealed class PackagePipeline(IOptions<PluginOptions> options, ILogger<PackagePipeline> logger, TimeProvider? time = null) : IDisposable
{
    /// <summary>安装元数据的文件名。</summary>
    public const string MetadataFileName = "install.json";

    /// <summary>解包目录里留的包副本的文件名。</summary>
    public const string PackageCopyFileName = "package.nupkg";

    /// <summary>主题包在 nuspec 里声明的 NuGet packageType。</summary>
    public const string ThemePackageType = "NetPressTheme";

    /// <summary>主题包的标签（不支持按 packageType 搜索的源靠它后过滤）。</summary>
    public const string ThemeTag = "netpress-theme";

    /// <summary>上传的包的来源名。</summary>
    public const string UploadSource = "upload";

    /// <summary>缺省的文件数上限。</summary>
    public const int DefaultMaxEntries = 20_000;

    /// <summary>从地址下载时最多跟几次跳转。</summary>
    public const int MaxRedirects = 5;

    /// <summary>从地址下载的缺省超时（<c>Plugins:PackageDownloadTimeout</c> ≤0 时用它）。</summary>
    public static readonly TimeSpan DefaultDownloadTimeout = TimeSpan.FromMinutes(2);

    private const string SignatureEntry = ".signature.p7s";
    private const int TextEntryLimit = 1024 * 1024;

    // 超时配得再长也按一天算（CancelAfter 收不了太大的值）
    private static readonly TimeSpan MaxDownloadTimeout = TimeSpan.FromDays(1);
    private static readonly string HostSdkName = typeof(Plugin).Assembly.GetName().Name!;
    private static readonly Version HostSdkVersion = typeof(Plugin).Assembly.GetName().Version!;
    private static readonly HashSet<string> SkippedRootSegments = new(StringComparer.OrdinalIgnoreCase) { "_rels", "package", "__MACOSX" };
    private static readonly HashSet<string> SkippedRootFiles = new(StringComparer.OrdinalIgnoreCase) { "[Content_Types].xml", SignatureEntry };

    /// <summary>多节点插件包共享同步标记文件名（记录确认过的共享代次与摘要）。</summary>
    internal const string SyncedMarkerFileName = ".netpress-synced";

    // 解包目录根上由管线自己写的文件：包里带的同名条目不解，免得冒充安装元数据
    private static readonly HashSet<string> ReservedRootFiles = new(StringComparer.OrdinalIgnoreCase) { MetadataFileName, PackageCopyFileName, SyncedMarkerFileName };

    // 从地址下载的 HTTP 客户端：第一次用到时建，管线释放时一起释放
    private readonly Lock _httpGate = new();
    private readonly MarketplaceFeed _marketplace = new(options, time ?? TimeProvider.System, logger);
    private Func<IPEndPoint, bool>? _treatAsPublic;
    private HttpClient? _http;
    private bool _disposed;

    /// <summary>测试用：返回 <see langword="true"/> 的端点当作公网地址（本机起的测试服务器冒充外网，好测跳转到内网被拒）。</summary>
    internal Func<IPEndPoint, bool>? TreatAsPublic
    {
        get => _treatAsPublic;
        set
        {
            _treatAsPublic = value;
            _marketplace.TreatAsPublic = value;
        }
    }

    /// <summary>包文件大小上限（<c>Plugins:MaxPackageSize</c>）。</summary>
    public long MaxPackageSize => options.Value.MaxPackageSize;

    /// <summary>解包时的文件数上限（<c>Plugins:MaxPackageEntries</c>，缺省 20000）。</summary>
    public int MaxEntries => options.Value.MaxPackageEntries > 0 ? options.Value.MaxPackageEntries : DefaultMaxEntries;

    /// <summary>解开后的总大小上限（<c>Plugins:MaxExtractedSize</c>，缺省为包大小上限的 10 倍）。</summary>
    public long MaxExtractedSize => options.Value.MaxExtractedSize > 0 ? options.Value.MaxExtractedSize : options.Value.MaxPackageSize * 10;

    /// <summary>生效的插件源（包含显式配置的 <c>Plugins:Sources</c> 以及启用开关时的官方市场源）。</summary>
    /// <param name="name">只要这个名字的（大小写不限）；<see langword="null"/> 为全部。</param>
    /// <returns>生效源。</returns>
    public IReadOnlyList<PluginSourceOptions> Sources(string? name = null) =>
        options.Value.ResolveEffectiveSources(name);

    /// <summary>是否存在支持无关键词目录浏览的生效插件源（静态应用市场源）。</summary>
    /// <param name="name">只看这个名字的源；<see langword="null"/> 为全部。</param>
    /// <returns>存在可浏览源时为 <see langword="true"/>。</returns>
    public bool HasBrowseableSources(string? name = null) =>
        Sources(name).Any(static s => s.IsMarketplace);

    /// <summary>把包内容落到临时文件：边写边算 SHA-256、限大小；给了期望哈希就比对。</summary>
    /// <param name="content">包内容。</param>
    /// <param name="expectedSha256">期望的 SHA-256（十六进制，大小写不限）；空不比对。</param>
    /// <param name="source">来源名，记进结果。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>落盘的包；超限（<c>too-large</c>）或哈希不符（<c>hash</c>，带实际哈希）时 <see cref="SpooledPackage.Error"/> 不为空。调用方负责释放。</returns>
    public async Task<SpooledPackage> SpoolAsync(Stream content, string? expectedSha256 = null, string source = UploadSource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(source);
        var limit = MaxPackageSize;
        var temp = NewTempFile("upload");
        try
        {
            string? sha256 = null;
            long total = 0;
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            using (var hash = IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    total += read;
                    if (total > limit)
                    {
                        break;
                    }

                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }

                if (total <= limit)
                {
                    sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
                }
            }

            if (sha256 is null)
            {
                TryDeleteFile(temp);
                return SpooledPackage.Failed("too-large", $"包超过 {limit / 1024 / 1024} MB", source);
            }

            if (expectedSha256 is { Length: > 0 } expected && !string.Equals(expected.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(temp);
                return SpooledPackage.Failed("hash", $"包的 SHA-256 是 {sha256}，与期望的 {expected} 不一致", source, sha256);
            }

            return new SpooledPackage(temp, sha256, total, source, null, null);
        }
        catch
        {
            TryDeleteFile(temp);
            throw;
        }
    }

    /// <summary>
    /// 从源取包：依次问配置的源（或只问 <paramref name="sourceName"/>），第一个有这个包（及版本）的源下载到临时文件，再校验大小与期望哈希。
    /// 没给版本取最新稳定版，没有稳定版取最新预发布版。源不可用只记日志、试下一个。
    /// </summary>
    /// <param name="packageId">NuGet 包 ID。</param>
    /// <param name="version">版本；空为最新。</param>
    /// <param name="sourceName">只用这个源；空为全部。</param>
    /// <param name="expectedSha256">期望的 SHA-256。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>落盘的包（<see cref="SpooledPackage.Source"/> 为源名、<see cref="SpooledPackage.Version"/> 为选中的版本）；没配源为 <c>source</c>，哪个源都没有为 <c>not-found</c>。</returns>
    public async Task<SpooledPackage> FetchAsync(string packageId, string? version = null, string? sourceName = null, string? expectedSha256 = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var sources = Sources(sourceName);
        if (sources.Count == 0)
        {
            return SpooledPackage.Failed("source", sourceName is null ? "没有配置插件源（Plugins:Sources）" : $"没有名为 {sourceName} 的插件源", sourceName ?? "");
        }

        using var cache = new SourceCacheContext();
        var anyCheckedCleanly = false;
        MarketplaceFeedException? lastMarketplaceError = null;
        foreach (var source in sources)
        {
            if (source.IsMarketplace)
            {
                try
                {
                    var fetched = await _marketplace.FetchAsync(source, packageId, version, expectedSha256, cancellationToken);
                    if (fetched is not null)
                    {
                        return fetched;
                    }

                    anyCheckedCleanly = true;
                }
                catch (MarketplaceFeedException ex)
                {
                    PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
                    lastMarketplaceError = ex;
                }

                continue;
            }

            string? temp = null;
            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var finder = await repository.GetResourceAsync<FindPackageByIdResource>(cancellationToken);
                if (finder is null)
                {
                    continue;
                }

                var versions = (await finder.GetAllVersionsAsync(packageId, cache, NullLogger.Instance, cancellationToken)).ToList();
                if (versions.Count == 0)
                {
                    anyCheckedCleanly = true;
                    continue;
                }

                NuGetVersion chosen;
                if (version is { Length: > 0 })
                {
                    if (!NuGetVersion.TryParse(version, out var wanted) || !versions.Contains(wanted))
                    {
                        anyCheckedCleanly = true;
                        continue;
                    }

                    chosen = wanted;
                }
                else
                {
                    chosen = versions.Where(static v => !v.IsPrerelease).DefaultIfEmpty().Max() ?? versions.Max()!;
                }

                var safeId = string.Concat(packageId.Select(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
                temp = NewTempFile($"{safeId}.{chosen.ToNormalizedString()}");
                bool copied;
                try
                {
                    await using var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                    await using var limited = new BoundedWriteStream(file, MaxPackageSize);
                    copied = await finder.CopyNupkgToStreamAsync(packageId, chosen, limited, cache, NullLogger.Instance, cancellationToken);
                }
                catch (PackageSizeLimitException)
                {
                    return SpooledPackage.Failed("too-large", $"包超过 {MaxPackageSize / 1024 / 1024} MB", source.Name);
                }

                if (!copied)
                {
                    continue;   // 临时文件由 finally 删
                }

                var length = new FileInfo(temp).Length;

                string sha256;
                await using (var read = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous))
                {
                    sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(read, cancellationToken));
                }

                if (expectedSha256 is { Length: > 0 } expected && !string.Equals(expected.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return SpooledPackage.Failed("hash", $"包的 SHA-256 是 {sha256}，与期望的 {expected} 不一致", source.Name, sha256);
                }

                var spooled = new SpooledPackage(temp, sha256, length, source.Name, chosen.ToNormalizedString(), null);
                temp = null;
                return spooled;
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            }
            finally
            {
                if (temp is not null)
                {
                    TryDeleteFile(temp);
                }
            }
        }

        if (!anyCheckedCleanly && lastMarketplaceError is not null)
        {
            return SpooledPackage.Failed(lastMarketplaceError.ErrorCode, lastMarketplaceError.Message, sourceName ?? lastMarketplaceError.SourceName ?? "");
        }

        return SpooledPackage.Failed("not-found", version is null ? $"插件源里没有 {packageId}" : $"插件源里没有 {packageId} {version}", sourceName ?? "");
    }

    /// <summary>
    /// 从地址下载包（「从地址安装」，地址指向一个 .nupkg / .zip 静态文件）：只认绝对的 http / https 地址，去掉其中的用户信息，来源记成去掉用户信息的地址；
    /// 自己跟跳转（最多 <see cref="MaxRedirects"/> 次，不许从 https 跳到 http）。缺省不连本机与内网地址（<c>Plugins:AllowPrivatePackageUrls</c>）：
    /// 本机名（<c>localhost</c>、<c>*.localhost</c>）发请求前就挡掉，其余在建连接时按实际解析出的地址判断，每一跳都一样，跳转与 DNS 重绑定都挡得住；
    /// 也因此不走系统代理（走代理就核不了真正连的地址）。
    /// 整次下载限时 <c>Plugins:PackageDownloadTimeout</c>；声明的 Content-Length 超过大小上限就不下，包体经 <see cref="SpoolAsync"/> 落盘（大小上限、SHA-256、期望哈希）。
    /// </summary>
    /// <param name="url">包文件的地址。</param>
    /// <param name="expectedSha256">期望的 SHA-256（十六进制，大小写不限）；空不比对。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>
    /// 落盘的包（<see cref="SpooledPackage.Source"/> 为去掉用户信息的地址）；失败码 <c>url</c>（不是 http / https 的完整地址）、<c>private-address</c>（本机或内网地址）、
    /// <c>download</c>（状态码不成功、跳转太多或降级、网络错误、超时）、<c>too-large</c>、<c>hash</c>。调用方负责释放。
    /// </returns>
    public async Task<SpooledPackage> DownloadAsync(Uri url, string? expectedSha256 = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!IsHttpUrl(url))
        {
            return SpooledPackage.Failed("url", $"地址 {url.OriginalString} 不合法：只支持 http:// 或 https:// 开头的完整地址", url.OriginalString);
        }

        var source = UrlSource(url);
        var configured = options.Value.PackageDownloadTimeout;
        var timeout = configured <= TimeSpan.Zero ? DefaultDownloadTimeout : configured > MaxDownloadTimeout ? MaxDownloadTimeout : configured;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            var current = new Uri(RequestUrl(url));
            var redirects = 0;
            HttpResponseMessage? response = null;
            try
            {
                while (true)
                {
                    // 本机名先挡掉；IP 字面量与域名在连接时按（解析出的）地址判断（ConnectAsync）
                    if (!options.Value.AllowPrivatePackageUrls && DownloadConnection.IsLocalName(current.IdnHost))
                    {
                        return Refused(source, current.IdnHost);
                    }

                    using (var request = new HttpRequestMessage(HttpMethod.Get, current))
                    {
                        response = await Http().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                    }

                    if (!IsRedirect(response.StatusCode))
                    {
                        break;
                    }

                    // 跳转：每一跳都重新核对协议与地址（连接时还会按解析出的地址再核一遍）
                    var status = (int)response.StatusCode;
                    var location = response.Headers.Location;
                    response.Dispose();
                    response = null;
                    if (location is null)
                    {
                        return DownloadFailed(source, $"{UrlSource(current)} 返回了跳转（{status}），但没有给出 Location");
                    }

                    if (++redirects > MaxRedirects)
                    {
                        return DownloadFailed(source, $"跳转超过 {MaxRedirects} 次");
                    }

                    var next = location.IsAbsoluteUri ? location : new Uri(current, location);
                    if (!IsHttpUrl(next))
                    {
                        return DownloadFailed(source, $"跳转到了不支持的地址：{next.OriginalString}");
                    }

                    if (current.Scheme == Uri.UriSchemeHttps && next.Scheme == Uri.UriSchemeHttp)
                    {
                        return DownloadFailed(source, $"不允许从 https 跳转到 http（{UrlSource(next)}）");
                    }

                    current = new Uri(RequestUrl(next));
                }

                if (!response.IsSuccessStatusCode)
                {
                    return DownloadFailed(source, $"服务器返回 {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd());
                }

                if (response.Content.Headers.ContentLength is { } declared && declared > MaxPackageSize)
                {
                    return SpooledPackage.Failed("too-large", $"包超过 {MaxPackageSize / 1024 / 1024} MB（服务器声明 {declared} 字节）", source);
                }

                SpooledPackage spooled;
                await using (var body = await response.Content.ReadAsStreamAsync(limit.Token))
                {
                    spooled = await SpoolAsync(body, expectedSha256, source, limit.Token);
                }

                if (spooled.Succeeded)
                {
                    PackageLog.Downloaded(logger, source, spooled.Length, redirects);
                }

                return spooled;
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (AddressRefusedException ex)
        {
            return Refused(source, ex.Host);
        }
        catch (HttpRequestException ex) when (FindRefused(ex) is { } refused)
        {
            return Refused(source, refused.Host);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return DownloadFailed(source, ex.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return DownloadFailed(source, $"下载超时（超过 {timeout.TotalSeconds:0} 秒，Plugins:PackageDownloadTimeout）");
        }
    }

    /// <summary>
    /// 从地址安装时记的来源（进 <c>install.json</c>、审计日志与日志）：只留协议、主机、端口与路径——
    /// 用户信息、查询串（预签名下载地址的令牌在这里）与片段都不记。
    /// </summary>
    /// <param name="url">绝对地址。</param>
    /// <returns>地址。</returns>
    public static string UrlSource(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri ? url.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped) : url.OriginalString;
    }

    /// <summary>真正去请求的地址：去掉用户信息与片段，查询串留着（预签名地址要它）。</summary>
    private static string RequestUrl(Uri url) => url.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);

    /// <summary>来源（<see cref="InstalledPackageInfo.Source"/>）是不是一个地址，即从地址安装的包：没有源可以查更新。</summary>
    /// <param name="source">来源。</param>
    /// <returns>是地址为 <see langword="true"/>。</returns>
    public static bool IsUrlSource(string? source) =>
        source is not null && (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 本机或内网地址（从地址下载时缺省不连）：回环、0/8、10/8、100.64/10（运营商级 NAT）、169.254/16（链路本地）、172.16/12、192.168/16、多播与保留段（224/3 往上），
    /// IPv6 的未指定、回环、链路本地、站点本地、唯一本地（fc00::/7）、多播；IPv4 映射、IPv4 兼容与 NAT64（64:ff9b::/96）地址按里面的 IPv4 判断。
    /// </summary>
    /// <param name="address">地址。</param>
    /// <returns>是本机或内网地址为 <see langword="true"/>。</returns>
    public static bool IsPrivateAddress(IPAddress address) => DownloadConnection.IsPrivateAddress(address);

    /// <summary>释放从地址下载与市场访问用的 HTTP 客户端。宿主容器释放单例时调用，可重入。</summary>
    public void Dispose()
    {
        lock (_httpGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _http?.Dispose();
            _http = null;
        }

        _marketplace.Dispose();
    }

    /// <summary>
    /// 校验签名：没签名时只有 <c>RequireSignedPackages</c> 才报错（没有 nuspec 的普通 zip 也按没签名处理）；签了名就取主签名证书的指纹，
    /// 不在 <c>TrustedSigners</c>（非空时）里报错；证书链校验不过，要求签名时报错、否则警告。错误码一律 <c>signature</c>。
    /// </summary>
    /// <param name="packagePath">包文件。</param>
    /// <param name="findings">往这里加发现。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>签名信息；没签名或读不出为 <see langword="null"/>。</returns>
    public async Task<PluginSignatureInfo?> VerifySignatureAsync(string packagePath, ICollection<PluginAuditFinding> findings, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(findings);
        var settings = options.Value;
        try
        {
            // 先看有没有 NuGet 的签名条目：普通 zip（没有 nuspec）不进 NuGet 的读取器
            bool hasSignature;
            using (var zip = ZipFile.OpenRead(packagePath))
            {
                hasSignature = zip.GetEntry(SignatureEntry) is not null;
            }

            if (!hasSignature)
            {
                return Unsigned();
            }

            using var reader = new PackageArchiveReader(packagePath);
            if (!await reader.IsSignedAsync(cancellationToken))
            {
                return Unsigned();
            }

            var primary = await reader.GetPrimarySignatureAsync(cancellationToken);
            if (primary?.SignerInfo.Certificate is not { } certificate)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "包声明有签名，但读不到签名证书"));
                return null;
            }

            var integrityVerifier = new PackageSignatureVerifier([new IntegrityVerificationProvider()]);
            var integrityResult = await integrityVerifier.VerifySignaturesAsync(reader, SignedPackageVerifierSettings.GetVerifyCommandDefaultPolicy(), cancellationToken, Guid.NewGuid());
            if (!integrityResult.IsValid)
            {
                var reasons = integrityResult.Results.SelectMany(static r => r.Issues).Where(static i => i.Level == NuGet.Common.LogLevel.Error).Select(static i => i.Message);
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "包签名完整性校验失败：" + string.Join("；", reasons)));
                return null;
            }

            var fingerprint = Convert.ToHexStringLower(certificate.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256));
            var trusted = settings.TrustedSigners.Any(s => string.Equals(s.Replace(":", "", StringComparison.Ordinal), fingerprint, StringComparison.OrdinalIgnoreCase));
            var verifier = new PackageSignatureVerifier([new SignatureTrustAndValidityVerificationProvider()]);
            var chainValid = await VerifyChainAsync(reader, verifier, settings.RequireSignedPackages, findings, cancellationToken);

            if (settings.TrustedSigners.Count > 0 && !trusted)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", $"签名者 {certificate.Subject}（{fingerprint}）不在受信任发布者列表里"));
            }

            return new PluginSignatureInfo(certificate.Subject, fingerprint, primary.Timestamps.Count > 0 ? primary.Timestamps[0].GeneralizedTime : null, trusted, chainValid);
        }
        catch (Exception ex) when (ex is SignatureException or InvalidDataException or IOException or PackagingException)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "读取签名失败：" + ex.Message));
            return null;
        }

        PluginSignatureInfo? Unsigned()
        {
            if (settings.RequireSignedPackages)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "signature", "包没有签名，而 Plugins:RequireSignedPackages 要求签名"));
            }

            return null;
        }
    }

    internal static async Task<bool> VerifyChainAsync(ISignedPackageReader reader, IPackageSignatureVerifier verifier, bool required,
        ICollection<PluginAuditFinding> findings, CancellationToken cancellationToken)
    {
        string message;
        try
        {
            var result = await verifier.VerifySignaturesAsync(reader, SignedPackageVerifierSettings.GetVerifyCommandDefaultPolicy(), cancellationToken, Guid.NewGuid());
            if (result.IsValid)
                return true;
            var reasons = result.Results.SelectMany(static r => r.Issues).Where(static i => i.Level == NuGet.Common.LogLevel.Error).Select(static i => i.Message);
            message = "签名证书链校验未通过：" + string.Join("；", reasons);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException or SignatureException)
        {
            message = "无法校验证书链：" + ex.Message;
        }
        findings.Add(new PluginAuditFinding(required ? PluginAuditSeverity.Error : PluginAuditSeverity.Warning, "signature", message));
        return false;
    }

    /// <summary>读 nuspec 的 id、version、packageTypes 与标签；没有 nuspec（手工拼的 zip）或读不出返回 <see langword="null"/>。</summary>
    /// <param name="packagePath">包文件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>nuspec 摘要。</returns>
    public static async Task<PackageNuspec?> ReadNuspecAsync(string packagePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        try
        {
            using var reader = new PackageArchiveReader(packagePath);
            var nuspec = await reader.GetNuspecReaderAsync(cancellationToken);
            var identity = nuspec.GetIdentity();
            var tags = (nuspec.GetTags() ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return new PackageNuspec(identity.Id, identity.Version.ToNormalizedString(), [.. nuspec.GetPackageTypes().Select(static t => t.Name)], tags);
        }
        catch (Exception ex) when (ex is PackagingException or InvalidDataException or IOException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>包里的文件条目名（<c>/</c> 分隔，不含目录条目；含会被跳过的 NuGet 元数据条目，见 <see cref="IsSkipped"/>）。</summary>
    /// <param name="packagePath">包文件。</param>
    /// <returns>条目名。</returns>
    /// <exception cref="InvalidDataException">不是合法的 zip。</exception>
    public static IReadOnlyList<string> ListEntries(string packagePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        using var zip = ZipFile.OpenRead(packagePath);
        return [.. zip.Entries.Where(static e => e.Name.Length > 0).Select(static e => NormalizeEntry(e.FullName))];
    }

    /// <summary>解包时会跳过的条目：NuGet 的元数据（<c>_rels/</c>、<c>package/</c>、<c>[Content_Types].xml</c>、<c>.signature.p7s</c>、<c>*.nuspec</c>）与 macOS 压缩工具的 <c>__MACOSX/</c>。</summary>
    /// <param name="entryName">条目名。</param>
    /// <returns>跳过时为 <see langword="true"/>。</returns>
    public static bool IsSkipped(string entryName)
    {
        ArgumentNullException.ThrowIfNull(entryName);
        var name = NormalizeEntry(entryName);
        var slash = name.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0 && SkippedRootSegments.Contains(name[..slash]))
        {
            return true;
        }

        return SkippedRootFiles.Contains(name) || name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>全部（不跳过的）文件都在同一个顶级目录下时返回它（如 <c>my-theme/</c>，WordPress 式的主题 zip）；否则 <see langword="null"/>。</summary>
    /// <param name="entryNames">条目名（<see cref="ListEntries"/>）。</param>
    /// <returns>顶级目录前缀（带结尾的 <c>/</c>）。</returns>
    public static string? FindTopFolder(IEnumerable<string> entryNames)
    {
        ArgumentNullException.ThrowIfNull(entryNames);
        string? top = null;
        foreach (var raw in entryNames)
        {
            var name = NormalizeEntry(raw);
            if (name.EndsWith('/') || IsSkipped(name))
            {
                continue;
            }

            var slash = name.IndexOf('/', StringComparison.Ordinal);
            if (slash <= 0)
            {
                return null;   // 根上有文件
            }

            var segment = name[..(slash + 1)];
            if (top is null)
            {
                top = segment;
            }
            else if (!string.Equals(top, segment, StringComparison.Ordinal))
            {
                return null;
            }
        }

        return top;
    }

    /// <summary>找放着 <paramref name="assemblyFileName"/> 的 <c>lib/{tfm}/</c> 前缀（第一个匹配的）。</summary>
    /// <param name="entryNames">条目名（剥掉顶级目录之后的）。</param>
    /// <param name="assemblyFileName">程序集文件名（如 <c>Acme.Events.dll</c>）。</param>
    /// <returns>前缀（如 <c>lib/net10.0/</c>）；没有为 <see langword="null"/>。</returns>
    public static string? FindLibPrefix(IEnumerable<string> entryNames, string assemblyFileName)
    {
        ArgumentNullException.ThrowIfNull(entryNames);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyFileName);
        foreach (var raw in entryNames)
        {
            var name = NormalizeEntry(raw);
            if (!name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tfmEnd = name.IndexOf('/', 4);
            if (tfmEnd > 4 && tfmEnd == name.LastIndexOf('/') && string.Equals(name[(tfmEnd + 1)..], assemblyFileName, StringComparison.OrdinalIgnoreCase))
            {
                return name[..(tfmEnd + 1)];
            }
        }

        return null;
    }

    /// <summary>读包里一个文本条目（清单 <c>plugin.json</c> / <c>theme.json</c>）；条目名大小写不限，上限 1 MB。</summary>
    /// <param name="packagePath">包文件。</param>
    /// <param name="entryName">条目名（<c>/</c> 分隔）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容；没有这个条目为 <see langword="null"/>。</returns>
    /// <exception cref="InvalidDataException">不是合法的 zip，或条目超过 1 MB。</exception>
    public static async Task<string?> ReadEntryTextAsync(string packagePath, string entryName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryName);
        var wanted = NormalizeEntry(entryName);
        using var zip = ZipFile.OpenRead(packagePath);
        var entry = zip.Entries.FirstOrDefault(e => string.Equals(NormalizeEntry(e.FullName), wanted, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return null;
        }

        if (entry.Length > TextEntryLimit)
        {
            throw new InvalidDataException($"{entry.FullName} 超过 {TextEntryLimit / 1024 / 1024} MB");
        }

        await using var stream = await entry.OpenAsync(cancellationToken);
        using var buffer = new MemoryStream();
        if (await CopyLimitedAsync(stream, buffer, TextEntryLimit, cancellationToken) < 0)
        {
            throw new InvalidDataException($"{entry.FullName} 超过 {TextEntryLimit / 1024 / 1024} MB");
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length).TrimStart('﻿');
    }

    /// <summary>
    /// 通用的程序集审计：共享程序集（<see cref="SharedAssemblies"/>）的私有副本记警告并放进 <paramref name="sharedCopies"/>（解包时传给
    /// <see cref="PackageExtractOptions.Excluded"/>）；主程序集引用的 NetPress.Sdk 主版本必须与宿主相同且不高于宿主（错误 <c>sdk-version</c>）；
    /// 其余私有依赖按程序集名当包名查源的漏洞库（<paramref name="auditVulnerabilities"/> 且 <c>Plugins:AuditVulnerabilities</c>）。
    /// </summary>
    /// <param name="packagePath">包文件。</param>
    /// <param name="assemblyEntries">要审计的条目（通常是 <c>lib/{tfm}/</c> 下的全部文件；不是 .dll 的忽略）。</param>
    /// <param name="mainAssembly">主程序集文件名；<see langword="null"/> 不查 SDK 版本。</param>
    /// <param name="auditVulnerabilities">是否查漏洞库。</param>
    /// <param name="findings">往这里加发现。</param>
    /// <param name="sharedCopies">往这里加共享程序集副本的条目名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    public async Task AuditAssembliesAsync(string packagePath, IReadOnlyCollection<string> assemblyEntries, string? mainAssembly, bool auditVulnerabilities, ICollection<PluginAuditFinding> findings, ISet<string> sharedCopies, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(assemblyEntries);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(sharedCopies);
        var wanted = new HashSet<string>(assemblyEntries.Select(NormalizeEntry), StringComparer.Ordinal);

        // 共享程序集的私有副本：不解包，记警告（加载器也会忽略）
        foreach (var entry in wanted)
        {
            var name = Path.GetFileNameWithoutExtension(entry);
            if (entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && SharedAssemblies.IsShared(name))
            {
                sharedCopies.Add(entry);
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "shared-copy", $"包里带了共享程序集 {name} 的私有副本，已忽略（由宿主提供；用 NetPress.Plugin.Sdk 打包不会出现）"));
            }
        }

        // 主程序集引用的 SDK 版本，以及私有依赖的身份（给漏洞库查）
        var privateAssemblies = new List<(string Name, Version Version)>();
        using (var zip = ZipFile.OpenRead(packagePath))
        {
            foreach (var entry in zip.Entries)
            {
                var fullName = NormalizeEntry(entry.FullName);
                if (!wanted.Contains(fullName) || !fullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || sharedCopies.Contains(fullName))
                {
                    continue;
                }

                try
                {
                    using var stream = new MemoryStream();
                    await using (var source = await entry.OpenAsync(cancellationToken))
                    {
                        if (await CopyLimitedAsync(source, stream, MaxPackageSize, cancellationToken) < 0)
                        {
                            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "too-large", $"{fullName} 超过 {MaxPackageSize / 1024 / 1024} MB"));
                            continue;
                        }
                    }

                    stream.Position = 0;
                    using var pe = new PEReader(stream);
                    var metadata = pe.GetMetadataReader();
                    var definition = metadata.GetAssemblyDefinition();
                    var assemblyName = metadata.GetString(definition.Name);
                    foreach (var handle in metadata.AssemblyReferences)
                    {
                        var reference = metadata.GetAssemblyReference(handle);
                        var refName = metadata.GetString(reference.Name);
                        if (refName.StartsWith("NetPress.", StringComparison.Ordinal)
                            && !SharedAssemblies.IsShared(refName)
                            && !refName.EndsWith(".Contracts", StringComparison.Ordinal))
                        {
                            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "forbidden-reference", $"{fullName} 引用了 NetPress 内部程序集 {refName}（只允许引用 NetPress.Sdk、NetPress.UI 与 .Contracts）"));
                        }

                        if (mainAssembly is not null
                            && string.Equals(entry.Name, mainAssembly, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(refName, HostSdkName, StringComparison.Ordinal)
                            && (reference.Version.Major != HostSdkVersion.Major || reference.Version > HostSdkVersion))
                        {
                            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Error, "sdk-version", $"{mainAssembly} 编译时引用的 NetPress.Sdk {reference.Version} 与宿主的 {HostSdkVersion} 不兼容（主版本必须相同且不高于宿主）"));
                        }
                    }

                    if (mainAssembly is null || !string.Equals(entry.Name, mainAssembly, StringComparison.OrdinalIgnoreCase))
                    {
                        privateAssemblies.Add((assemblyName, definition.Version));
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or InvalidDataException)
                {
                    findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "layout", $"{fullName} 不是合法的 .NET 程序集：{ex.Message}"));
                }
            }
        }

        // 漏洞库（NuGet 源的 VulnerabilityInfo）：私有依赖按程序集名当包名查
        if (auditVulnerabilities && options.Value.AuditVulnerabilities && privateAssemblies.Count > 0)
        {
            await AuditVulnerabilitiesAsync(privateAssemblies, findings, cancellationToken);
        }
    }

    /// <summary>
    /// 安全解包到 <paramref name="target"/>：先解到同级的暂存目录（<c>.{目录名}.staging-{guid}</c>，点开头，目录扫描都跳过它），
    /// 写完（含 <see cref="PackageExtractOptions.Metadata"/>）再整体换上；目标已存在时先把旧目录挪开（<c>.{目录名}.old-{guid}</c>）再换、换完删旧的
    /// （删不掉的留着，下次解包同一父目录时再清）。条目路径越界（zip slip）、含 <c>:</c>、文件数或解开大小超限都整个作废，目标目录不动。
    /// </summary>
    /// <param name="packagePath">包文件。</param>
    /// <param name="target">目标目录（如 <c>{root}/{id}/{version}</c>）。</param>
    /// <param name="extract">选项。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>结果。</returns>
    public async Task<PackageExtractResult> ExtractAsync(string packagePath, string target, PackageExtractOptions? extract = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        extract ??= new PackageExtractOptions();
        target = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(target) ?? throw new ArgumentException("目标目录不能是根目录", nameof(target));
        var name = Path.GetFileName(target);
        Directory.CreateDirectory(parent);
        CleanupStale(parent, name);

        string? staging = Path.Combine(parent, $".{name}.staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        var stagingRoot = staging + Path.DirectorySeparatorChar;
        var files = 0;
        try
        {
            var maxEntries = MaxEntries;
            var maxSize = MaxExtractedSize;
            try
            {
                using var zip = ZipFile.OpenRead(packagePath);
                var entries = new List<(ZipArchiveEntry Entry, string Relative)>();
                long declared = 0;
                foreach (var entry in zip.Entries)
                {
                    if (entry.Name.Length == 0 || MapEntry(entry.FullName, extract) is not { } relative)
                    {
                        continue;
                    }

                    entries.Add((entry, relative));
                    declared += Math.Max(entry.Length, 0);
                    if (entries.Count > maxEntries)
                    {
                        return Failed(target, "too-large", $"包里的文件超过 {maxEntries} 个");
                    }
                }

                if (declared > maxSize)
                {
                    return Failed(target, "too-large", $"包解开后超过 {maxSize / 1024 / 1024} MB");
                }

                long written = 0;
                var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (entry, relative) in entries)
                {
                    if (relative.Contains(':', StringComparison.Ordinal) || HasDotOrDotDotSegment(relative))
                    {
                        return Failed(target, "layout", $"包里的路径 {entry.FullName} 不合法");
                    }

                    var destination = Path.GetFullPath(Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destination.StartsWith(stagingRoot, StringComparison.Ordinal))
                    {
                        return Failed(target, "layout", $"包里的路径 {entry.FullName} 跳出了目录");
                    }

                    var canonicalRelative = Path.GetRelativePath(staging, destination).Replace('\\', '/');
                    if (ReservedRootFiles.Contains(canonicalRelative) || !destinations.Add(destination))
                    {
                        return Failed(target, "layout", $"包里的路径 {entry.FullName} 冲突或不合法");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    await using (var source = await entry.OpenAsync(cancellationToken))
                    await using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                    {
                        // 条目头里的大小可能是假的：按实际写出的字节数算总量
                        var copied = await CopyLimitedAsync(source, output, maxSize - written, cancellationToken);
                        if (copied < 0)
                        {
                            return Failed(target, "too-large", $"包解开后超过 {maxSize / 1024 / 1024} MB");
                        }

                        written += copied;
                    }

                    TrySetLastWriteTime(destination, entry.LastWriteTime);
                    files++;
                }
            }
            catch (InvalidDataException ex)
            {
                return Failed(target, "layout", "不是合法的 zip / nupkg 包：" + ex.Message);
            }

            if (extract.Metadata is { } metadata)
            {
                await WriteMetadataAsync(staging, packagePath, metadata, cancellationToken);
            }

            // 换上：旧目录先挪开（Windows 上被占用的目录挪不动，这时什么都不改），再把暂存目录挪成目标
            var replaced = Directory.Exists(target);
            string? old = null;
            if (replaced)
            {
                old = Path.Combine(parent, $".{name}.old-{Guid.NewGuid():N}");
                try
                {
                    Directory.Move(target, old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Failed(target, "locked", $"{target} 正被占用，换不掉：{ex.Message}");
                }
            }

            try
            {
                Directory.Move(staging, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (old is not null)
                {
                    try
                    {
                        Directory.Move(old, target);
                    }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
                    {
                        PackageLog.CleanupFailed(logger, old, restore.Message);
                    }
                }

                return Failed(target, "locked", $"没法把解好的包换到 {target}：{ex.Message}");
            }

            staging = null;
            if (extract.Apply is { } apply)
            {
                var applied = false;
                try
                {
                    if (await apply() is { } error)
                    {
                        return new PackageExtractResult(false, target, false, 0, error);
                    }

                    applied = true;
                }
                finally
                {
                    if (!applied)
                    {
                        RestoreDirectory(target, old);
                    }
                }
            }

            if (old is not null)
            {
                TryDeleteDirectory(old);
            }

            PackageLog.Extracted(logger, target, files, replaced);
            return new PackageExtractResult(true, target, replaced, files, null);
        }
        finally
        {
            if (staging is not null)
            {
                TryDeleteDirectory(staging);
            }
        }
    }

    /// <summary>丢弃未提交的包，把解包前的版本目录恢复到正式路径。</summary>
    private void RestoreDirectory(string target, string? old)
    {
        var rejected = Path.Combine(Path.GetDirectoryName(target)!, $".{Path.GetFileName(target)}.rejected-{Guid.NewGuid():N}");
        try
        {
            if (Directory.Exists(target))
            {
                Directory.Move(target, rejected);
            }

            if (old is not null && Directory.Exists(old))
            {
                Directory.Move(old, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PackageLog.CleanupFailed(logger, target, ex.Message);
        }

        TryDeleteDirectory(rejected);
    }

    /// <summary>往解包目录里写包副本（<c>package.nupkg</c>）与安装元数据（<c>install.json</c>）。</summary>
    /// <param name="directory">解包目录。</param>
    /// <param name="packagePath">包文件。</param>
    /// <param name="info">元数据（<see cref="InstalledPackageInfo.Directory"/> 不写进文件）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>完成。</returns>
    public static async Task WriteMetadataAsync(string directory, string packagePath, InstalledPackageInfo info, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentNullException.ThrowIfNull(info);
        Directory.CreateDirectory(directory);
        File.Copy(packagePath, Path.Combine(directory, PackageCopyFileName), overwrite: true);
        await using var stream = new FileStream(Path.Combine(directory, MetadataFileName), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(stream, info, InstalledPackageJsonContext.Default.InstalledPackageInfo, cancellationToken);
    }

    /// <summary>读一个解包目录的 <c>install.json</c>。</summary>
    /// <param name="directory">解包目录。</param>
    /// <returns>元数据（<see cref="InstalledPackageInfo.Directory"/> 已填）；没有或坏了为 <see langword="null"/>（坏了记日志）。</returns>
    public InstalledPackageInfo? ReadMetadata(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var path = Path.Combine(directory, MetadataFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = File.OpenRead(path);
            if (JsonSerializer.Deserialize(stream, InstalledPackageJsonContext.Default.InstalledPackageInfo) is { } info)
            {
                info.Directory = Path.GetDirectoryName(path)!;
                return info;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            PluginLog.InstalledPluginInvalid(logger, path, ex.Message);
        }

        return null;
    }

    /// <summary>某个根下全部解包目录的安装元数据（递归找 <c>install.json</c>，跳过点开头的暂存与旧目录），按路径排序。</summary>
    /// <param name="root">根目录；空或不存在返回空。</param>
    /// <returns>元数据。</returns>
    public IReadOnlyList<InstalledPackageInfo> ReadInstalled(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return [];
        }

        var full = Path.GetFullPath(root);
        var list = new List<InstalledPackageInfo>();
        foreach (var metadata in Directory.EnumerateFiles(full, MetadataFileName, SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var directory = Path.GetDirectoryName(metadata)!;
            if (IsHiddenBelow(full, directory))
            {
                continue;
            }

            if (ReadMetadata(directory) is { } info)
            {
                list.Add(info);
            }
        }

        return list;
    }

    /// <summary>
    /// 在源里搜包。给了 <paramref name="packageType"/> 时：支持按 packageType 过滤的源（NuGet v3 搜索服务、本地目录）在源端过滤；
    /// 不支持的源搜完再按 <paramref name="tag"/> 后过滤（没给标签就不过滤）。只给 <paramref name="tag"/> 时一律按标签后过滤。
    /// </summary>
    /// <param name="query">关键词。</param>
    /// <param name="take">每个源最多几条（1–100）。</param>
    /// <param name="packageType">NuGet packageType（如 <see cref="ThemePackageType"/>）。</param>
    /// <param name="tag">标签（如 <see cref="ThemeTag"/>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包；源不可用的跳过（记日志）。</returns>
    public Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(string query, int take = 20, string? packageType = null, string? tag = null, CancellationToken cancellationToken = default) =>
        SearchAsync(query, take, packageType, tag, sourceName: null, category: null, cancellationToken);

    /// <summary>按指定源与可选分类搜索或浏览包（先按 <paramref name="sourceName"/> 过滤源再发起请求）。</summary>
    /// <param name="query">关键词（市场源允许为空串以浏览精选目录）。</param>
    /// <param name="take">每个源最多几条（1–100）。</param>
    /// <param name="packageType">NuGet packageType（如 <see cref="ThemePackageType"/>）。</param>
    /// <param name="tag">标签（如 <see cref="ThemeTag"/>）。</param>
    /// <param name="sourceName">只查询这个名字的源；空为全部生效源。</param>
    /// <param name="category">只保留指定分类（市场源按分类匹配，NuGet 源按标签回退匹配）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>包列表；源不可用的跳过（记日志）。</returns>
    public async Task<IReadOnlyList<PluginPackageInfo>> SearchAsync(
        string query,
        int take,
        string? packageType,
        string? tag,
        string? sourceName,
        string? category,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var results = new List<PluginPackageInfo>();
        foreach (var source in Sources(string.IsNullOrWhiteSpace(sourceName) ? null : sourceName.Trim()))
        {
            if (source.IsMarketplace)
            {
                try
                {
                    results.AddRange(await _marketplace.SearchAsync(source, query, take, packageType, tag, category, cancellationToken));
                }
                catch (MarketplaceFeedException ex)
                {
                    PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
                }

                continue;
            }

            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var search = await repository.GetResourceAsync<PackageSearchResource>(cancellationToken);
                if (search is null)
                {
                    continue;
                }

                var filter = new SearchFilter(includePrerelease: true);
                var filteredAtSource = false;
                if (packageType is { Length: > 0 } && search.SupportsPackageTypeFiltering)
                {
                    filter.PackageType = packageType;
                    filteredAtSource = true;
                }

                foreach (var package in await search.SearchAsync(query, filter, 0, Math.Clamp(take, 1, 100), NullLogger.Instance, cancellationToken))
                {
                    if (!filteredAtSource && tag is { Length: > 0 } && !HasTag(package.Tags, tag))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(category) && !HasTag(package.Tags, category.Trim()))
                    {
                        continue;
                    }

                    results.Add(new PluginPackageInfo(package.Identity.Id, package.Identity.Version.ToNormalizedString(), package.Title, package.Description, package.Authors, source.Name));
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            }
        }

        return results;
    }

    /// <summary>获取市场源声明的分类清单（按分类 ID 去重保序）。</summary>
    /// <param name="sourceName">只查询这个名字的源；空为全部生效市场源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>分类列表。</returns>
    public async Task<IReadOnlyList<MarketplaceCategoryInfo>> GetCategoriesAsync(string? sourceName = null, CancellationToken cancellationToken = default)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new List<MarketplaceCategoryInfo>();
        foreach (var source in Sources(string.IsNullOrWhiteSpace(sourceName) ? null : sourceName.Trim()).Where(static s => s.IsMarketplace))
        {
            try
            {
                foreach (var category in await _marketplace.GetCategoriesAsync(source, cancellationToken))
                {
                    if (seen.Add(category.Id))
                    {
                        categories.Add(category);
                    }
                }
            }
            catch (MarketplaceFeedException ex)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            }
        }

        return categories;
    }

    /// <summary>获取单个插件在指定市场源中的完整详情。</summary>
    /// <param name="sourceName">已注册的市场源名称。</param>
    /// <param name="packageId">插件 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>市场详情；源不是已注册市场源、源不可用或包不存在返回 <see langword="null"/>。</returns>
    public async Task<MarketplacePluginDetail?> GetMarketplaceDetailAsync(string sourceName, string packageId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var source = Sources(sourceName.Trim()).FirstOrDefault(static s => s.IsMarketplace);
        if (source is null)
        {
            return null;
        }

        try
        {
            return await _marketplace.GetDetailAsync(source, packageId.Trim(), cancellationToken);
        }
        catch (MarketplaceFeedException ex)
        {
            PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
            return null;
        }
    }

    /// <summary>列出源上某个包的全部版本（每个源每个版本一条，带源名）。</summary>
    /// <param name="packageId">包 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本列表；源不可用的跳过。</returns>
    public async Task<IReadOnlyList<PluginPackageInfo>> VersionsAsync(string packageId, CancellationToken cancellationToken = default) =>
        (await VersionsWithStatusAsync(packageId, cancellationToken: cancellationToken)).Versions;

    /// <summary>列出源上某个包的全部版本，并报告本次请求失败的源名。</summary>
    /// <param name="packageId">包 ID。</param>
    /// <param name="sourceName">只查询指定源；空为全部生效源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本列表与失败源名列表。</returns>
    public async Task<PackageVersionsResult> VersionsWithStatusAsync(string packageId, string? sourceName = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        var results = new List<PluginPackageInfo>();
        var failed = new List<string>();
        using var cache = new SourceCacheContext();
        foreach (var source in Sources(string.IsNullOrWhiteSpace(sourceName) ? null : sourceName.Trim()))
        {
            if (source.IsMarketplace)
            {
                try
                {
                    results.AddRange(await _marketplace.VersionsAsync(source, packageId, cancellationToken));
                }
                catch (MarketplaceFeedException ex)
                {
                    PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
                    failed.Add(source.Name);
                }

                continue;
            }

            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var finder = await repository.GetResourceAsync<FindPackageByIdResource>(cancellationToken);
                if (finder is null)
                {
                    continue;
                }

                foreach (var found in await finder.GetAllVersionsAsync(packageId, cache, NullLogger.Instance, cancellationToken))
                {
                    results.Add(new PluginPackageInfo(packageId, found.ToNormalizedString(), null, null, null, source.Name));
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                PluginLog.PluginSourceFailed(logger, source.Name, ex.Message);
                failed.Add(source.Name);
            }
        }

        return new PackageVersionsResult(results, failed);
    }

    /// <summary>尽力删一个目录（被占用就留着并记日志）。</summary>
    /// <param name="directory">目录。</param>
    /// <returns>删掉了（或本来就没有）为 <see langword="true"/>。</returns>
    public bool TryDeleteDirectory(string directory) => FileCleanup.TryDeleteDirectory(directory, logger);

    internal static void TryDeleteFile(string path) => FileCleanup.TryDeleteFile(path);

    private static bool HasDotOrDotDotSegment(string relative) =>
        relative.Split('/').Any(static segment => segment is "." or "..");

    private sealed class PackageSizeLimitException : Exception;

    private sealed class BoundedWriteStream(Stream inner, long maxBytes) : Stream
    {
        private long _written;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _written += count;
            if (_written > maxBytes)
                throw new PackageSizeLimitException();
            inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _written += buffer.Length;
            if (_written > maxBytes)
                throw new PackageSizeLimitException();
            await inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>条目名统一成 <c>/</c> 分隔（有的 Windows 压缩工具写反斜杠）。</summary>
    private static string NormalizeEntry(string fullName) => fullName.Replace('\\', '/');

    /// <summary>条目在解包目录里的相对路径；不解为 <see langword="null"/>。</summary>
    private static string? MapEntry(string fullName, PackageExtractOptions extract)
    {
        var original = NormalizeEntry(fullName);
        if (IsSkipped(original))
        {
            return null;
        }

        var name = original;
        if (extract.StripPrefix is { Length: > 0 } strip)
        {
            if (!name.StartsWith(strip, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            name = name[strip.Length..];
            if (name.Length == 0 || IsSkipped(name))
            {
                return null;
            }
        }

        if (extract.Excluded?.Contains(original) == true)
        {
            return null;
        }

        if (name.StartsWith("lib/", StringComparison.OrdinalIgnoreCase) && extract.LibPrefix is { Length: > 0 } lib)
        {
            if (!name.StartsWith(lib, StringComparison.OrdinalIgnoreCase))
            {
                return null;   // 别的目标框架
            }

            name = name[lib.Length..];
        }

        if (name.Length == 0 || name.EndsWith('/') || ReservedRootFiles.Contains(name))
        {
            return null;
        }

        return name;
    }

    /// <summary>按实际字节数限量复制；超过 <paramref name="limit"/> 返回 -1。</summary>
    private static async Task<long> CopyLimitedAsync(Stream source, Stream destination, long limit, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > limit)
            {
                return -1;
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return total;
    }

    private static void TrySetLastWriteTime(string path, DateTimeOffset time)
    {
        try
        {
            File.SetLastWriteTime(path, time.DateTime);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            // zip 里的时间可能不合法；不影响内容
        }
    }

    private static bool HasTag(string? tags, string tag) =>
        tags is not null && tags.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(tag, StringComparer.OrdinalIgnoreCase);

    /// <summary><paramref name="directory"/> 相对 <paramref name="root"/> 的某一段以点开头（暂存目录、旧目录）。</summary>
    private static bool IsHiddenBelow(string root, string directory)
    {
        var relative = Path.GetRelativePath(root, directory);
        return relative != "." && relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(static s => s.StartsWith('.') && s != "." && s != "..");
    }

    private static string NewTempFile(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), "netpress", "packages");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{prefix}.{Guid.NewGuid():N}.nupkg");
    }

    private static PackageExtractResult Failed(string target, string code, string message) =>
        new(false, target, false, 0, new PluginAuditFinding(PluginAuditSeverity.Error, code, message));

    private static bool IsHttpUrl(Uri url) =>
        url.IsAbsoluteUri && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps) && url.IdnHost.Length > 0;

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    /// <summary>连接时挡下的本机或内网地址：异常一路包在 <see cref="HttpRequestException"/> 里出来，<see cref="FindRefused"/> 认它。</summary>
    private static AddressRefusedException? FindRefused(Exception exception)
    {
        for (var current = exception.InnerException; current is not null; current = current.InnerException)
        {
            if (current is AddressRefusedException refused)
            {
                return refused;
            }
        }

        return null;
    }

    private SpooledPackage Refused(string source, string host)
    {
        PackageLog.DownloadRefused(logger, source, host);
        return SpooledPackage.Failed("private-address", $"{host} 是本机或内网地址（或解析到这样的地址），为防 SSRF 不从这里下载包；包确实放在内网时打开 Plugins:AllowPrivatePackageUrls", source);
    }

    private SpooledPackage DownloadFailed(string source, string message)
    {
        PackageLog.DownloadFailed(logger, source, message);
        return SpooledPackage.Failed("download", $"从 {source} 下载包失败：{message}", source);
    }

    /// <summary>从地址下载用的 HTTP 客户端（第一次用到时建）。</summary>
    private HttpClient Http()
    {
        lock (_httpGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_http is null)
            {
                // 自己跟跳转（每一跳都核对）；不走代理、不带 cookie；连接时核对实际解析出的地址
                var handler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false,
                    UseCookies = false,
                    ConnectCallback = ConnectAsync,
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                };
                var http = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
                http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetPress", NetPressVersion.Current.ToNormalizedString()));
                _http = http;
            }

            return _http;
        }
    }

    /// <summary>建连接：自己解析主机名，只连允许的地址（没打开 <c>AllowPrivatePackageUrls</c> 时剔掉本机与内网地址，一个不剩就拒绝）。</summary>
    private ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken) =>
        DownloadConnection.ConnectAsync(context, options.Value.AllowPrivatePackageUrls, TreatAsPublic, rejectMixed: false, cancellationToken);

    /// <summary>清掉上次没删成的旧目录（<c>.{name}.old-*</c>）；暂存目录可能正被并发的解包用着，不动。</summary>
    private void CleanupStale(string parent, string name)
    {
        try
        {
            foreach (var stale in Directory.EnumerateDirectories(parent, $".{name}.old-*"))
            {
                TryDeleteDirectory(stale);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PackageLog.CleanupFailed(logger, parent, ex.Message);
        }
    }

    private async Task AuditVulnerabilitiesAsync(List<(string Name, Version Version)> assemblies, ICollection<PluginAuditFinding> findings, CancellationToken cancellationToken)
    {
        var sources = Sources();
        if (sources.Count == 0)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Info, "audit-unavailable", "没有配置插件源，跳过漏洞库检查"));
            return;
        }

        var checkedAny = false;
        using var cache = new SourceCacheContext();
        foreach (var source in sources.Where(static s => !s.IsMarketplace))
        {
            try
            {
                var repository = Repository.Factory.GetCoreV3(source.Url);
                var resource = await repository.GetResourceAsync<IVulnerabilityInfoResource>(cancellationToken);
                if (resource is null)
                {
                    continue;
                }

                var info = await resource.GetVulnerabilityInfoAsync(cache, NullLogger.Instance, cancellationToken);
                if (info?.KnownVulnerabilities is not { } known)
                {
                    continue;
                }

                checkedAny = true;
                foreach (var (name, version) in assemblies)
                {
                    var nugetVersion = new NuGetVersion(version.Major, version.Minor, version.Build < 0 ? 0 : version.Build);
                    foreach (var page in known)
                    {
                        if (!page.TryGetValue(name, out var vulnerabilities))
                        {
                            continue;
                        }

                        foreach (var vulnerability in vulnerabilities.Where(v => v.Versions.Satisfies(nugetVersion)))
                        {
                            var severity = vulnerability.Severity is PackageVulnerabilitySeverity.High or PackageVulnerabilitySeverity.Critical ? PluginAuditSeverity.Error : PluginAuditSeverity.Warning;
                            findings.Add(new PluginAuditFinding(severity, "vulnerability", $"私有依赖 {name} {nugetVersion} 有已知漏洞（{vulnerability.Severity}）：{vulnerability.Url}"));
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is NuGetProtocolException or HttpRequestException or IOException or InvalidOperationException)
            {
                findings.Add(new PluginAuditFinding(PluginAuditSeverity.Warning, "audit-unavailable", $"插件源 {source.Name} 的漏洞库不可用：{ex.Message}"));
            }
        }

        if (!checkedAny)
        {
            findings.Add(new PluginAuditFinding(PluginAuditSeverity.Info, "audit-unavailable", "配置的插件源都不提供漏洞库，跳过漏洞检查"));
        }
    }
}
