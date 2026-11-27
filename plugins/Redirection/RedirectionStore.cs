using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NetPress.Caching;
using NetPress.Plugins.Redirection.Data;
using NetPress.Sites;

namespace NetPress.Plugins.Redirection;

internal sealed record CompiledRule(RedirectRule Rule, Regex? Pattern);

/// <summary>缓存仅持有只读规则与预编译正则；每次匹配重新计算身份、头部和条件。</summary>
internal sealed record RuleIndex(RedirectionSettings Settings, long SettingsVersion, ImmutableDictionary<string, ImmutableArray<CompiledRule>> Exact, ImmutableArray<CompiledRule> Regex);

internal sealed class RedirectionCacheMode(TimeProvider clock, IPublicOutputRevision? revision = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _bypassUntilTicks;
    private long _epoch;
    private CachedIndex? _cached;

    public bool IsBypassed => clock.GetUtcNow().UtcTicks < Volatile.Read(ref _bypassUntilTicks);

    public void Update(bool objectCacheEnabled) =>
        Volatile.Write(ref _bypassUntilTicks, objectCacheEnabled ? 0 : clock.GetUtcNow().AddSeconds(5).UtcTicks);

    public void Reset() => Volatile.Write(ref _bypassUntilTicks, 0);

    public void Invalidate()
    {
        Interlocked.Increment(ref _epoch);
        Volatile.Write(ref _cached, null);
        Reset();
    }

    public async ValueTask<RuleIndex> GetOrCreateAsync(Func<CancellationToken, ValueTask<RuleIndex>> build, CancellationToken ct)
    {
        if (IsBypassed)
            return await build(ct);

        var now = clock.GetUtcNow().UtcTicks;
        var epoch = Volatile.Read(ref _epoch);
        long? immediateRevision = revision is not null ? (await revision.ReadAsync(ct)).ImmediateRevision : null;
        var snapshot = Volatile.Read(ref _cached);
        if (snapshot is not null && snapshot.Epoch == epoch && snapshot.ImmediateRevision == immediateRevision && now < snapshot.ExpiresAtUtcTicks)
            return snapshot.Index;

        await _gate.WaitAsync(ct);
        try
        {
            now = clock.GetUtcNow().UtcTicks;
            epoch = Volatile.Read(ref _epoch);
            immediateRevision = revision is not null ? (await revision.ReadAsync(ct)).ImmediateRevision : null;
            snapshot = Volatile.Read(ref _cached);
            if (snapshot is not null && snapshot.Epoch == epoch && snapshot.ImmediateRevision == immediateRevision && now < snapshot.ExpiresAtUtcTicks)
                return snapshot.Index;

            var built = await build(ct);
            if (!built.Settings.ObjectCache)
            {
                Update(false);
                Volatile.Write(ref _cached, null);
                return built;
            }

            if (Volatile.Read(ref _epoch) == epoch)
            {
                Volatile.Write(ref _cached, new CachedIndex(built, epoch, immediateRevision, clock.GetUtcNow().AddSeconds(30).UtcTicks));
            }
            return built;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private sealed record CachedIndex(RuleIndex Index, long Epoch, long? ImmediateRevision, long ExpiresAtUtcTicks);
}

/// <summary>规则管理、分页与原子统计；不引用任何宿主实现程序集。</summary>
internal sealed class RedirectionStore(RedirectionDbContext db, RedirectionCacheMode cacheMode, TimeProvider clock, ISiteInfo site)
{
    public void Invalidate() => cacheMode.Invalidate();

    public async Task<RedirectionSettings> SettingsAsync(CancellationToken ct)
    {
        var row = await db.Configuration.AsNoTracking().SingleAsync(static x => x.Id == 1, ct);
        var settings = JsonSerializer.Deserialize(row.Value, RedirectionJson.Default.RedirectionSettings) ?? new();
        settings.Version = row.Version;
        if (settings.MonitorGroupId == 0)
            settings.MonitorGroupId = await db.Groups.Where(static x => x.Module == 1).OrderByDescending(static x => x.Name == "Modified Posts").ThenBy(static x => x.Position).Select(static x => x.Id).FirstOrDefaultAsync(ct);
        return settings;
    }

    public async Task<RedirectionSettings> SaveSettingsAsync(RedirectionSettings settings, CancellationToken ct)
    {
        RuleValidation.Settings(settings);
        var row = await db.Configuration.SingleAsync(static x => x.Id == 1, ct);
        if (row.Version != settings.Version)
            throw RuleValidation.Conflict();
        if (settings.MonitorGroupId != 0 && !await db.Groups.AnyAsync(x => x.Id == settings.MonitorGroupId && x.Module == 1, ct))
            RuleValidation.Invalid("monitorGroupId", "Choose an existing native group for URL monitoring.");
        row.Version++;
        settings.Version = row.Version;
        row.Value = JsonSerializer.Serialize(settings, RedirectionJson.Default.RedirectionSettings);
        await SaveAsync(ct);
        Invalidate();
        return settings;
    }

    public ValueTask<RuleIndex> IndexAsync(CancellationToken ct) =>
        cacheMode.GetOrCreateAsync(BuildIndexAsync, ct);

    private async ValueTask<RuleIndex> BuildIndexAsync(CancellationToken token)
    {
        var settings = await SettingsAsync(token);
        cacheMode.Update(settings.ObjectCache);
        var active = db.Groups.Where(static x => x.Enabled && x.Module == 1).Select(static x => x.Id);
        var rows = await db.Rules.AsNoTracking().Where(x => x.Enabled && active.Contains(x.GroupId)).OrderBy(static x => x.Position).ThenBy(static x => x.Id).ToListAsync(token);
        var exact = rows.Where(static x => !x.IsRegex).GroupBy(static x => x.SourceKey, StringComparer.Ordinal)
            .ToImmutableDictionary(static group => group.Key, static group => group.Select(static row => new CompiledRule(ToRule(row), null)).ToImmutableArray(), StringComparer.Ordinal);
        var regex = rows.Where(static x => x.IsRegex).Select(static row =>
        {
            var rule = ToRule(row);
            return new CompiledRule(rule, UrlMatching.TryBuildRegex(rule));
        }).ToImmutableArray();
        return new RuleIndex(settings, settings.Version, exact, regex);
    }

    public async Task<RedirectRule> RuleAsync(long id, CancellationToken ct) => ToRule(await db.Rules.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw RuleValidation.Missing());

    public async Task<TablePage<RedirectRule>> RulesAsync(TableQuery query, CancellationToken ct)
    {
        Normalize(query);
        var rows = FilterRules(query);
        var total = await rows.CountAsync(ct);
        var sorted = query.Sort switch
        {
            "url" => query.Descending ? rows.OrderByDescending(static x => x.Url) : rows.OrderBy(static x => x.Url),
            "title" => query.Descending ? rows.OrderByDescending(static x => x.Title) : rows.OrderBy(static x => x.Title),
            "position" => query.Descending ? rows.OrderByDescending(static x => x.Position) : rows.OrderBy(static x => x.Position),
            "hits" => query.Descending ? rows.OrderByDescending(static x => x.Hits) : rows.OrderBy(static x => x.Hits),
            "lastAccess" => query.Descending ? rows.OrderByDescending(static x => x.LastAccess) : rows.OrderBy(static x => x.LastAccess),
            _ => query.Descending ? rows.OrderByDescending(static x => x.Id) : rows.OrderBy(static x => x.Id),
        };
        return new((await sorted.ThenBy(static x => x.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct)).Select(ToRule).ToArray(), total, query.Page, query.PageSize);
    }

    public async Task<RedirectRule> SaveRuleAsync(RedirectRule rule, long id, CancellationToken ct, long? managedContentId = null, string managedSuffix = "", string? sourceHost = null)
    {
        if (id == 0 && string.IsNullOrWhiteSpace(rule.Url))
        {
            var template = (await SettingsAsync(ct)).AutoTarget;
            var unique = RandomNumberGenerator.GetInt32(1, int.MaxValue);
            rule.Url = template.Replace("$dec$", unique.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("$hex$", unique.ToString("x", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            if (await db.Rules.AnyAsync(row => row.Url == rule.Url, ct))
                RuleValidation.Invalid("url", "The generated source URL already exists. Use $dec$ or $hex$ in the automatic source URL.");
        }
        RuleValidation.Rule(rule, sourceHost ?? (Uri.TryCreate(site.Current.Url, UriKind.Absolute, out var origin) ? origin.Host : null));
        if (rule.GroupId == 0)
            rule.GroupId = await db.Groups.OrderBy(static x => x.Position).Select(static x => x.Id).FirstOrDefaultAsync(ct);
        if (!await db.Groups.AnyAsync(x => x.Id == rule.GroupId, ct))
            RuleValidation.Invalid("groupId", "Choose an existing group.");
        var row = id == 0 ? new RuleRow() : await db.Rules.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw RuleValidation.Missing();
        if (id != 0 && row.Version != rule.Version)
            throw RuleValidation.Conflict();
        if (id == 0)
            db.Rules.Add(row);
        else
            row.Version++;
        row.Url = rule.Url;
        row.Title = rule.Title;
        row.Targets = rule.Target + "\n" + rule.UnmatchedTarget;
        row.Code = rule.Code;
        row.IsRegex = rule.Regex;
        row.MatchType = rule.Match;
        row.ActionType = rule.Action;
        row.SourceKey = RuleValidation.SourceKey(rule.Url);
        row.GroupId = rule.GroupId;
        row.ManagedContentId = managedContentId;
        row.ManagedSuffix = managedContentId is null ? "" : managedSuffix;
        row.Position = rule.Position;
        row.Enabled = rule.Enabled;
        row.Definition = JsonSerializer.Serialize(rule, RedirectionJson.Default.RedirectRule);
        await SaveAsync(ct);
        Invalidate();
        return ToRule(row);
    }

    public async Task<int> BulkRulesAsync(BulkRequest request, CancellationToken ct)
    {
        var rows = Select(FilterRules(request.Query), request);
        int count;
        switch (request.Action)
        {
            case "delete":
                count = await rows.ExecuteDeleteAsync(ct);
                break;
            case "enable":
            case "disable":
                var enabled = request.Action == "enable";
                count = await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.Enabled, enabled).SetProperty(static x => x.Version, static x => x.Version + 1), ct);
                break;
            case "reset":
                count = await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.Hits, 0L).SetProperty(static x => x.LastAccess, (DateTime?)null), ct);
                break;
            case "move":
                var group = request.GroupId ?? 0;
                if (!await db.Groups.AnyAsync(x => x.Id == group, ct))
                    RuleValidation.Invalid("groupId", "Choose an existing group.");
                count = await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.GroupId, group).SetProperty(static x => x.Version, static x => x.Version + 1), ct);
                break;
            case "duplicate":
                var copies = await rows.Take(10001).ToListAsync(ct);
                if (copies.Count > 10000)
                    RuleValidation.Invalid("ids", "Select no more than 10000 rules to duplicate.");
                await using (var transaction = await db.Database.BeginTransactionAsync(ct))
                {
                    foreach (var original in copies)
                    {
                        var copy = ToRule(original);
                        copy.Id = 0;
                        copy.Version = 0;
                        await SaveRuleAsync(copy, 0, ct);
                    }
                    await transaction.CommitAsync(ct);
                }
                count = copies.Count;
                break;
            default:
                throw new RedirectionException("redirection.action", "Choose a valid bulk action.");
        }
        Invalidate();
        return count;
    }

    public async Task<TablePage<RedirectGroup>> GroupsAsync(TableQuery query, CancellationToken ct)
    {
        Normalize(query);
        var rows = FilterGroups(query);
        var count = await rows.CountAsync(ct);
        var sorted = query.Sort switch
        {
            "name" => query.Descending ? rows.OrderByDescending(static x => x.Name) : rows.OrderBy(static x => x.Name),
            "position" => query.Descending ? rows.OrderByDescending(static x => x.Position) : rows.OrderBy(static x => x.Position),
            _ => query.Descending ? rows.OrderByDescending(static x => x.Id) : rows.OrderBy(static x => x.Id),
        };
        var items = await sorted.ThenBy(static x => x.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)
            .Select(x => new RedirectGroup { Id = x.Id, Version = x.Version, Name = x.Name, Module = x.Module, Enabled = x.Enabled, Position = x.Position, Count = db.Rules.Count(rule => rule.GroupId == x.Id) }).ToListAsync(ct);
        return new(items, count, query.Page, query.PageSize);
    }

    public async Task<RedirectGroup> SaveGroupAsync(RedirectGroup group, long id, CancellationToken ct)
    {
        RuleValidation.Group(group);
        var row = id == 0 ? new GroupRow() : await db.Groups.SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw RuleValidation.Missing();
        if (id != 0 && row.Version != group.Version)
            throw RuleValidation.Conflict();
        if (id == 0)
            db.Groups.Add(row);
        else
            row.Version++;
        row.Name = group.Name;
        row.Module = group.Module;
        row.Enabled = group.Enabled;
        row.Position = group.Position;
        await SaveAsync(ct);
        Invalidate();
        return new RedirectGroup { Id = row.Id, Version = row.Version, Name = row.Name, Module = row.Module, Enabled = row.Enabled, Position = row.Position, Count = await db.Rules.CountAsync(x => x.GroupId == row.Id, ct) };
    }

    public async Task<int> BulkGroupsAsync(BulkRequest request, CancellationToken ct)
    {
        ValidateSelection(request);
        var rows = FilterGroups(request.Query);
        if (!request.AllMatching)
            rows = rows.Where(x => request.Ids.Contains(x.Id));
        var count = request.Action switch
        {
            "delete" => await rows.ExecuteDeleteAsync(ct),
            "enable" => await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.Enabled, true).SetProperty(static x => x.Version, static x => x.Version + 1), ct),
            "disable" => await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.Enabled, false).SetProperty(static x => x.Version, static x => x.Version + 1), ct),
            _ => throw new RedirectionException("redirection.action", "Choose a valid bulk action."),
        };
        Invalidate();
        return count;
    }

    public async Task<TablePage<RedirectLog>> LogsAsync(string kind, TableQuery query, CancellationToken ct)
    {
        Normalize(query);
        var rows = FilterLogs(kind, query);
        if (query.GroupBy.Length > 0)
        {
            var groups = rows.GroupBy(x => query.GroupBy == "url" ? x.Url : query.GroupBy == "agent" ? x.Agent : x.Ip)
                .Select(static g => new LogAggregate { Key = g.Key, Id = g.Max(static x => x.Id), Count = g.Count(), Date = g.Max(static x => x.CreatedAt) });
            var total = await groups.CountAsync(ct);
            var ordered = query.Sort switch
            {
                "count" => query.Descending ? groups.OrderByDescending(static x => x.Count) : groups.OrderBy(static x => x.Count),
                "url" or "agent" or "ip" => query.Descending ? groups.OrderByDescending(static x => x.Key) : groups.OrderBy(static x => x.Key),
                _ => query.Descending ? groups.OrderByDescending(static x => x.Date) : groups.OrderBy(static x => x.Date),
            };
            var slice = await ordered.ThenBy(static x => x.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct);
            var ids = slice.Select(static x => x.Id).ToArray();
            var items = (await rows.Where(x => ids.Contains(x.Id)).ToListAsync(ct)).ToDictionary(static x => x.Id, ToLog);
            var logs = new List<RedirectLog>(slice.Count);
            foreach (var group in slice)
            {
                if (!items.TryGetValue(group.Id, out var row))
                    continue;
                row.Count = group.Count;
                row.CreatedAt = Utc(group.Date);
                logs.Add(row);
            }
            return new([.. logs], total, query.Page, query.PageSize);
        }
        var count = await rows.CountAsync(ct);
        var sorted = query.Sort switch
        {
            "url" => query.Descending ? rows.OrderByDescending(static x => x.Url) : rows.OrderBy(static x => x.Url),
            "agent" => query.Descending ? rows.OrderByDescending(static x => x.Agent) : rows.OrderBy(static x => x.Agent),
            "ip" => query.Descending ? rows.OrderByDescending(static x => x.Ip) : rows.OrderBy(static x => x.Ip),
            _ => query.Descending ? rows.OrderByDescending(static x => x.CreatedAt) : rows.OrderBy(static x => x.CreatedAt),
        };
        return new((await sorted.ThenByDescending(static x => x.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(ct)).Select(ToLog).ToArray(), count, query.Page, query.PageSize);
    }

    public async Task<int> BulkLogsAsync(string kind, BulkRequest request, CancellationToken ct)
    {
        ValidateSelection(request);
        var rows = FilterLogs(kind, request.Query);
        if (!request.AllMatching)
        {
            var selected = rows.Where(x => request.Ids.Contains(x.Id));
            if (request.Query.GroupBy.Length == 0)
            {
                rows = selected;
            }
            else
            {
                // 先读取受当前筛选约束的组键，避免 MySQL 对 DELETE 目标表自查询的限制。
                var keys = await selected.Select(x => request.Query.GroupBy == "url" ? x.Url : request.Query.GroupBy == "agent" ? x.Agent : x.Ip).Distinct().ToArrayAsync(ct);
                rows = request.Query.GroupBy switch
                {
                    "url" => rows.Where(x => keys.Contains(x.Url)),
                    "agent" => rows.Where(x => keys.Contains(x.Agent)),
                    _ => rows.Where(x => keys.Contains(x.Ip)),
                };
            }
        }
        if (request.Action == "delete")
            return await rows.ExecuteDeleteAsync(ct);
        if (request.Action is not ("ignore" or "redirect" or "block") || kind != "404" ||
            request.Action == "block" && request.Query.GroupBy != "ip" || request.Action == "ignore" && request.Query.GroupBy is "ip" or "agent")
        {
            throw new RedirectionException("redirection.action", "Choose a valid bulk action.");
        }
        if (request.Query.GroupBy is "ip" or "agent")
            return await CreateConditionalRulesAsync(rows, request, ct);
        var urls = await rows.Select(static x => x.Url).Distinct().Take(10001).ToListAsync(ct);
        if (urls.Count > 10000)
            RuleValidation.Invalid("ids", "Select no more than 10000 URLs.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var settings = await SettingsAsync(ct);
        foreach (var url in urls)
        {
            var rule = request.Rule is null ? new RedirectRule
            {
                Target = request.Target,
                GroupId = request.GroupId ?? 0,
                Regex = settings.DefaultRegex,
                IgnoreCase = settings.DefaultIgnoreCase,
                IgnoreSlash = settings.DefaultIgnoreSlash,
                Query = settings.DefaultQuery,
            } : CloneRule(request.Rule);
            rule.Url = urls.Count == 1 && rule.Url.Length > 0 ? rule.Url : url;
            if (request.Action == "ignore")
            {
                rule.Action = "nothing";
                rule.ExcludeLogs = true;
            }
            await SaveRuleAsync(rule, 0, ct);
        }
        if (request.DeleteLogs)
            await rows.ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        Invalidate();
        return urls.Count;
    }

    private async Task<int> CreateConditionalRulesAsync(IQueryable<LogRow> rows, BulkRequest request, CancellationToken ct)
    {
        var ip = request.Query.GroupBy == "ip";
        var selected = ip
            ? await rows.Select(static x => new { Value = x.Ip, x.IpAnonymized }).Distinct().Take(10001).ToListAsync(ct)
            : await rows.Select(static x => new { Value = x.Agent, IpAnonymized = (bool?)false }).Distinct().Take(10001).ToListAsync(ct);
        if (selected.Count > 10000)
            RuleValidation.Invalid("ids", "Select no more than 10000 conditions.");
        var conditions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selected)
        {
            if (string.IsNullOrWhiteSpace(item.Value))
                RuleValidation.Invalid("ids", "Empty IP addresses or user agents cannot create a condition.");
            var condition = item.Value;
            if (ip)
            {
                if (item.IpAnonymized is null)
                    RuleValidation.Invalid("ids", "These logs do not record whether the IP was anonymized. Review the address and create an IP rule manually.");
                if (!IPAddress.TryParse(item.Value, out var address))
                    RuleValidation.Invalid("ids", "Choose logs with a valid IP address.");
                condition = address!.ToString();
                if (item.IpAnonymized == true)
                    condition += address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? "/24" : "/64";
            }
            conditions.Add(condition);
        }
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var condition in conditions)
        {
            var rule = request.Rule is null ? new RedirectRule { Target = request.Target, GroupId = request.GroupId ?? 0 } : CloneRule(request.Rule);
            rule.Url = "^/.*$";
            rule.Regex = true;
            rule.Match = ip ? "ip" : "agent";
            rule.Condition = new RuleCondition { Value = condition };
            if (request.Action == "block")
            {
                rule.Target = "";
                rule.Action = "error";
                rule.Code = 403;
            }
            await SaveRuleAsync(rule, 0, ct);
        }
        if (request.DeleteLogs)
            await rows.ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return conditions.Count;
    }

    private static RedirectRule CloneRule(RedirectRule rule) => JsonSerializer.Deserialize(JsonSerializer.Serialize(rule, RedirectionJson.Default.RedirectRule), RedirectionJson.Default.RedirectRule)!;

    public Task RecordAsync(RedirectRule? rule, LogRow? log, RedirectionSettings settings, CancellationToken ct) =>
        RecordAsync(rule is null ? [] : [rule], log, settings, ct);

    public async Task RecordAsync(IReadOnlyList<RedirectRule> rules, LogRow? log, RedirectionSettings settings, CancellationToken ct)
    {
        var trackStats = rules.Count > 0 && (settings.TrackHits || settings.TrackLastAccess);
        if (!trackStats && log is null)
            return;

        var now = clock.GetUtcNow().UtcDateTime;
        var needTx = trackStats && log is not null && db.Database.CurrentTransaction is null;
        await using var tx = needTx ? await db.Database.BeginTransactionAsync(ct) : null;
        if (trackStats)
        {
            var ids = rules.Select(static r => r.Id).Distinct().ToArray();
            var rows = ids.Length == 1
                ? db.Rules.Where(x => x.Id == ids[0])
                : db.Rules.Where(x => ids.Contains(x.Id));
            if (settings.TrackHits && settings.TrackLastAccess)
                await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.Hits, static x => x.Hits + 1).SetProperty(static x => x.LastAccess, now), ct);
            else if (settings.TrackHits)
                await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.Hits, static x => x.Hits + 1), ct);
            else
                await rows.ExecuteUpdateAsync(set => set.SetProperty(static x => x.LastAccess, now), ct);
        }
        if (log is not null)
        {
            log.CreatedAt = now;
            log.UrlKey = RuleValidation.Hash(log.Url);
            db.Logs.Add(log);
            await db.SaveChangesAsync(ct);
        }
        if (tx is not null)
            await tx.CommitAsync(ct);
    }

    public async Task<int> CleanupAsync(CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var count = 0;
        foreach (var (kind, days) in new[] { ("redirect", settings.RedirectLogDays), ("404", settings.NotFoundLogDays) })
        {
            if (days < 0)
                continue;
            var cutoff = clock.GetUtcNow().UtcDateTime.AddDays(-days);
            count += await db.Logs.Where(x => x.Kind == kind && (days == 0 || x.CreatedAt < cutoff)).ExecuteDeleteAsync(ct);
        }
        return count;
    }

    public async Task<string> RssTokenAsync(bool rotate, CancellationToken ct)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        // 令牌与可编辑设置分开原子更新；打开 RSS 不应让未保存的设置表单发生版本冲突。
        await db.Configuration.Where(row => row.Id == 1 && (rotate || row.RssToken == ""))
            .ExecuteUpdateAsync(set => set.SetProperty(static row => row.RssToken, token), ct);
        return await db.Configuration.AsNoTracking().Select(static row => row.RssToken).SingleAsync(ct);
    }

    public async Task<string> SetRssTokenAsync(string token, CancellationToken ct)
    {
        if (token.Length == 0)
            return await RssTokenAsync(true, ct);
        if (token.Length is < 16 or > 64 || token.Any(static value => !char.IsAsciiLetterOrDigit(value) && value is not ('-' or '_')))
            RuleValidation.Invalid("token", "Use 16 to 64 letters, digits, hyphens or underscores for the private RSS token, or leave it empty to generate one.");
        await db.Configuration.Where(static row => row.Id == 1).ExecuteUpdateAsync(set => set.SetProperty(static row => row.RssToken, token), ct);
        return token;
    }

    // 以下表达式翻译为数据库 LOWER/LIKE；带 CultureInfo 或 StringComparison 的重载不能跨三个提供者翻译。
