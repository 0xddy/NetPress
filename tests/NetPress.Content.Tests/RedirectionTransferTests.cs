using System.Text.Json;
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
        Assert.Empty(source.Warnings);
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
        Assert.Equal(JsonSerializer.Serialize(source, RedirectionJson.Default.TransferBundle), JsonSerializer.Serialize(restored, RedirectionJson.Default.TransferBundle));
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
}
