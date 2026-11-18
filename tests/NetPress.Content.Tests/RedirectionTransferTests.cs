using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NetPress.Plugins.Redirection;
using NetPress.Plugins.Redirection.Transfer;

namespace NetPress.Contents.Tests;

/// <summary>一个离线迁移场景验证原版备份、条件分支及各文本格式之间的转换边界。</summary>
public sealed class RedirectionTransferTests
{
    [Fact]
    public void 原版备份完整往返_文本转换保留可表达规则并报告损失_不导出密钥()
    {
        var transfer = new RedirectionTransfer();
        var now = new DateTimeOffset(2026, 11, 18, 12, 30, 0, TimeSpan.Zero);
        var source = transfer.Parse(new ImportRequest
        {
            Content = """
                {
                  "plugin":{"version":"5.10.1","date":"2026-11-18"}, "unknown_future_field":true,
                  "redirects":[
                    {"id":1,"url":"/url","match_type":"url","action_type":"url","action_code":308,"action_data":"/new","group_id":8,"hits":12,"last_count":"2026-11-17 00:00:00","match_data":{"source":{"flag_case":false,"flag_trailing":false,"flag_query":"pass"},"options":{"log_exclude":true}}},
                    {"id":2,"url":"/login","match_type":"login","action_type":"pass","action_code":0,"action_data":{"logged_in":"/member","logged_out":"/guest"}},
                    {"id":3,"url":"/role","match_type":"role","action_type":"error","action_code":403,"action_data":{"role":"editor"}},
                    {"id":4,"url":"/referrer","match_type":"referrer","action_type":"nothing","action_code":0,"action_data":{"referrer":"https://example.test/","regex":false}},
                    {"id":5,"url":"/agent","match_type":"agent","action_type":"random","action_code":302,"action_data":{"agent":"Bot.*","regex":true}},
                    {"id":6,"url":"/cookie","match_type":"cookie","action_type":"url","action_code":301,"action_data":{"name":"variant","value":"a","regex":false,"url_from":"/a","url_notfrom":"/b"}},
                    {"id":7,"url":"/ip","match_type":"ip","action_type":"url","action_code":301,"action_data":{"ip":["192.0.2.1","2001:db8::1"],"url_from":"/yes","url_notfrom":"/no"}},
                    {"id":8,"url":"/server","match_type":"server","action_type":"url","action_code":301,"action_data":{"server":"https://old.example.test","url_from":"/yes","url_notfrom":"/no"}},
                    {"id":9,"url":"/header","match_type":"header","action_type":"url","action_code":301,"action_data":{"name":"X-Variant","value":"^a$","regex":true,"url_from":"/yes","url_notfrom":"/no"}},
                    {"id":10,"url":"/custom","match_type":"custom","action_type":"url","action_code":301,"action_data":{"filter":"campaign","url_from":"/yes","url_notfrom":"/no"}},
                    {"id":11,"url":"/page","match_type":"page","action_type":"url","action_code":301,"action_data":{"page":"404","url":"/found"}},
                    {"id":12,"url":"/language","match_type":"language","action_type":"url","action_code":301,"action_data":{"language":"en,zh","url_from":"/yes","url_notfrom":"/no"}}
                  ],
                  "groups":[{"id":8,"name":"Migration","module_id":2,"status":"disabled","position":3}],
                  "logs":[{"id":4,"created":"2026-11-17 12:30:00","url":"/old","sent_to":"/new","ip":"192.0.2.1","http_code":301,"redirection_id":1,"request_data":"{\"headers\":{\"X-Trace\":\"public\",\"Authorization\":\"request-secret\"},\"source\":[\"Redirection\"]}"}],
                  "errors_404":[{"id":5,"created":"2026-11-17 12:31:00","url":"/missing","ip":"192.0.2.2","http_code":404}],
                  "settings":{"expire_redirect":-1,"expire_404":30,"flag_query":"ignore","ip_logging":2,"monitor_types":["post","trash"],"https":true,"token":"rss-secret","ip_proxy":["proxy-secret"],"aliases":["private-alias"],"headers":[{"name":"X-Content-Type-Options","value":"nosniff","location":"all"},{"name":"Set-Cookie","value":"cookie-secret"}]}
                }
                """,
        });
        Assert.Contains("source call stacks", Assert.Single(source.Warnings), StringComparison.Ordinal);
        Assert.Equal(12, source.Redirects.Count);
        Assert.Equal(12, source.Redirects.Select(static rule => rule.Match).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(5, source.Redirects.Select(static rule => rule.Action).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("/guest", source.Redirects[1].UnmatchedTarget);
        Assert.Equal("192.0.2.1,2001:db8::1", source.Redirects[6].Condition.Value);
        Assert.Equal("campaign", source.Redirects[9].Condition.Name);
        Assert.Equal("404", source.Redirects[10].Condition.Value);
        Assert.False(Assert.Single(source.Groups).Enabled);
        Assert.Equal("public", Assert.Single(source.Logs).Headers["X-Trace"]);
        Assert.DoesNotContain("Authorization", source.Logs[0].Headers.Keys);
        Assert.Equal(0, source.Settings!.RedirectLogDays);
        Assert.True(source.Settings.MonitorTrash);
        Assert.Equal("post", Assert.Single(source.Settings.MonitorTypes));
        var hourly = transfer.Parse(new ImportRequest { Content = """{"settings":{"redirect_cache":24}}""" });
        Assert.Equal(86_400, hourly.Settings!.HttpCacheSeconds);
        var noCache = transfer.Parse(new ImportRequest { Content = """{"settings":{"redirect_cache":-1}}""" });
        Assert.Equal(-1, noCache.Settings!.HttpCacheSeconds);
        Assert.Empty(noCache.Warnings);

        var complete = new ExportRequest { Sections = ["redirects", "groups", "logs", "errors_404", "settings"] };
        var json = transfer.Write(source, complete, now);
        Assert.Contains("2026-11-18T12:30:00", json.Content, StringComparison.Ordinal);
        Assert.Contains("\"netpress\"", json.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("rss-secret", json.Content, StringComparison.Ordinal);
        Assert.Contains("proxy-secret", json.Content, StringComparison.Ordinal);
        Assert.Contains("private-alias", json.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("request-secret", json.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("cookie-secret", json.Content, StringComparison.Ordinal);
        using (var backup = JsonDocument.Parse(json.Content))
            Assert.Equal(["post", "trash"], backup.RootElement.GetProperty("settings").GetProperty("monitor_types").EnumerateArray().Select(static item => item.GetString()));
        var restored = transfer.Parse(new ImportRequest { Content = json.Content });
        Assert.Empty(restored.Warnings);
        // 字段存在性与导入警告属于本次来源元数据，不影响完整备份的数据往返。
        var sourceData = JsonSerializer.SerializeToNode(source, RedirectionJson.Default.TransferBundle)!.AsObject();
        var restoredData = JsonSerializer.SerializeToNode(restored, RedirectionJson.Default.TransferBundle)!.AsObject();
        foreach (var data in new[] { sourceData, restoredData })
        {
            data.Remove("settingsFields");
            data.Remove("warnings");
        }
        Assert.True(JsonNode.DeepEquals(sourceData, restoredData));
        using (var selected = JsonDocument.Parse(transfer.Write(source, new ExportRequest(), now).Content))
        {
            Assert.False(selected.RootElement.TryGetProperty("groups", out _));
            Assert.False(selected.RootElement.TryGetProperty("settings", out _));
            Assert.False(selected.RootElement.TryGetProperty("logs", out _));
        }

        var plain = new RedirectRule
        {
            Url = "/中文,old",
            Target = "/new,\"quoted\"\nline",
            Title = "=SUM(1,2)",
            IgnoreCase = false,
            IgnoreSlash = false,
            Query = "pass",
            GroupId = 3,
            Hits = 9,
            Code = 307,
        };
        var csv = transfer.Write(new TransferBundle { Redirects = [plain, source.Redirects[5]] }, new ExportRequest { Format = "csv" }, now);
        Assert.Contains("[FORMULA] =SUM(1,2)", csv.Content, StringComparison.Ordinal);
        Assert.Contains(csv.Warnings, static value => value.Contains("condition", StringComparison.Ordinal));
        var csvRoundtrip = transfer.Parse(new ImportRequest { Format = "csv", Content = "\uFEFF" + csv.Content });
        Assert.Equal(JsonSerializer.Serialize(plain, RedirectionJson.Default.RedirectRule), JsonSerializer.Serialize(Assert.Single(csvRoundtrip.Redirects), RedirectionJson.Default.RedirectRule));
        var withoutHeader = transfer.Parse(new ImportRequest { Format = "csv", Content = "/old,/new,0,308,url\n", GroupId = 42 });
        Assert.Equal(42, Assert.Single(withoutHeader.Redirects).GroupId);
        Assert.Equal(308, withoutHeader.Redirects[0].Code);
        var originalCsv = transfer.Parse(new ImportRequest { Format = "csv", Content = "source,target,regex,code,type,hits,title\n/a,/b,0,301,url,0,[FORMULA] ＠danger\n/c,/d,0,301,url,0,[FORMULA] [FORMULA] literal\n" });
        Assert.Equal("＠danger", originalCsv.Redirects[0].Title);
        Assert.Equal("[FORMULA] literal", originalCsv.Redirects[1].Title);
        foreach (var section in new[] { "groups", "logs", "errors_404" })
        {
            var output = transfer.Write(source, new ExportRequest { Format = "csv", Sections = [section] }, now);
            var parsed = transfer.Parse(new ImportRequest { Format = "csv", Content = output.Content, Sections = [section] });
            Assert.Equal(1, parsed.Groups.Count + parsed.Logs.Count + parsed.Errors404.Count);
        }

        var apache = transfer.Parse(new ImportRequest
        {
            Format = "apache",
            Sections = ["redirects"],
            Content = """
                RewriteEngine On
                RewriteCond %{HTTP_USER_AGENT} ^Robot$ [NC]
                RewriteRule ^legacy/?$ /new [R=308,L,QSD]
                RewriteCond %{REQUEST_FILENAME} !-f
                RewriteRule ^blocked$ /must-not-become-unconditional [R=301,L]
                Redirect 301 /docs /guide
                RewriteRule ^internal$ /inside [L,QSD]
                """,
        });
        Assert.Equal(3, apache.Redirects.Count);
        Assert.Single(apache.Warnings);
        Assert.Equal("agent", apache.Redirects[0].Match);
        Assert.Equal("(?i)^Robot$", apache.Redirects[0].Condition.Value);
        Assert.True(apache.Redirects[0].IgnoreSlash);
        Assert.Equal("^/docs([^?]*)(?:\\?.*)?$", apache.Redirects[1].Url);
        Assert.Equal("/guide$1", apache.Redirects[1].Target);
        var apacheFile = transfer.Write(apache, new ExportRequest { Format = "apache" }, now);
        Assert.DoesNotContain("must-not-become-unconditional", apacheFile.Content, StringComparison.Ordinal);
        Assert.Equal(3, transfer.Parse(new ImportRequest { Format = "apache", Content = apacheFile.Content, Sections = ["redirects"] }).Redirects.Count);
        var nginx = transfer.Write(apache, new ExportRequest { Format = "nginx" }, now);
        Assert.Contains("$http_user_agent", nginx.Content, StringComparison.Ordinal);
        Assert.Contains("return 308", nginx.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("must-not-become-unconditional", nginx.Content, StringComparison.Ordinal);

        var redirects = transfer.Parse(new ImportRequest
        {
            Format = "redirects",
            Sections = ["redirects"],
            Content = """
                # portable rules
                /old /new 308
                /blog/* /news/:splat 302
                /rewrite /internal 200
                /user/:id /new/:id 301
                /country /special 301 Country=CN
                """,
        });
        Assert.Equal(2, redirects.Redirects.Count);
        Assert.Equal(3, redirects.Warnings.Count);
        Assert.Equal("^/blog/([^?]*)(?:\\?.*)?$", redirects.Redirects[1].Url);
        var splat = Regex.Match("/blog/entry?lang=zh", redirects.Redirects[1].Url, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        Assert.True(splat.Success);
        Assert.Equal("entry", splat.Groups[1].Value);
        var redirectsFile = transfer.Write(redirects, new ExportRequest { Format = "redirects" }, now);
        Assert.Contains("/blog/* /news/:splat 302", redirectsFile.Content, StringComparison.Ordinal);
        Assert.Equal(2, transfer.Parse(new ImportRequest { Format = "redirects", Content = redirectsFile.Content, Sections = ["redirects"] }).Redirects.Count);
        Assert.Contains(transfer.Write(source, new ExportRequest { Format = "redirects" }, now).Warnings, static warning => warning.Contains("skipped", StringComparison.Ordinal));

        var unsafeNative = transfer.Parse(new ImportRequest { Content = """{"redirects":[{"url":"/unsafe","match":"url","action":"url","target":"javascript:alert(1)"}]}""" });
        Assert.Equal("javascript:alert(1)", Assert.Single(unsafeNative.Redirects).Target);
        Assert.Throws<RedirectionException>(() => transfer.Parse(new ImportRequest { Content = "{broken" }));
        Assert.Throws<RedirectionException>(() => transfer.Parse(new ImportRequest { Content = """{"settings":[]} """ }));
        Assert.Throws<RedirectionException>(() => transfer.Parse(new ImportRequest { Format = "csv", Content = "source,target\n\"unclosed,/target" }));
        Assert.Throws<RedirectionException>(() => transfer.Write(source, new ExportRequest { Format = "csv", Sections = ["redirects", "groups"] }, now));
        Assert.Throws<RedirectionException>(() => transfer.Parse(new ImportRequest { Format = "redirects", Content = new string('x', 65_537) }));
    }

    [Fact]
    public void 原版部分设置迁移_保留响应头语义和有序IP来源_拒绝削弱代理信任边界()
    {
        var transfer = new RedirectionTransfer();
        var now = new DateTimeOffset(2026, 11, 18, 13, 0, 0, TimeSpan.Zero);
        var imported = transfer.Parse(new ImportRequest
        {
            Content = """
                {"settings":{"expire_redirect":90,"flag_regex":true,"flag_query":"exactorder",
                "ip_headers":["HTTP_X_FORWARDED_FOR","HTTP_X_REAL_IP","REMOTE_ADDR"],"ip_proxy":["192.0.2.0/24"],
                "headers":[{"type":"Custom","headerName":"X-Site","headerValue":"all","location":"site","headerSettings":{}},
                {"type":"Custom","headerName":"X-Redirect","headerValue":"redirect","location":"redirect","headerSettings":{}}]}}
                """,
        });
        Assert.Empty(imported.Warnings);
        Assert.Equal(["defaultQuery", "defaultRegex", "ipSource", "ipSources", "redirectLogDays", "site.headers", "trustedProxies"], imported.SettingsFields);
        var settings = imported.Settings!;
        Assert.True(settings.DefaultRegex);
        Assert.Equal("exactorder", settings.DefaultQuery);
        Assert.Equal(["X-FORWARDED-FOR", "X-REAL-IP", "REMOTE_ADDR"], settings.IpSources);
        Assert.Equal(settings.IpSources[0], settings.IpSource);
        Assert.Equal(["all", "redirect"], settings.Site.Headers.Select(static header => header.Location));
        settings.Site.Headers = [.. settings.Site.Headers, new SiteHeader { Name = "X-Pages", Value = "pages", Location = "site" }];
        var file = transfer.Write(imported, new ExportRequest { Sections = ["settings"] }, now);
        Assert.Contains(file.Warnings, static warning => warning.Contains("page-only", StringComparison.Ordinal));
        Assert.Contains(file.Warnings, static warning => warning.Contains("parameter order", StringComparison.Ordinal));
        using (var json = JsonDocument.Parse(file.Content))
        {
            var original = json.RootElement.GetProperty("settings");
            Assert.True(original.GetProperty("flag_regex").GetBoolean());
            Assert.Equal(["HTTP_X_FORWARDED_FOR", "HTTP_X_REAL_IP", "REMOTE_ADDR"], original.GetProperty("ip_headers").EnumerateArray().Select(static item => item.GetString()));
            var headers = original.GetProperty("headers");
            Assert.Equal(2, headers.GetArrayLength());
            Assert.Equal("Custom", headers[0].GetProperty("type").GetString());
            Assert.Equal("X-Site", headers[0].GetProperty("headerName").GetString());
            Assert.Equal("site", headers[0].GetProperty("location").GetString());
            var native = original.GetProperty("netpress").GetProperty("site").GetProperty("headers");
            Assert.Equal(3, native.GetArrayLength());
            Assert.Equal("X-Pages", native[2].GetProperty("name").GetString());
            Assert.False(native[2].TryGetProperty("headerName", out _));
        }
        var restored = transfer.Parse(new ImportRequest { Content = file.Content });
        Assert.Equal(JsonSerializer.Serialize(settings, RedirectionJson.Default.RedirectionSettings), JsonSerializer.Serialize(restored.Settings, RedirectionJson.Default.RedirectionSettings));
        Assert.DoesNotContain("version", restored.SettingsFields!);
        Assert.DoesNotContain("setupComplete", restored.SettingsFields!);

        var unsafeHeaders = transfer.Parse(new ImportRequest { Content = """{"settings":{"flag_regex":true,"expire_redirect":30,"ip_headers":["HTTP_X_FORWARDED_FOR"]}}""" });
        Assert.Equal(["defaultRegex", "redirectLogDays"], unsafeHeaders.SettingsFields);
        Assert.Contains("Existing IP settings are preserved", Assert.Single(unsafeHeaders.Warnings), StringComparison.Ordinal);
        var cleared = transfer.Parse(new ImportRequest { Content = """{"settings":{"netpress":{"site":{"headers":[],"aliases":null},"autoTarget":""}}}""" });
        Assert.Equal(["autoTarget", "site.aliases", "site.headers"], cleared.SettingsFields);
        Assert.Empty(cleared.Settings!.AutoTarget);
        Assert.Empty(cleared.Settings.Site.Aliases);
        Assert.Empty(cleared.Settings.Site.Headers);

        // 单一来源的旧版原生备份仍能完整恢复，显式空的新列表则可清除来源。
        var legacy = new TransferBundle { Settings = new RedirectionSettings { IpSource = "X-Real-IP", TrustedProxies = ["192.0.2.1"] } };
        var legacyFile = transfer.Write(legacy, new ExportRequest { Sections = ["settings"] }, now);
        var legacyRestored = transfer.Parse(new ImportRequest { Content = legacyFile.Content });
        Assert.Equal("X-Real-IP", legacyRestored.Settings!.IpSource);
        Assert.Empty(legacyRestored.Settings.IpSources);
        var clearedIp = transfer.Parse(new ImportRequest { Content = """{"settings":{"netpress":{"ipSources":[]}}}""" });
        Assert.Equal(["ipSource", "ipSources"], clearedIp.SettingsFields);
        Assert.Equal("REMOTE_ADDR", clearedIp.Settings!.IpSource);
    }

    [Fact]
    public void 跨平台增强规则保持原生往返_日志显示列投影不改变完整备份和分组摘要()
    {
        var transfer = new RedirectionTransfer();
        var now = new DateTimeOffset(2026, 11, 18, 13, 30, 0, TimeSpan.Zero);
        var bundle = new TransferBundle
        {
            Redirects = [
                new RedirectRule { Id = 1, Url = "/ip", Target = "/yes", Match = "ip", Condition = new RuleCondition { Value = "192.0.2.0/24" } },
                new RedirectRule { Id = 2, Url = "/role", Target = "/yes", Match = "role", Condition = new RuleCondition { Value = "editor,author" } },
                new RedirectRule { Id = 3, Url = "/language", Target = "/yes", Match = "language", Condition = new RuleCondition { Value = "en,*" } },
                new RedirectRule { Id = 4, Url = "^/regex$", Target = "/yes", Regex = true, Query = "ignore" },
                new RedirectRule { Id = 5, Url = "/ordered?a=1&b=2", Target = "/yes", Query = "exactorder", IgnoreCase = false, IgnoreSlash = false },
                new RedirectRule { Id = 6, Url = "/login", Match = "login", Action = "error", Code = 403 },
            ],
            Logs = [new RedirectLog { Id = 9, CreatedAt = now.UtcDateTime, Url = "/old", Target = "/new", Code = 301,
                Domain = "example.test", RedirectBy = "redirection", IpAnonymized = true, Headers = new Dictionary<string, string> { ["X-Trace"] = "public", ["Authorization"] = "secret" } }],
        };
        var rules = transfer.Write(bundle, new ExportRequest(), now);
        Assert.Equal(6, rules.Warnings.Count);
        foreach (var reason in new[] { "CIDR", "multiple alternatives", "parent-language", "regex query", "parameter order", "login conditions" })
            Assert.Contains(rules.Warnings, warning => warning.Contains(reason, StringComparison.Ordinal));
        var restored = transfer.Parse(new ImportRequest { Content = rules.Content });
        Assert.Empty(restored.Warnings);
        Assert.Equal(6, restored.Redirects.Count);
        for (var index = 0; index < bundle.Redirects.Count; index++)
            Assert.Equal(JsonSerializer.Serialize(bundle.Redirects[index], RedirectionJson.Default.RedirectRule), JsonSerializer.Serialize(restored.Redirects[index], RedirectionJson.Default.RedirectRule));
        var ordered = new TransferBundle { Redirects = [new RedirectRule { Url = "/ordered", Target = "/yes", Query = "exactorder", IgnoreCase = false, IgnoreSlash = false }] };
        var csvRule = transfer.Write(ordered, new ExportRequest { Format = "csv" }, now);
        Assert.Equal("exactorder", Assert.Single(transfer.Parse(new ImportRequest { Format = "csv", Content = csvRule.Content }).Redirects).Query);
        var apache = transfer.Write(ordered, new ExportRequest { Format = "apache" }, now);
        Assert.Contains("RewriteCond %{QUERY_STRING} ^$", apache.Content, StringComparison.Ordinal);
        Assert.Contains("# Exported redirects: 1", apache.Content, StringComparison.Ordinal);

        using (var projected = JsonDocument.Parse(transfer.Write(bundle, new ExportRequest { Sections = ["logs"], Columns = ["url", "code", "headers"] }, now).Content))
        {
            var row = projected.RootElement.GetProperty("logs")[0];
            Assert.Equal(["url", "http_code", "request_data"], row.EnumerateObject().Select(static item => item.Name));
            Assert.Equal("public", row.GetProperty("request_data").GetProperty("X-Trace").GetString());
            Assert.False(row.GetProperty("request_data").TryGetProperty("Authorization", out _));
        }
        var csv = transfer.Write(bundle, new ExportRequest { Format = "csv", Sections = ["logs"], Columns = ["code", "url"] }, now);
        Assert.Equal("\"http_code\",\"url\"\n\"301\",\"/old\"\n", csv.Content.Replace("\r\n", "\n", StringComparison.Ordinal));
        var backup = transfer.Parse(new ImportRequest { Content = transfer.Write(bundle, new ExportRequest { Sections = ["logs"] }, now).Content });
        var log = Assert.Single(backup.Logs);
        Assert.Equal(now.UtcDateTime, log.CreatedAt);
        Assert.Equal("example.test", log.Domain);
        Assert.Equal("redirection", log.RedirectBy);
        Assert.True(log.IpAnonymized);
        Assert.Equal("public", log.Headers["X-Trace"]);
        using (var summary = JsonDocument.Parse(transfer.Write(bundle, new ExportRequest { Sections = ["logs"], Columns = ["code"], Query = new TableQuery { GroupBy = "url" } }, now).Content))
            Assert.Equal(["url", "count"], summary.RootElement.GetProperty("items")[0].EnumerateObject().Select(static item => item.Name));
        Assert.Throws<RedirectionException>(() => transfer.Write(bundle, new ExportRequest { Sections = ["logs"], Columns = ["unknown"] }, now));
        Assert.Throws<RedirectionException>(() => transfer.Write(bundle, new ExportRequest { Sections = ["redirects"], Columns = ["url"] }, now));
    }
}