#pragma warning disable CA1304, CA1311, CA1862
    public IQueryable<RuleRow> FilterRules(TableQuery query)
    {
        Normalize(query);
        var rows = db.Rules.AsNoTracking();
        if (query.GroupId is { } group)
            rows = rows.Where(x => x.GroupId == group);
        if (query.Enabled is { } enabled)
            rows = rows.Where(x => x.Enabled == enabled);
        if (query.RuleId is { } id)
            rows = rows.Where(x => x.Id == id);
        if (query.Code is { } code)
            rows = rows.Where(x => x.Code == code);
        if (query.Regex is { } regex)
            rows = rows.Where(x => x.IsRegex == regex);
        if (query.Match.Length > 0)
            rows = rows.Where(x => x.MatchType == query.Match);
        if (query.Action.Length > 0)
            rows = rows.Where(x => x.ActionType == query.Action);
        if (query.LastAccess == "never")
        {
            rows = rows.Where(static x => x.LastAccess == null);
        }
        else if (query.LastAccess.Length > 0)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var cutoff = query.LastAccess == "month" ? now.AddMonths(-1) : now.AddYears(-1);
            rows = rows.Where(x => x.LastAccess == null || x.LastAccess < cutoff);
        }
        if (query.Search.Length > 0)
        {
            var text = query.Search.ToLowerInvariant();
            rows = query.SearchBy == "title" ? rows.Where(x => x.Title.ToLower().Contains(text)) : query.SearchBy == "target" ? rows.Where(x => x.Targets.ToLower().Contains(text)) : rows.Where(x => x.Url.ToLower().Contains(text));
        }
        if (query.Module is { } module)
            rows = rows.Where(row => db.Groups.Any(group => group.Id == row.GroupId && group.Module == module));
        return rows;
    }

    public IQueryable<GroupRow> FilterGroups(TableQuery query)
    {
        Normalize(query);
        var rows = db.Groups.AsNoTracking();
        if (query.Enabled is { } enabled)
            rows = rows.Where(x => x.Enabled == enabled);
        if (query.Module is { } module)
            rows = rows.Where(x => x.Module == module);
        if (query.Search.Length > 0)
        {
            var text = query.Search.ToLowerInvariant();
            rows = rows.Where(x => x.Name.ToLower().Contains(text));
        }
        return rows;
    }

    public IQueryable<LogRow> FilterLogs(string kind, TableQuery query)
    {
        Normalize(query);
        if (kind is not ("redirect" or "404"))
            throw RuleValidation.Missing();
        var rows = db.Logs.AsNoTracking().Where(x => x.Kind == kind);
        if (query.GroupId is { } group)
        {
            var rules = db.Rules.Where(rule => rule.GroupId == group).Select(static rule => rule.Id);
            rows = rows.Where(log => log.RuleId.HasValue && rules.Contains(log.RuleId.Value));
        }
        if (query.RuleId is { } rule)
            rows = rows.Where(x => x.RuleId == rule);
        if (query.Code is { } code)
            rows = rows.Where(x => x.Code == code);
        if (query.Method.Length > 0)
            rows = rows.Where(x => x.Method == query.Method);
        if (query.RedirectBy == "other")
            rows = rows.Where(static x => x.RedirectBy != "" && x.RedirectBy != "redirection" && x.RedirectBy != "netpress");
        else if (query.RedirectBy.Length > 0)
            rows = rows.Where(x => x.RedirectBy == query.RedirectBy);
        if (query.From is { } from)
            rows = rows.Where(x => x.CreatedAt >= from.ToUniversalTime());
        if (query.To is { } to)
            rows = rows.Where(x => x.CreatedAt <= to.ToUniversalTime());
        if (query.SearchExact)
        {
            rows = query.SearchBy switch
            {
                "agent" => rows.Where(x => x.Agent == query.Search),
                "ip" => rows.Where(x => x.Ip == query.Search),
                "target" => rows.Where(x => x.Target == query.Search),
                "referrer" => rows.Where(x => x.Referrer == query.Search),
                "domain" => rows.Where(x => x.Domain == query.Search),
                "redirectBy" => rows.Where(x => x.RedirectBy == query.Search),
                _ => rows.Where(x => x.Url == query.Search),
            };
        }
        else if (query.Search.Length > 0)
        {
            var text = query.Search.ToLowerInvariant();
            rows = query.SearchBy switch
            {
                "agent" => rows.Where(x => x.Agent.ToLower().Contains(text)),
                "ip" => rows.Where(x => x.Ip.ToLower().Contains(text)),
                "target" => rows.Where(x => x.Target.ToLower().Contains(text)),
                "referrer" => rows.Where(x => x.Referrer.ToLower().Contains(text)),
                "domain" => rows.Where(x => x.Domain.ToLower().Contains(text)),
                "redirectBy" => rows.Where(x => x.RedirectBy.ToLower().Contains(text)),
                _ => rows.Where(x => x.Url.ToLower().Contains(text)),
            };
        }
        return rows;
    }

