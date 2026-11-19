using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetPress.Plugins.Redirection.Data;

namespace NetPress.Plugins.Redirection.Transfer;

/// <summary>先验证整包，再在插件自己的事务内应用分组、规则、统计、日志和设置。</summary>
internal sealed class TransferManager(IRedirectionTransfer transfer, RedirectionStore store, RedirectionDbContext db, TimeProvider clock)
{
    public async Task<ImportReport> ImportAsync(ImportRequest request, bool preview, CancellationToken ct)
    {
        if (request.Duplicates is not ("new" or "ignore" or "update"))
            RuleValidation.Invalid("duplicates", "Choose a valid duplicate policy.");
        if (request.DuplicateMatch is not ("source" or "definition"))
            RuleValidation.Invalid("duplicateMatch", "Choose a valid duplicate matching mode.");
        var sections = Sections(request.Sections);
        var bundle = transfer.Parse(request);
        var rules = sections.Contains("redirects") ? bundle.Redirects : [];
        var groups = sections.Contains("groups") ? bundle.Groups : [];
        var logs = (sections.Contains("logs") ? bundle.Logs : []).Concat(sections.Contains("errors_404") ? bundle.Errors404 : []).ToArray();
        var settings = sections.Contains("settings") ? bundle.Settings : null;
        if (rules.Count > 100000 || groups.Count > 10000 || logs.Length > 100000)
            RuleValidation.Invalid("content", "Import no more than 100000 rules or logs and 10000 groups at once.");
        foreach (var rule in rules)
        {
            RuleValidation.Rule(rule);
            if (rule.Hits < 0)
                RuleValidation.Invalid("hits", "Hit counts cannot be negative.");
        }
        foreach (var group in groups)
            RuleValidation.Group(group);
        foreach (var log in logs)
            ValidateLog(log);
        if (settings is not null)
        {
            settings = MergeSettings(await store.SettingsAsync(ct), settings, bundle.SettingsFields);
            RuleValidation.Settings(settings);
        }
        var existingGroups = await db.Groups.AsNoTracking().ToListAsync(ct);
        if (request.GroupId != 0 && !existingGroups.Any(group => group.Id == request.GroupId))
            RuleValidation.Invalid("groupId", "Choose an existing group.");
        if (rules.Count > 0 && existingGroups.Count == 0 && groups.Count == 0)
            RuleValidation.Invalid("groupId", "Create a group before importing rules.");

        var groupCreated = groups.Count(group => request.Duplicates == "new" || !existingGroups.Any(item => item.Name == group.Name && item.Module == group.Module));
        var groupUpdated = request.Duplicates == "update" ? groups.Count - groupCreated : 0;
        var groupSkipped = request.Duplicates == "ignore" ? groups.Count - groupCreated : 0;
        var samples = new List<ImportPreviewRow>();
        void Sample(RedirectRule rule, string outcome, long? id)
        {
            if (samples.Count == 20)
                return;
            samples.Add(new ImportPreviewRow
            {
                Url = rule.Url,
                Target = rule.Target,
                Code = rule.Code,
                Regex = rule.Regex,
                GroupId = rule.GroupId,
                GroupName = existingGroups.Find(group => group.Id == rule.GroupId)?.Name ?? groups.FirstOrDefault(group => group.Id == rule.GroupId)?.Name ?? "",
                Result = outcome,
                Id = id
            });
        }
        ImportReport Report(int created, int updated, int skipped) => new(created, updated, skipped, groups.Count, logs.Length, settings is not null, bundle.Warnings)
        {
            Items = samples,
            RedirectLogs = logs.Count(static log => log.Kind == "redirect"),
            NotFoundLogs = logs.Count(static log => log.Kind == "404"),
            GroupsCreated = groupCreated,
            GroupsUpdated = groupUpdated,
            GroupsSkipped = groupSkipped,
        };
        if (preview)
        {
            var map = new Dictionary<long, long>();
            var next = -1L;
            foreach (var group in groups)
            {
                var found = request.Duplicates == "new" ? null : existingGroups.Find(item => item.Name == group.Name && item.Module == group.Module);
                if (group.Id != 0)
                    map[group.Id] = found?.Id ?? next--;
            }
            var fallback = existingGroups.OrderBy(static x => x.Position).Select(static x => x.Id).FirstOrDefault();
            if (fallback == 0)
                fallback = map.Values.FirstOrDefault();
            var existing = (await db.Rules.AsNoTracking().ToListAsync(ct)).Select(RedirectionStore.ToRule).GroupBy(rule => Identity(rule, request.DuplicateMatch), StringComparer.Ordinal).ToDictionary(static group => group.Key, static group => group.First().Id, StringComparer.Ordinal);
            var created = 0;
            var updated = 0;
            var skipped = 0;
            foreach (var original in rules)
            {
                var rule = Clone(original);
                rule.GroupId = DestinationGroup(request.GroupId, rule.GroupId, map, fallback);
                var key = Identity(rule, request.DuplicateMatch);
                var duplicate = existing.TryGetValue(key, out var existingId);
                existing.TryAdd(key, 0);
                var sampleCount = samples.Count;
                Sample(rule, !duplicate || request.Duplicates == "new" ? "created" : request.Duplicates == "update" ? "updated" : "skipped", duplicate && existingId > 0 && request.Duplicates != "new" ? existingId : null);
                if (samples.Count > sampleCount && rule.GroupId < 0)
                    samples[^1].GroupName = groups.FirstOrDefault(group => map.GetValueOrDefault(group.Id) == rule.GroupId)?.Name ?? "";
                if (!duplicate || request.Duplicates == "new")
                    created++;
                else if (request.Duplicates == "update")
                    updated++;
                else
                    skipped++;
            }
            return Report(created, updated, skipped);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var groupMap = new Dictionary<long, long>();
        foreach (var imported in groups)
        {
            var found = request.Duplicates == "new" ? null : existingGroups.Find(group => group.Name == imported.Name && group.Module == imported.Module);
            var group = new RedirectGroup { Name = imported.Name, Module = imported.Module, Enabled = imported.Enabled, Position = imported.Position, Version = found?.Version ?? 0 };
            var saved = found is not null && request.Duplicates == "ignore" ? new RedirectGroup { Id = found.Id } : await store.SaveGroupAsync(group, found?.Id ?? 0, ct);
            if (imported.Id != 0)
                groupMap[imported.Id] = saved.Id;
        }
        var defaultGroup = await db.Groups.OrderBy(static x => x.Position).Select(static x => x.Id).FirstOrDefaultAsync(ct);
        var known = (await db.Rules.AsNoTracking().ToListAsync(ct)).Select(RedirectionStore.ToRule).GroupBy(rule => Identity(rule, request.DuplicateMatch), StringComparer.Ordinal)
            .ToDictionary(static group => group.Key, static group => group.First(), StringComparer.Ordinal);
        var ruleMap = new Dictionary<long, long>();
        var added = 0;
        var changed = 0;
        var ignored = 0;
        foreach (var imported in rules)
        {
            var rule = Clone(imported);
            rule.GroupId = DestinationGroup(request.GroupId, rule.GroupId, groupMap, defaultGroup);
            var key = Identity(rule, request.DuplicateMatch);
            var found = request.Duplicates == "new" ? null : known.GetValueOrDefault(key);
            if (found is not null && request.Duplicates == "ignore")
            {
                ignored++;
                Sample(rule, "skipped", found.Id);
                if (imported.Id != 0)
                    ruleMap[imported.Id] = found.Id;
                continue;
            }
            rule.Version = found?.Version ?? 0;
            var saved = await store.SaveRuleAsync(rule, found?.Id ?? 0, ct);
            known[key] = saved;
            Sample(saved, found is null ? "created" : "updated", saved.Id);
            if (imported.Id != 0)
                ruleMap[imported.Id] = saved.Id;
            if (found is null)
                added++;
            else
                changed++;
            var row = await db.Rules.SingleAsync(x => x.Id == saved.Id, ct);
            row.Hits = imported.Hits;
            row.LastAccess = imported.LastAccess is { } last ? RedirectionStore.Utc(last) : null;
        }
        foreach (var imported in logs)
        {
            db.Logs.Add(new LogRow
            {
                Kind = imported.Kind,
                CreatedAt = imported.CreatedAt == default ? clock.GetUtcNow().UtcDateTime : RedirectionStore.Utc(imported.CreatedAt),
                RuleId = imported.RuleId is { } oldId && ruleMap.TryGetValue(oldId, out var newId) ? newId : null,
                Url = imported.Url,
                UrlKey = RuleValidation.Hash(imported.Url),
                Target = imported.Target,
                Code = imported.Code,
                Method = imported.Method,
                Agent = imported.Agent,
                Referrer = imported.Referrer,
                Ip = imported.Ip,
                IpAnonymized = imported.IpAnonymized,
                Domain = imported.Domain,
                RedirectBy = imported.RedirectBy,
                Headers = JsonSerializer.Serialize(imported.Headers.Where(static header => !RedirectionRuntime.SensitiveHeader(header.Key)).ToDictionary(), RedirectionJson.Default.DictionaryStringString),
            });
        }
        if (settings is not null)
        {
            var current = await store.SettingsAsync(ct);
            settings = MergeSettings(current, bundle.Settings!, bundle.SettingsFields);
            settings.Version = current.Version;
            settings.SetupComplete = current.SetupComplete;
            if (bundle.SettingsFields is null || bundle.SettingsFields.Contains("monitorGroupId", StringComparer.Ordinal))
                settings.MonitorGroupId = groupMap.GetValueOrDefault(settings.MonitorGroupId, settings.MonitorGroupId == 0 || existingGroups.Any(group => group.Id == settings.MonitorGroupId && group.Module == 1) ? settings.MonitorGroupId : current.MonitorGroupId);
            await store.SaveSettingsAsync(settings, ct);
        }
        await store.SaveAsync(ct);
        await transaction.CommitAsync(ct);
        store.Invalidate();
        return Report(added, changed, ignored);
    }

    public async Task<ExportFile> ExportAsync(ExportRequest request, CancellationToken ct)
    {
        var sections = Sections(request.Sections);
        request.Ids ??= [];
        if (request.Ids.Count > 100000)
            RuleValidation.Invalid("ids", "Export no more than 100000 selected items at once.");
        var bundle = new TransferBundle();
        if (sections.Contains("redirects"))
        {
            var query = store.FilterRules(request.Query);
            if (request.Ids.Count > 0)
                query = query.Where(row => request.Ids.Contains(row.Id));
            var rows = await query.OrderBy(static row => row.Position).ThenBy(static row => row.Id).Take(100001).ToListAsync(ct);
            Limit(rows.Count);
            bundle.Redirects = rows.Select(RedirectionStore.ToRule).ToArray();
        }
        if (sections.Contains("groups"))
        {
            var query = store.FilterGroups(request.Query);
            if (request.Ids.Count > 0)
                query = query.Where(row => request.Ids.Contains(row.Id));
            bundle.Groups = await query.OrderBy(static row => row.Position).ThenBy(static row => row.Id)
                .Select(static row => new RedirectGroup { Id = row.Id, Version = row.Version, Name = row.Name, Module = row.Module, Enabled = row.Enabled, Position = row.Position }).ToListAsync(ct);
        }
        if (sections.Contains("logs"))
            bundle.Logs = await ExportLogsAsync("redirect", request, ct);
        if (sections.Contains("errors_404"))
            bundle.Errors404 = await ExportLogsAsync("404", request, ct);
        if (sections.Contains("settings"))
            bundle.Settings = await store.SettingsAsync(ct);
        return transfer.Write(bundle, request, clock.GetUtcNow());
    }

    private async Task<IReadOnlyList<RedirectLog>> ExportLogsAsync(string kind, ExportRequest request, CancellationToken ct)
    {
        var query = store.FilterLogs(kind, request.Query);
        if (request.Ids.Count > 0)
        {
            var selected = query.Where(row => request.Ids.Contains(row.Id));
            query = request.Query.GroupBy switch
            {
                "url" => query.Where(row => selected.Select(static item => item.Url).Contains(row.Url)),
                "agent" => query.Where(row => selected.Select(static item => item.Agent).Contains(row.Agent)),
                "ip" => query.Where(row => selected.Select(static item => item.Ip).Contains(row.Ip)),
                _ => selected,
            };
        }
        var logs = await query.OrderByDescending(static row => row.CreatedAt).Take(100001).ToListAsync(ct);
        Limit(logs.Count);
        return logs.Select(RedirectionStore.ToLog).ToArray();
    }

    public static HashSet<string> Sections(IReadOnlyList<string>? sections)
    {
        if (sections is null || sections.Count == 0 || sections.Any(static section => section is not ("redirects" or "groups" or "logs" or "errors_404" or "settings")))
            RuleValidation.Invalid("sections", "Select valid data sections.");
        return sections.ToHashSet(StringComparer.Ordinal);
    }

    private static void ValidateLog(RedirectLog log)
    {
        if (log.Kind is not ("redirect" or "404") || log.Url is null || log.Url.Length > 4096 || log.Target is null || log.Target.Length > 4096 ||
            log.Agent is null || log.Agent.Length > 1000 || log.Referrer is null || log.Referrer.Length > 4096 || log.Ip is null || log.Ip.Length > 64 ||
            log.Method is null || log.Method.Length > 16 || log.Headers is null || log.Headers.Count > 100 || log.Headers.Any(static pair => pair.Key.Length > 200 || pair.Value is null || pair.Value.Length > 4096) ||
            log.Domain is null || log.Domain.Length > 512 || log.RedirectBy is null || log.RedirectBy.Length > 200 ||
            (log.CreatedAt != default && log.CreatedAt.Year < 1970))
        {
            RuleValidation.Invalid("logs", "The imported log entry is invalid or too large.");
        }
    }

    private static void Limit(int count)
    {
        if (count > 100000)
            RuleValidation.Invalid("sections", "Narrow the filters to export no more than 100000 records at once.");
    }

    private static long DestinationGroup(long selected, long source, Dictionary<long, long> map, long fallback) => selected != 0 ? selected : map.GetValueOrDefault(source, fallback);
    private static RedirectRule Clone(RedirectRule rule) => JsonSerializer.Deserialize(JsonSerializer.Serialize(rule, RedirectionJson.Default.RedirectRule), RedirectionJson.Default.RedirectRule)!;
    private static RedirectionSettings MergeSettings(RedirectionSettings current, RedirectionSettings incoming, IReadOnlyList<string>? fields)
    {
        if (fields is null)
            return incoming;
        var target = JsonSerializer.SerializeToNode(current, RedirectionJson.Default.RedirectionSettings)!;
        var source = JsonSerializer.SerializeToNode(incoming, RedirectionJson.Default.RedirectionSettings)!;
        foreach (var field in fields)
        {
            var parts = field.Split('.');
            if (parts.Length == 1 && source.AsObject().ContainsKey(field))
                target[field] = source[field]?.DeepClone();
            else if (parts.Length == 2 && parts[0] == "site" && source["site"]!.AsObject().ContainsKey(parts[1]))
                target["site"]![parts[1]] = source["site"]![parts[1]]?.DeepClone();
        }
        return target.Deserialize(RedirectionJson.Default.RedirectionSettings)!;
    }

    private static string Identity(RedirectRule rule, string mode) => mode == "source"
        ? JsonSerializer.Serialize(new[] { rule.Url, rule.Regex.ToString() }, RedirectionJson.Default.StringArray)
        : JsonSerializer.Serialize(new[]
    {
        rule.GroupId.ToString(System.Globalization.CultureInfo.InvariantCulture), rule.Url, rule.Regex.ToString(), rule.IgnoreCase.ToString(), rule.IgnoreSlash.ToString(),
        rule.Query, rule.Match, rule.Condition.Name, rule.Condition.Value, rule.Condition.Regex.ToString(),
    }, RedirectionJson.Default.StringArray);
}
