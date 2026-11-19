using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetPress.Plugins.Redirection.Transfer;

public sealed partial class RedirectionTransfer
{
    private static TransferBundle ReadJson(string content, HashSet<string> sections, Notices warnings)
    {
        using var document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 32 });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw Invalid("content", "The JSON file must contain an object with data sections.");
        if (!SectionNames.Any(name => Has(root, name)) && !Has(root, "errors404"))
            throw Invalid("content", "This JSON does not contain Redirection data sections.");
        var result = new TransferBundle();
        if (sections.Contains("redirects"))
        {
            var rules = new List<RedirectRule>();
            var index = 0;
            foreach (var item in Items(root, "redirects"))
            {
                EnsureCount(++index);
                var label = $"Redirect {index}";
                if (item.ValueKind != JsonValueKind.Object)
                    throw Invalid("content", $"{label} must be an object.");
                var extension = Property(item, "netpress");
                var rule = extension.ValueKind == JsonValueKind.Object
                    ? extension.Deserialize(RedirectionJson.Default.RedirectRule)
                    : Has(item, "match") || Has(item, "action") || Has(item, "target") || Has(item, "condition")
                        ? item.Deserialize(RedirectionJson.Default.RedirectRule)
                        : ReadOriginalRule(item, label, warnings);
                if (rule is not null && ValidateRule(rule, label, warnings, strict: true))
                    rules.Add(rule);
            }
            result.Redirects = rules;
        }
        if (sections.Contains("groups"))
        {
            var groups = new List<RedirectGroup>();
            foreach (var item in Items(root, "groups"))
            {
                EnsureCount(groups.Count + 1L);
                if (item.ValueKind != JsonValueKind.Object)
                {
                    warnings.Add("A group was skipped because it is not an object.");
                    continue;
                }
                var group = ReadGroup(item);
                if (group.Module is < 1 or > 3)
                    warnings.Add($"Group {group.Id}: skipped because the execution module is not supported.");
                else
                    groups.Add(group);
            }
            result.Groups = groups;
        }
        if (sections.Contains("logs"))
            result.Logs = ReadLogs(root, "logs", "redirect", warnings);
        if (sections.Contains("errors_404"))
            result.Errors404 = ReadLogs(root, Has(root, "errors_404") ? "errors_404" : "errors404", "404", warnings);
        if (sections.Contains("settings") && Property(root, "settings") is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } settings)
        {
            if (settings.ValueKind != JsonValueKind.Object)
                throw Invalid("content", "The settings section must be an object.");
            result.Settings = ReadSettings(settings, warnings, out var fields);
            result.SettingsFields = fields;
        }
        return result;
    }

    private static RedirectRule ReadOriginalRule(JsonElement item, string label, Notices warnings)
    {
        var data = Property(item, "action_data");
        var flags = Property(Property(item, "match_data"), "source");
        var options = Property(Property(item, "match_data"), "options");
        var match = Text(item, "match_type", "url");
        var valueName = match switch { "header" or "cookie" => "value", "custom" => "filter", _ => match };
        var condition = new RuleCondition
        {
            Name = match == "custom" ? Text(data, "filter") : Text(data, "name"),
            Value = match == "custom" ? "" : ListText(Property(data, valueName)),
            Regex = Boolean(data, "regex"),
        };
        var lastAccess = Text(item, "last_count", Text(item, "last_access"));
        var date = Date(lastAccess);
        if (lastAccess.Length > 0 && lastAccess != "-" && date is null)
            warnings.Add($"{label}: the last access date could not be read and was omitted.");
        return new RedirectRule
        {
            Id = Integer(item, "id"),
            Url = Text(item, "url"),
            Title = Text(item, "title"),
            Regex = Boolean(flags, "flag_regex", Boolean(item, "regex")),
            IgnoreCase = Boolean(flags, "flag_case", true),
            IgnoreSlash = Boolean(flags, "flag_trailing", true),
            Query = Text(flags, "flag_query", "exact"),
            Match = match,
            Condition = condition,
            Action = Text(item, "action_type", "url"),
            Code = Int(item, "action_code", 301),
            Target = match switch
            {
                "login" => Text(data, "logged_in"),
                "url" or "page" => data.ValueKind == JsonValueKind.String ? data.GetString() ?? "" : Text(data, "url"),
                _ => Text(data, "url_from"),
            },
            UnmatchedTarget = match == "login" ? Text(data, "logged_out") : Text(data, "url_notfrom"),
            GroupId = Integer(item, "group_id"),
            Position = Int(item, "position"),
            Enabled = Boolean(item, "enabled", Text(item, "status", "enabled") != "disabled"),
            ExcludeLogs = Boolean(options, "log_exclude"),
            Hits = Integer(item, "hits"),
            LastAccess = date,
        };
    }

    private static RedirectGroup ReadGroup(JsonElement item)
    {
        var extension = Property(item, "netpress");
        if (extension.ValueKind == JsonValueKind.Object)
            item = extension;
        return new RedirectGroup
        {
            Id = Integer(item, "id"),
            Version = Integer(item, "version"),
            Name = Text(item, "name"),
            Module = Int(item, "module_id", Int(item, "module", 1)),
            Enabled = Boolean(item, "enabled", Text(item, "status", "enabled") != "disabled"),
            Position = Int(item, "position"),
            Count = Integer(item, "count"),
        };
    }

    private static List<RedirectLog> ReadLogs(JsonElement root, string section, string kind, Notices warnings)
    {
        var logs = new List<RedirectLog>();
        var count = 0;
        foreach (var item in Items(root, section))
        {
            EnsureCount(++count);
            if (item.ValueKind != JsonValueKind.Object)
            {
                warnings.Add($"{section} row {count}: skipped because it is not an object.");
                continue;
            }
            var data = Property(item, "netpress");
            if (data.ValueKind != JsonValueKind.Object)
                data = item;
            var date = Date(Text(data, "created", Text(data, "createdAt")));
            if (date is null)
            {
                warnings.Add($"{section} row {count}: skipped because the creation date is missing or invalid.");
                continue;
            }
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var headerData = Property(data, "headers");
            if (headerData.ValueKind != JsonValueKind.Object)
                headerData = Property(data, "request_data");
            if (headerData.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(headerData.GetString()))
            {
                try
                {
                    using var parsed = JsonDocument.Parse(headerData.GetString()!, new JsonDocumentOptions { MaxDepth = 8 });
                    headerData = parsed.RootElement.Clone();
                }
                catch (JsonException)
                {
                    warnings.Add($"{section} row {count}: invalid request headers were omitted.");
                }
            }
            var source = Property(headerData, "source");
            if (source.ValueKind switch
            {
                JsonValueKind.Array => source.GetArrayLength() > 0,
                JsonValueKind.Object => source.EnumerateObject().Any(),
                JsonValueKind.String => !string.IsNullOrWhiteSpace(source.GetString()),
                JsonValueKind.Null or JsonValueKind.Undefined => false,
                _ => true,
            })
            {
                warnings.Add($"{section} row {count}: WordPress PHP request source call stacks were omitted because NetPress does not record PHP execution stacks.");
            }
            if (Property(headerData, "headers") is { ValueKind: JsonValueKind.Object } nestedHeaders)
                headerData = nestedHeaders;
            if (headerData.ValueKind == JsonValueKind.Object)
            {
                foreach (var pair in headerData.EnumerateObject())
                {
                    if (!SensitiveHeader(pair.Name) && pair.Value.ValueKind == JsonValueKind.String)
                        headers[pair.Name] = pair.Value.GetString() ?? "";
                }
            }
            var ruleId = Integer(data, "redirection_id", Integer(data, "ruleId"));
            logs.Add(new RedirectLog
            {
                Id = Integer(data, "id"),
                Kind = kind,
                CreatedAt = date.Value,
                Url = Text(data, "url"),
                Target = Text(data, "sent_to", Text(data, "target")),
                Code = Int(data, "http_code", Int(data, "code", kind == "404" ? 404 : 0)),
                Method = Text(data, "request_method", Text(data, "method", "GET")),
                Agent = Text(data, "agent"),
                Referrer = Text(data, "referrer"),
                Ip = Text(data, "ip"),
                IpAnonymized = Has(data, "ip_anonymized") ? Property(data, "ip_anonymized").ValueKind == JsonValueKind.Null ? null : Boolean(data, "ip_anonymized") : Has(data, "ipAnonymized") ? Property(data, "ipAnonymized").ValueKind == JsonValueKind.Null ? null : Boolean(data, "ipAnonymized") : null,
                Domain = Text(data, "domain"),
                RedirectBy = Text(data, "redirect_by_slug", Text(data, "redirect_by", Text(data, "redirectBy"))).ToLowerInvariant(),
                RuleId = ruleId == 0 ? null : ruleId,
                Count = Integer(data, "count", 1),
                Headers = headers,
            });
        }
        return logs;
    }

    private static RedirectionSettings? ReadSettings(JsonElement item, Notices warnings, out IReadOnlyList<string> fields)
    {
        var extension = Property(item, "netpress");
        var native = extension.ValueKind == JsonValueKind.Object ? extension : item;
        var present = new HashSet<string>(StringComparer.Ordinal);
        void Field(string name, string? original = null)
        {
            if (Has(native, name) || original is not null && Has(item, original))
                present.Add(name);
        }
        foreach (var (name, original) in new (string, string?)[]
        {
            ("redirectLogDays", "expire_redirect"), ("notFoundLogDays", "expire_404"), ("ipLogging", "ip_logging"),
            ("trustedProxies", "ip_proxy"), ("logExternalRedirects", "log_external"), ("logHeaders", "log_header"),
            ("trackHits", "track_hits"), ("trackLastAccess", "track_hits"), ("monitorTypes", "monitor_types"),
            ("monitorTrash", "monitor_types"), ("monitorGroupId", "monitor_post"), ("associatedRedirects", "associated_redirect"),
            ("associatedPath", "associated_redirect"), ("defaultRegex", "flag_regex"), ("defaultIgnoreCase", "flag_case"),
            ("defaultIgnoreSlash", "flag_trailing"), ("defaultQuery", "flag_query"), ("autoTarget", "auto_target"),
            ("httpCacheSeconds", "redirect_cache"), ("objectCache", "cache_key"),
        })
        {
            Field(name, original);
        }
        var query = Text(native, "defaultQuery", Text(item, "flag_query", "exact"));
        if (query is not ("exact" or "exactorder" or "ignore" or "pass"))
        {
            warnings.Add("Settings were skipped because the default query mode is not supported.");
            fields = [];
            return null;
        }
        var hours = Int(item, "redirect_cache");
        if (hours is < -1 or > 8_760)
            throw Invalid("content", "The imported cache duration is invalid.");
        var site = Property(native, "site");
        var clearSite = site.ValueKind == JsonValueKind.Null;
        var siteFallback = clearSite ? default : item;
        foreach (var (name, original) in new[] { ("relocate", "relocate"), ("aliases", "aliases"), ("preferredDomain", "preferred_domain"),
            ("forceHttps", "https"), ("oldPermalinks", "permalinks"), ("headers", "headers") })
        {
            if (clearSite || Has(site, name) || Has(siteFallback, original))
                present.Add("site." + name);
        }
        var headers = new List<SiteHeader>();
        var sourceHeaders = Has(site, "headers") ? Property(site, "headers") : Property(siteFallback, "headers");
        if (sourceHeaders.ValueKind == JsonValueKind.Array)
        {
            foreach (var header in sourceHeaders.EnumerateArray())
            {
                // 原版 site 包括重定向；原生扩展仍保持 name/value 和三种位置的精确语义。
                var wordpress = Has(header, "headerName");
                var name = Text(header, wordpress ? "headerName" : "name");
                var location = Text(header, "location", wordpress ? "site" : "all");
                if (name.Length > 0 && !SensitiveHeader(name))
                    headers.Add(new SiteHeader { Name = name, Value = Text(header, wordpress ? "headerValue" : "value"), Location = wordpress && location == "site" ? "all" : location });
            }
        }
        var sources = Has(native, "ipSources") ? StringList(Property(native, "ipSources"))
            : Has(native, "ipSource") ? new List<string> { Text(native, "ipSource", "REMOTE_ADDR") }
            : StringList(Property(item, "ip_headers")).Select(FromWordPressIpHeader).ToList();
        // 兼容旧版原生备份中的单一来源；仅提供空列表时回到连接地址。
        var legacySource = Text(native, "ipSource", "REMOTE_ADDR");
        if (Has(native, "ipSources") || Has(native, "ipSource") || Has(item, "ip_headers"))
        {
            present.Add("ipSources");
            present.Add("ipSource");
        }
        var proxies = StringList(Has(native, "trustedProxies") ? Property(native, "trustedProxies") : Property(item, "ip_proxy"));
        if ((sources.Any(static source => source != "REMOTE_ADDR") || sources.Count == 0 && legacySource != "REMOTE_ADDR") && proxies.Count == 0)
        {
            warnings.Add("IP sources and trusted proxies were not imported because forwarded IP headers require an explicit trusted proxy list. Existing IP settings are preserved.");
            present.Remove("ipSource");
            present.Remove("ipSources");
            present.Remove("trustedProxies");
            sources = [];
            legacySource = "REMOTE_ADDR";
        }
        fields = present.Order(StringComparer.Ordinal).ToArray();
        return new RedirectionSettings
        {
            RedirectLogDays = Int(native, "redirectLogDays", Retention(Int(item, "expire_redirect", 7))),
            NotFoundLogDays = Int(native, "notFoundLogDays", Retention(Int(item, "expire_404", 7))),
            IpLogging = Text(native, "ipLogging", Int(item, "ip_logging") switch { 1 => "full", 2 => "anonymize", _ => "none" }),
            IpSource = sources.FirstOrDefault() ?? legacySource,
            IpSources = sources,
            TrustedProxies = proxies,
            LogExternalRedirects = Boolean(native, "logExternalRedirects", Boolean(item, "log_external")),
            LogHeaders = Boolean(native, "logHeaders", Boolean(item, "log_header")),
            TrackHits = Boolean(native, "trackHits", Boolean(item, "track_hits", true)),
            TrackLastAccess = Boolean(native, "trackLastAccess", Boolean(item, "track_hits", true)),
            MonitorTypes = StringList(Has(native, "monitorTypes") ? Property(native, "monitorTypes") : Property(item, "monitor_types")).Where(static value => value != "trash").ToArray(),
            MonitorTrash = Boolean(native, "monitorTrash", StringList(Property(item, "monitor_types")).Contains("trash", StringComparer.Ordinal)),
            MonitorGroupId = Integer(native, "monitorGroupId", Integer(item, "monitor_post")),
            AssociatedRedirects = Boolean(native, "associatedRedirects", Text(item, "associated_redirect").Length > 0),
            AssociatedPath = Text(native, "associatedPath", Text(item, "associated_redirect")).Trim('/'),
            DefaultRegex = Boolean(native, "defaultRegex", Boolean(item, "flag_regex")),
            DefaultIgnoreCase = Boolean(native, "defaultIgnoreCase", Boolean(item, "flag_case", true)),
            DefaultIgnoreSlash = Boolean(native, "defaultIgnoreSlash", Boolean(item, "flag_trailing", true)),
            DefaultQuery = query,
            AutoTarget = Text(native, "autoTarget", Text(item, "auto_target", "/$hex$")),
            HttpCacheSeconds = Int(native, "httpCacheSeconds", hours == -1 ? -1 : hours * 3_600),
            ObjectCache = Boolean(native, "objectCache", !Has(item, "cache_key") || Int(item, "cache_key") != 0),
            Site = new SiteRules
            {
                Relocate = Text(site, "relocate", Text(siteFallback, "relocate")),
                Aliases = StringList(Has(site, "aliases") ? Property(site, "aliases") : Property(siteFallback, "aliases"))
                    .Select(static alias => Uri.TryCreate(alias, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : alias).ToArray(),
                PreferredDomain = Text(site, "preferredDomain", Text(siteFallback, "preferred_domain") switch { "www" => "add", "nowww" => "remove", _ => "none" }),
                ForceHttps = Boolean(site, "forceHttps", Boolean(siteFallback, "https")),
                OldPermalinks = StringList(Has(site, "oldPermalinks") ? Property(site, "oldPermalinks") : Property(siteFallback, "permalinks")),
                Headers = headers,
            },
        };
    }

    private static string FromWordPressIpHeader(string name) => name.Equals("REMOTE_ADDR", StringComparison.OrdinalIgnoreCase) ? "REMOTE_ADDR"
        : (name.StartsWith("HTTP_", StringComparison.OrdinalIgnoreCase) ? name[5..] : name).Replace('_', '-');

    private static string ToWordPressIpHeader(string name) => name.Equals("REMOTE_ADDR", StringComparison.OrdinalIgnoreCase) ? "REMOTE_ADDR"
        : "HTTP_" + FromWordPressIpHeader(name).Replace('-', '_').ToUpperInvariant();

    private static string WriteJson(TransferBundle bundle, HashSet<string> sections, DateTimeOffset now, Notices warnings, IReadOnlyList<string> columns)
    {
        var root = new JsonObject
        {
            ["plugin"] = new JsonObject { ["version"] = "5.10.1", ["date"] = now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) },
            ["netpress"] = new JsonObject { ["plugin"] = RedirectionIds.Plugin, ["formatVersion"] = 1 },
        };
        if (sections.Contains("redirects"))
        {
            var rules = new JsonArray();
            foreach (var rule in bundle.Redirects)
            {
                if (ValidateRule(rule, $"Redirect {rule.Id}", warnings))
                {
                    WarnWordPressRule(rule, warnings);
                    rules.Add(WriteRule(rule));
                }
            }
            root["redirects"] = rules;
        }
        if (sections.Contains("groups"))
        {
            var groups = new JsonArray();
            foreach (var group in bundle.Groups)
            {
                groups.Add(new JsonObject
                {
                    ["id"] = group.Id,
                    ["name"] = group.Name,
                    ["module_id"] = group.Module,
                    ["status"] = group.Enabled ? "enabled" : "disabled",
                    ["position"] = group.Position,
                    ["count"] = group.Count,
                    ["netpress"] = JsonSerializer.SerializeToNode(group, RedirectionJson.Default.RedirectGroup),
                });
            }
            root["groups"] = groups;
        }
        if (sections.Contains("logs"))
            root["logs"] = WriteLogs(bundle.Logs, warnings, columns);
        if (sections.Contains("errors_404"))
            root["errors_404"] = WriteLogs(bundle.Errors404, warnings, columns);
        if (sections.Contains("settings") && bundle.Settings is { } settings)
            root["settings"] = WriteSettings(settings, warnings);
        return root.ToJsonString(PrettyJson) + "\n";
    }

    private static JsonObject WriteRule(RedirectRule rule)
    {
        var data = new JsonObject();
        if (rule.Match is "url" or "page")
        {
            data["url"] = rule.Target;
        }
        else if (rule.Match == "login")
        {
            data["logged_in"] = rule.Target;
            data["logged_out"] = rule.UnmatchedTarget;
        }
        else
        {
            data["url_from"] = rule.Target;
            data["url_notfrom"] = rule.UnmatchedTarget;
        }
        switch (rule.Match)
        {
            case "cookie":
            case "header":
                data["name"] = rule.Condition.Name;
                data["value"] = rule.Condition.Value;
                data["regex"] = rule.Condition.Regex;
                break;
            case "custom":
                data["filter"] = rule.Condition.Name;
                break;
            case "ip":
                data["ip"] = Array(rule.Condition.Value.Split([',', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                break;
            case "page":
                data["page"] = "404";
                break;
            case "url":
            case "login":
                break;
            default:
                data[rule.Match] = rule.Condition.Value;
                if (rule.Match is "agent" or "referrer")
                    data["regex"] = rule.Condition.Regex;
                break;
        }
        return new JsonObject
        {
            ["id"] = rule.Id,
            ["url"] = rule.Url,
            ["title"] = rule.Title,
            ["regex"] = rule.Regex,
            ["match_type"] = rule.Match,
            ["action_type"] = rule.Action,
            ["action_code"] = rule.Code,
            ["action_data"] = data,
            ["group_id"] = rule.GroupId,
            ["position"] = rule.Position,
            ["enabled"] = rule.Enabled,
            ["hits"] = rule.Hits,
            ["last_access"] = rule.LastAccess is { } date ? Iso(date) : "-",
            ["match_data"] = new JsonObject
            {
                ["source"] = new JsonObject { ["flag_regex"] = rule.Regex, ["flag_case"] = rule.IgnoreCase, ["flag_trailing"] = rule.IgnoreSlash, ["flag_query"] = rule.Query },
                ["options"] = new JsonObject { ["log_exclude"] = rule.ExcludeLogs },
            },
            ["netpress"] = JsonSerializer.SerializeToNode(rule, RedirectionJson.Default.RedirectRule),
        };
    }

    private static JsonArray WriteLogs(IReadOnlyList<RedirectLog> logs, Notices warnings, IReadOnlyList<string> columns)
    {
        var rows = new JsonArray();
        foreach (var log in logs)
        {
            var headers = new JsonObject();
            foreach (var header in log.Headers)
            {
                if (!SensitiveHeader(header.Key))
                    headers[header.Key] = header.Value;
            }
            if (headers.Count != log.Headers.Count)
                warnings.Add($"Log {log.Id}: sensitive request headers were omitted.");
            var row = new JsonObject
            {
                ["id"] = log.Id,
                ["kind"] = log.Kind,
                ["created"] = Iso(log.CreatedAt),
                ["url"] = log.Url,
                ["sent_to"] = log.Target,
                ["http_code"] = log.Code,
                ["request_method"] = log.Method,
                ["agent"] = log.Agent,
                ["referrer"] = log.Referrer,
                ["ip"] = log.Ip,
                ["ip_anonymized"] = log.IpAnonymized,
                ["domain"] = log.Domain,
                ["redirect_by"] = log.RedirectBy,
                ["redirection_id"] = log.RuleId,
                ["count"] = log.Count,
                ["request_data"] = headers,
            };
            rows.Add(columns.Count == 0 ? row : new JsonObject(columns.Select(name => new KeyValuePair<string, JsonNode?>(name, row[name]?.DeepClone()))));
        }
        return rows;
    }

    private static JsonObject WriteSettings(RedirectionSettings settings, Notices warnings)
    {
        var nativeHeaders = new JsonArray();
        var wordpressHeaders = new JsonArray();
        foreach (var header in settings.Site.Headers)
        {
            if (SensitiveHeader(header.Name))
                continue;
            nativeHeaders.Add(new JsonObject { ["name"] = header.Name, ["value"] = header.Value, ["location"] = header.Location });
            if (header.Location == "site")
            {
                warnings.Add($"Response header {header.Name}: page-only scope is stored in the NetPress extension because WordPress site headers also apply to redirects.");
                continue;
            }
            wordpressHeaders.Add(new JsonObject
            {
                ["type"] = "Custom",
                ["headerName"] = header.Name,
                ["headerValue"] = header.Value,
                ["location"] = header.Location == "redirect" ? "redirect" : "site",
                ["headerSettings"] = new JsonObject()
            });
        }
        // 原生扩展保持精确备份；原版层只写能忠实表示的公开响应头。
        var extension = JsonSerializer.SerializeToNode(settings, RedirectionJson.Default.RedirectionSettings)!.AsObject();
        extension["site"]!["headers"] = nativeHeaders;
        if (nativeHeaders.Count != settings.Site.Headers.Count)
            warnings.Add("Sensitive response headers are not included in settings exports.");
        var sources = settings.IpSources.Count > 0 ? settings.IpSources : settings.IpSource == "REMOTE_ADDR" ? [] : new[] { settings.IpSource };
        var result = new JsonObject
        {
            ["expire_redirect"] = Retention(settings.RedirectLogDays),
            ["expire_404"] = Retention(settings.NotFoundLogDays),
            ["ip_logging"] = settings.IpLogging switch { "full" => 1, "anonymize" => 2, _ => 0 },
            ["log_external"] = settings.LogExternalRedirects,
            ["log_header"] = settings.LogHeaders,
            ["track_hits"] = settings.TrackHits,
            ["monitor_types"] = Array(settings.MonitorTrash ? settings.MonitorTypes.Append("trash") : settings.MonitorTypes),
            ["flag_regex"] = settings.DefaultRegex,
            ["flag_case"] = settings.DefaultIgnoreCase,
            ["flag_trailing"] = settings.DefaultIgnoreSlash,
            ["flag_query"] = settings.DefaultQuery,
            ["auto_target"] = settings.AutoTarget,
            ["https"] = settings.Site.ForceHttps,
            ["monitor_post"] = settings.MonitorGroupId,
            ["associated_redirect"] = settings.AssociatedRedirects ? settings.AssociatedPath : "",
            ["ip_proxy"] = Array(settings.TrustedProxies),
            ["ip_headers"] = Array(sources.Select(ToWordPressIpHeader)),
            ["relocate"] = settings.Site.Relocate,
            ["aliases"] = Array(settings.Site.Aliases),
            ["preferred_domain"] = settings.Site.PreferredDomain switch { "add" => "www", "remove" => "nowww", _ => "" },
            ["headers"] = wordpressHeaders,
            ["permalinks"] = Array(settings.Site.OldPermalinks),
            ["netpress"] = extension,
        };
        if (settings.DefaultQuery == "exactorder")
            warnings.Add("The default exact-order query mode is preserved in the NetPress extension. WordPress currently evaluates this mode without preserving parameter order.");
        if (settings.HttpCacheSeconds is -1 or 0 or 3_600 or 86_400 or 604_800)
            result["redirect_cache"] = settings.HttpCacheSeconds == -1 ? -1 : settings.HttpCacheSeconds / 3_600;
        else
            warnings.Add("The cache duration is stored only in the NetPress extension because Redirection uses a different set of cache modes.");
        return result;
    }

    private static void WarnWordPressRule(RedirectRule rule, Notices warnings)
    {
        var reasons = new List<string>();
        if (rule.Match == "ip" && rule.Condition.Value.Contains('/', StringComparison.Ordinal))
            reasons.Add("WordPress does not support IP CIDR ranges");
        if (rule.Match == "role" && rule.Condition.Value.Split([',', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 1)
            reasons.Add("WordPress treats the role value as one role rather than multiple alternatives");
        if (rule.Match == "language")
            reasons.Add("WordPress language matching does not preserve NetPress parent-language, wildcard and quality-value behavior");
        if (rule.Regex && rule.Query != "exact")
            reasons.Add("WordPress resets regex query matching to exact");
        if (rule.Query == "exactorder")
            reasons.Add("WordPress currently ignores parameter order in exact-order mode");
        if (rule.Match == "custom")
            reasons.Add("NetPress custom conditions require a corresponding WordPress PHP filter");
        if (rule.Match == "login" && rule.Action is not ("url" or "pass"))
            reasons.Add("WordPress login conditions do not support this action");
        if (reasons.Count > 0)
            warnings.Add($"Redirect {rule.Id} ({rule.Url}): {string.Join("; ", reasons)}. The complete rule is preserved in the NetPress extension.");
    }

    private static JsonArray Array(IEnumerable<string> values)
    {
        var result = new JsonArray();
        foreach (var value in values)
            result.Add(value);
        return result;
    }

    // 原版 -1 停止记录、0 永久保存；本插件 DTO 统一为 0 关闭、-1 永久，导入导出显式转换。
    private static int Retention(int days) => days switch { -1 => 0, 0 => -1, _ => days };

    private static JsonElement Property(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) ? value : default;
    private static bool Has(JsonElement item, string name) => Property(item, name).ValueKind is not JsonValueKind.Undefined;
    private static string Text(JsonElement item, string name, string fallback = "")
    {
        var value = Property(item, name);
        return value.ValueKind switch { JsonValueKind.String => value.GetString() ?? fallback, JsonValueKind.Number => value.GetRawText(), _ => fallback };
    }
    private static long Integer(JsonElement item, string name, long fallback = 0) => long.TryParse(Text(item, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static int Int(JsonElement item, string name, int fallback = 0)
    {
        var value = Integer(item, name, fallback);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : fallback;
    }
    private static bool Boolean(JsonElement item, string name, bool fallback = false)
    {
        var value = Property(item, name);
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => value.TryGetInt32(out var number) ? number != 0 : fallback,
            JsonValueKind.String => value.GetString() switch { "true" or "1" or "enabled" or "active" => true, "false" or "0" or "disabled" => false, _ => fallback },
            _ => fallback,
        };
    }
    private static IEnumerable<JsonElement> Items(JsonElement root, string name)
    {
        var value = Property(root, name);
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            yield break;
        if (value.ValueKind != JsonValueKind.Array)
            throw Invalid("content", "JSON data sections must be arrays.");
        EnsureCount(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
            yield return item;
    }
    private static string ListText(JsonElement value) => value.ValueKind == JsonValueKind.Array ? string.Join(',', StringList(value)) : value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ValueKind == JsonValueKind.Number ? value.GetRawText() : "";
    private static List<string> StringList(JsonElement value)
    {
        var result = new List<string>();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                    result.Add(item.GetString() ?? "");
            }
        }
        return result;
    }
}