#pragma warning restore CA1304, CA1311, CA1862

    private static IQueryable<RuleRow> Select(IQueryable<RuleRow> rows, BulkRequest request)
    {
        ValidateSelection(request);
        return request.AllMatching ? rows : rows.Where(x => request.Ids.Contains(x.Id));
    }

    private static void ValidateSelection(BulkRequest request)
    {
        if (!request.AllMatching && (request.Ids is null || request.Ids.Count == 0 || request.Ids.Count > 10000))
            RuleValidation.Invalid("ids", "Select at least one item and no more than 10000 items.");
    }

    public static void Normalize(TableQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        query.Page = Math.Clamp(query.Page, 1, 1000000);
        query.PageSize = Math.Clamp(query.PageSize, 1, 200);
        query.Search ??= "";
        query.GroupBy ??= "";
        query.Match ??= "";
        query.Action ??= "";
        query.LastAccess ??= "";
        query.Method ??= "";
        query.RedirectBy ??= "";
        if (query.Search.Length > 4096)
            RuleValidation.Invalid("search", "The search text is too long.");
        if (query.GroupBy is not ("" or "url" or "agent" or "ip"))
            RuleValidation.Invalid("groupBy", "Choose a valid log grouping.");
        if (query.LastAccess is not ("" or "never" or "month" or "year"))
            RuleValidation.Invalid("lastAccess", "Choose a valid last access filter.");
        if (query.Match.Length > 32 || query.Action.Length > 32 || query.Method.Length > 16 || query.RedirectBy.Length > 200 || query.Module is < 1 or > 3)
            RuleValidation.Invalid("filters", "Choose valid table filters.");
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        try
        { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw RuleValidation.Conflict(); }
    }

    public static RedirectRule ToRule(RuleRow row)
    {
        var rule = JsonSerializer.Deserialize(row.Definition, RedirectionJson.Default.RedirectRule) ?? new();
        rule.Id = row.Id;
        rule.Version = row.Version;
        rule.Url = row.Url;
        rule.Title = row.Title;
        rule.Regex = row.IsRegex;
        rule.GroupId = row.GroupId;
        rule.Enabled = row.Enabled;
        rule.Position = row.Position;
        rule.Hits = row.Hits;
        rule.LastAccess = row.LastAccess is { } time ? Utc(time) : null;
        return rule;
    }

    public static RedirectLog ToLog(LogRow row) => new()
    {
        Id = row.Id,
        Kind = row.Kind,
        CreatedAt = Utc(row.CreatedAt),
        RuleId = row.RuleId,
        Url = row.Url,
        Target = row.Target,
        Code = row.Code,
        Method = row.Method,
        Agent = row.Agent,
        Referrer = row.Referrer,
        Ip = row.Ip,
        IpAnonymized = row.IpAnonymized,
        Domain = row.Domain,
        RedirectBy = row.RedirectBy,
        Headers = JsonSerializer.Deserialize(row.Headers, RedirectionJson.Default.DictionaryStringString) ?? new(),
    };

    public static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private sealed class LogAggregate
    {
        public string Key { get; init; } = "";
        public long Id { get; init; }
        public int Count { get; init; }
        public DateTime Date { get; init; }
    }
}
