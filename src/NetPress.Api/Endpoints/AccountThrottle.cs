using System.Net;

namespace NetPress.Api.Endpoints;

/// <summary>
/// 账户表单的限速（每个 Shell 一份单例，只在内存里）：同一来源地址十分钟内最多 5 次（找回密码与注册各一份额度，
/// 由 <see cref="ResetScope"/> / <see cref="RegisterScope"/> 分开），另外同一账号两分钟内只发一封重置信。
/// 超了的请求照常出页面，只是不发信、不建账号。时间全走 <see cref="TimeProvider"/>，测试里可以拨表。
/// </summary>
internal sealed class AccountThrottle
{
    /// <summary>找回密码的额度。</summary>
    public const string ResetScope = "reset";

    /// <summary>注册的额度。</summary>
    public const string RegisterScope = "register";

    /// <summary>登录限速额度。</summary>
    public const string LoginScope = "login";

    /// <summary>同一账号两封信之间至少隔这么久。</summary>
    public static readonly TimeSpan AccountInterval = TimeSpan.FromMinutes(2);

    /// <summary>同一来源地址的计数窗口。</summary>
    public static readonly TimeSpan AddressWindow = TimeSpan.FromMinutes(10);

    /// <summary>登录尝试窗口与上限（兼顾防爆破与自动化场景）。</summary>
    public static readonly TimeSpan LoginWindow = TimeSpan.FromMinutes(1);
    public const int LoginLimit = 20;

    /// <summary>一个窗口里同一来源地址最多几次申请。</summary>
    public const int AddressLimit = 5;

    /// <summary>定时清理的最小间隔，避免每次请求全表扫描。</summary>
    public static readonly TimeSpan PruneInterval = TimeSpan.FromSeconds(30);

    /// <summary>同一来源地址最多保留的活跃限速桶数（防止单 IP 随机用户名爆内存）。</summary>
    public const int MaxBucketsPerAddress = 64;

    /// <summary>全局最多保留的活跃限速桶数。</summary>
    public const int MaxBuckets = 10_000;

    /// <summary>全局最多保留的账号重置信限速记录数。</summary>
    public const int MaxAccountEntries = 10_000;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, AddressBucket> _addresses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _bucketsByIp = new(StringComparer.Ordinal);
    private readonly Dictionary<long, DateTimeOffset> _accounts = new();
    private readonly TimeProvider _time;
    private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;

    /// <summary>创建。</summary>
    /// <param name="time">时钟。</param>
    public AccountThrottle(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
    }

    /// <summary>记一次来自某个地址的申请；窗口里已经满了就返回假（不再往下做）。</summary>
    /// <param name="address">来源地址；内存请求与代理后面取不到时按同一个桶算。</param>
    /// <param name="scope">哪种表单的额度（<see cref="ResetScope"/> / <see cref="RegisterScope"/>）。</param>
    /// <param name="limit">时间窗口内允许的最大次数。</param>
    /// <param name="window">限速统计窗口；为空时使用 <see cref="AddressWindow"/>。</param>
    /// <returns>可以继续为真。</returns>
    public bool TryAddress(IPAddress? address, string scope, int limit = AddressLimit, TimeSpan? window = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(scope);
        // 双栈监听时同一来源会是 ::ffff:a.b.c.d：归一后再分桶（反向代理后面由宿主的转发头中间件先换成真实来源）
        var ipKey = Kernel.Http.ClientAddresses.Normalize(address) ?? "-";
        var key = scope + "|" + ipKey;
        var now = _time.GetUtcNow();
        var effectiveWindow = window ?? AddressWindow;
        lock (_gate)
        {
            MaybePrune(now);
            if (_addresses.TryGetValue(key, out var bucket))
            {
                bucket.Hits.RemoveAll(t => now - t >= effectiveWindow);
                if (bucket.Hits.Count >= limit)
                {
                    return false;
                }

                bucket.Hits.Add(now);
                return true;
            }

            if (_addresses.Count >= MaxBuckets || _bucketsByIp.GetValueOrDefault(ipKey) >= MaxBucketsPerAddress)
            {
                Prune(now);
                if (_addresses.Count >= MaxBuckets || _bucketsByIp.GetValueOrDefault(ipKey) >= MaxBucketsPerAddress)
                {
                    return false;
                }
            }

            _addresses[key] = new AddressBucket(ipKey, effectiveWindow, [now]);
            _bucketsByIp[ipKey] = _bucketsByIp.GetValueOrDefault(ipKey) + 1;
            return true;
        }
    }

    /// <summary>登录突发限速：同一来源 + 用户名每分钟最多 <see cref="LoginLimit"/> 次。</summary>
    public bool TryLogin(IPAddress? address, string userName) =>
        TryAddress(address, LoginScope + "|" + userName.Trim().ToLowerInvariant(), LoginLimit, LoginWindow);

    /// <summary>记一次给某个账号发重置信；离上一封不到两分钟就返回假（不发）。</summary>
    /// <param name="id">用户 ID。</param>
    /// <returns>可以发为真。</returns>
    public bool TryAccount(long id)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            MaybePrune(now);
            if (_accounts.TryGetValue(id, out var last))
            {
                if (now - last < AccountInterval)
                {
                    return false;
                }

                _accounts[id] = now;
                return true;
            }

            if (_accounts.Count >= MaxAccountEntries)
            {
                Prune(now);
                if (_accounts.Count >= MaxAccountEntries)
                {
                    return false;
                }
            }

            _accounts[id] = now;
            return true;
        }
    }

    private void MaybePrune(DateTimeOffset now)
    {
        if (now - _lastPrune >= PruneInterval || now < _lastPrune)
        {
            Prune(now);
        }
    }

    private void Prune(DateTimeOffset now)
    {
        _lastPrune = now;
        foreach (var (key, bucket) in _addresses)
        {
            bucket.Hits.RemoveAll(hit => now - hit >= bucket.Window);
            if (bucket.Hits.Count == 0)
            {
                _addresses.Remove(key);
                if (_bucketsByIp.TryGetValue(bucket.IpKey, out var count))
                {
                    if (count <= 1)
                    {
                        _bucketsByIp.Remove(bucket.IpKey);
                    }
                    else
                    {
                        _bucketsByIp[bucket.IpKey] = count - 1;
                    }
                }
            }
        }

        foreach (var (id, last) in _accounts)
        {
            if (now - last >= AccountInterval)
            {
                _accounts.Remove(id);
            }
        }
    }

    private sealed record AddressBucket(string IpKey, TimeSpan Window, List<DateTimeOffset> Hits);
}
