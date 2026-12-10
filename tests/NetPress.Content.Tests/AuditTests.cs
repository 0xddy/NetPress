using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Audit;
using NetPress.Data;
using NetPress.Modules.Audit;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Settings;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 审计日志（35 P26）：内置模块从 Action 钩子消费（用户、登录、内容、设置、插件各记什么）；
/// REST 的查询与筛选、CSV 导出与能力，再在同一个站点上看媒体与术语各记一行、媒体不因内容钩子重复。
/// </summary>
public sealed class AuditTests
{
    private const string SeoId = "netpress.seo";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 钩子写进审计日志_动作人与对象都对()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(SeoPlugin), typeof(AuditPlugin), typeof(SensitiveSettingsTestPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var adminId = users.Admin.GetUserId()!.Value;

        // 同一描述再次激活会读取审计快照，已有公开页面的版本应保持不变。
        var originalShell = site.Shell;
        var version = await originalShell.Services.GetRequiredKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider)).ReadAsync(Ct);
        var reloaded = await site.ShellHost.ReloadAsync(originalShell.Descriptor, Ct);
        Assert.True(reloaded.Succeeded, reloaded.Error?.Message);
        Assert.NotSame(originalShell, site.Shell);
        Assert.Equal(version, await site.Shell.Services.GetRequiredKeyedService<DatabaseCacheRevision>(typeof(IPublicPageRevisionProvider)).ReadAsync(Ct));

        // 建用户是在作用域里直接调 IUserDirectory 的，没有 HTTP 身份，所以记成系统
        var seeded = await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.User, Action = AuditActions.Create });
        Assert.Equal(5, seeded.Total);
        Assert.All(seeded.Items, static e => Assert.True(e.IsSystem));
        Assert.Contains(seeded.Items, static e => e.ObjectTitle is not null && e.ObjectTitle.Contains("（admin）", StringComparison.Ordinal));

        // 登录：cookie 方式，动作人就是登录的那个人（此刻请求身份还是匿名）
        var login = await ApiClient.SendAsync(site, "POST", "/api/v1/account/login", new { userName = "admin", password = TestUsers.Password }, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, login.StatusCode);
        var loginEntry = Assert.Single((await QueryAsync(site, new AuditQuery { Action = AuditActions.Login })).Items);
        Assert.Equal(adminId, loginEntry.UserId);
        Assert.Equal("admin", loginEntry.UserName);
        Assert.Equal(AuditObjectTypes.User, loginEntry.ObjectType);
        Assert.Equal("cookie", loginEntry.Details!.Value.GetProperty("method").GetString());

        // 写入方给的 IP 落库前统一归一：IPv4 映射的 IPv6 地址写回 IPv4（审计模块拿到的是原样的 RemoteIpAddress）
        await using (var scope = site.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IAuditLog>().AppendAsync(new AuditEntryDraft { Action = "probe", ObjectType = "probe", Ip = "::ffff:10.1.2.3" }, Ct);
        }

        Assert.Equal("10.1.2.3", Assert.Single((await QueryAsync(site, new AuditQuery { Action = "probe" })).Items).Ip);

        // 新建内容：一行 create，动作人是请求里的用户，详情带标题
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "审计测试稿", text = "第一段" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);
        var postId = ApiClient.Json(created).GetProperty("id").GetInt64();
        var createEntry = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = "content", Action = AuditActions.Create })).Items);
        Assert.Equal(AuditObjectTypes.Content("post"), createEntry.ObjectType);
        Assert.Equal(postId.ToString(CultureInfo.InvariantCulture), createEntry.ObjectId);
        Assert.Equal("审计测试稿", createEntry.ObjectTitle);
        Assert.Equal(adminId, createEntry.UserId);
        Assert.Equal("状态：草稿", createEntry.Summary);
        Assert.Equal("审计测试稿", createEntry.Details!.Value.GetProperty("title").GetProperty("after").GetString());

        // 改标题 + 发布：update 记改了哪些，publish 单独一行
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", $"/api/v1/content/post/{postId}", new { title = "审计测试稿 2", status = "published" }, users.Admin, cancellationToken: Ct)).StatusCode);
        var update = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = "content", Action = AuditActions.Update })).Items);
        Assert.Equal("改了：标题", update.Summary);
        Assert.Equal("审计测试稿", update.Details!.Value.GetProperty("title").GetProperty("before").GetString());
        var publish = Assert.Single((await QueryAsync(site, new AuditQuery { Action = AuditActions.Publish })).Items);
        Assert.Equal(postId.ToString(CultureInfo.InvariantCulture), publish.ObjectId);
        Assert.Equal("已发布", publish.Summary);

        // 改设置：记键与改了哪些属性，带前后值
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/v1/settings/netpress.seo", new { twitterSite = "@netpress", openGraph = false }, users.Admin, cancellationToken: Ct)).StatusCode);
        // （另一行是站点启动时系统记下的默认分类 netpress.default-terms）
        var settings = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Settings })).Items, static e => !e.IsSystem);
        Assert.Equal("netpress.seo", settings.ObjectId);
        Assert.Contains("twitterSite", settings.Summary, StringComparison.Ordinal);
        Assert.Equal("\"@netpress\"", settings.Details!.Value.GetProperty("twitterSite").GetProperty("after").GetString());
        Assert.Equal(adminId, settings.UserId);

        // 彻底删除
        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "DELETE", $"/api/v1/content/post/{postId}", null, users.Admin, cancellationToken: Ct)).StatusCode);
        var deleted = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = "content", Action = AuditActions.Delete })).Items);
        Assert.Equal(postId.ToString(CultureInfo.InvariantCulture), deleted.ObjectId);

        // 停用插件：Shell 重建后比对站点描述，记一行 disable。夹具只把 Shell 起到初始描述，先补存一次，否则存新版本必冲突
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<NetPress.Kernel.Shells.IShellDescriptorStore>();
            if (await store.LoadAsync(Ct) is null)
            {
                await store.SaveAsync(site.Shell.Descriptor, Ct);
            }
        }

        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "POST", $"/api/v1/admin/plugins/{SeoId}/disable", null, users.Admin, cancellationToken: Ct)).StatusCode);
        var disabled = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Plugin })).Items);
        Assert.Equal(AuditActions.Disable, disabled.Action);
        Assert.Equal(SeoId, disabled.ObjectId);
        Assert.Equal(adminId, disabled.UserId);

        // 动作人下拉的数据：系统 + admin
        var actors = await ActorsAsync(site);
        Assert.Contains(actors, static a => a.UserId is null);
        Assert.Contains(actors, a => a.UserId == adminId && a.UserName == "admin");

        // 高并发突发写入超过单批上限（64 条）后立即查询，微批消费 + 读前自动刷空须保证零丢失。
        await using (var burstScope = site.CreateScope())
        {
            var audit = burstScope.ServiceProvider.GetRequiredService<IAuditLog>();
            var writes = Enumerable.Range(1, 80)
                .Select(i => audit.AppendAsync(new AuditEntryDraft
                {
                    Action = "burst",
                    ObjectType = "probe",
                    ObjectId = i.ToString(CultureInfo.InvariantCulture),
                    Summary = $"burst-{i}",
                }, Ct));
            await Task.WhenAll(writes);
        }

        var burstResult = await QueryAsync(site, new AuditQuery { Action = "burst", ObjectType = "probe" });
        Assert.Equal(80, burstResult.Total);

        // —— 步骤：内置 *key / *keys 启发式、插件自定义敏感路径声明、整组设置脱敏、Content 字段脱敏与非法声明快速失败 ——
        await VerifySettingsAndFieldRedactionAsync(site);
    }

    [Fact]
    public async Task REST筛选与CSV导出要诊断能力_媒体与术语各记一行()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AuditPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var adminId = users.Admin.GetUserId()!.Value;
        var created = await ApiClient.SendAsync(site, "POST", "/api/v1/content/post", new { title = "导出用稿" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode);

        // —— 步骤：能力与分页头 ——
        // 匿名 401，订阅者 403，管理员 200 并带分页头
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.GetAsync(site, "/api/v1/admin/audit", cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/audit", users.Subscriber, cancellationToken: Ct)).StatusCode);
        var all = await ApiClient.GetAsync(site, "/api/v1/admin/audit", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, all.StatusCode);
        // 5 个用户 + 站点启动时建默认分类（术语一行、记默认分类的设置一行）+ 新建内容
        Assert.Equal("8", all.Headers["X-Total-Count"].ToString());
        var items = ApiClient.Json(all).GetProperty("items");
        Assert.Equal(8, items.GetArrayLength());
        // 最新的在最前
        Assert.Equal(AuditObjectTypes.Content("post"), items[0].GetProperty("objectType").GetString());

        // —— 步骤：筛选 ——
        // objectType 写前缀就包含子类型；user 筛动作人；action 筛动作
        Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/audit?objectType=content", users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        Assert.Equal(5, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/audit?objectType=user", users.Admin, cancellationToken: Ct)).GetProperty("items").GetArrayLength());
        Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/admin/audit?user={adminId.ToString(CultureInfo.InvariantCulture)}", users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        Assert.Equal(7, ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/audit?user=0", users.Admin, cancellationToken: Ct)).GetProperty("items").GetArrayLength());
        Assert.Single(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/audit?q=导出用稿", users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/audit?action=login", users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());

        // 时间范围：只写日期时按 UTC 当天算
        var today = factory.Fixture.Clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Equal(8, ApiClient.Json(await ApiClient.GetAsync(site, $"/api/v1/admin/audit?from={today}&to={today}", users.Admin, cancellationToken: Ct)).GetProperty("items").GetArrayLength());
        Assert.Empty(ApiClient.Json(await ApiClient.GetAsync(site, "/api/v1/admin/audit?from=2000-01-01&to=2000-01-01", users.Admin, cancellationToken: Ct)).GetProperty("items").EnumerateArray());

        // —— 步骤：CSV 导出 ——
        // UTF-8 带 BOM、中文表头、同样的筛选
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/audit.csv", users.Subscriber, cancellationToken: Ct)).StatusCode);
        var csv = await ApiClient.GetAsync(site, "/api/v1/admin/audit.csv?objectType=content", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, csv.StatusCode);
        Assert.Contains("text/csv", csv.Headers.ContentType.ToString(), StringComparison.Ordinal);
        Assert.StartsWith(Encoding.UTF8.GetString(Encoding.UTF8.GetPreamble()), csv.Body, StringComparison.Ordinal);
        Assert.Contains("时间,用户 ID,用户,动作,对象类型,对象 ID,对象标题,摘要,IP,详情", csv.Body, StringComparison.Ordinal);
        Assert.Contains("\"导出用稿\"", csv.Body, StringComparison.Ordinal);
        // 只导出筛选命中的那一行：建用户的记录（对象类型 user）不在里面
        Assert.DoesNotContain(",\"user\",", csv.Body, StringComparison.Ordinal);
        Assert.Equal(2, csv.Body.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        // —— 步骤：媒体与术语各记一行，媒体不因内容钩子重复 ——
        var (body, contentType) = ApiClient.Multipart("file", "cover.png", ApiClient.Pixel, "image/png", ("title", "封面"));
        var uploaded = await site.SendAsync(new TestRequest("/api/v1/media") { Method = "POST", User = users.Admin, RawBody = body, ContentType = contentType }, Ct);
        Assert.Equal(StatusCodes.Status201Created, uploaded.StatusCode);
        var media = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Media })).Items);
        Assert.Equal(AuditActions.Create, media.Action);
        Assert.Equal("cover.png", media.ObjectTitle);
        Assert.Empty((await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Content("media") })).Items);

        var term = await ApiClient.SendAsync(site, "POST", "/api/v1/terms/category", new { name = "装备" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status201Created, term.StatusCode);
        // 站点启动时系统建的默认分类「未分类」也有一行（动作人是系统）
        var terms = (await QueryAsync(site, new AuditQuery { ObjectType = "term" })).Items;
        Assert.Contains(terms, static e => e.IsSystem && e.ObjectTitle == "未分类");
        var entry = Assert.Single(terms, static e => !e.IsSystem);
        Assert.Equal(AuditObjectTypes.Term("category"), entry.ObjectType);
        Assert.Equal("装备", entry.ObjectTitle);

        // —— 步骤：REST JSON 与 CSV 导出不能泄露 *key 敏感值 ——
        await using (var scope = site.CreateScope())
        {
            using var doc = JsonDocument.Parse("""{"masterKey":"REST_SECRET_KEY_999","publicName":"rest-ok"}""");
            await scope.ServiceProvider.GetRequiredService<ISettingStore>().SaveAsync("acme.rest-keys", doc.RootElement.Clone(), cancellationToken: Ct);
        }

        var settingsJson = await ApiClient.GetAsync(site, "/api/v1/admin/audit?objectType=settings", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, settingsJson.StatusCode);
        Assert.DoesNotContain("REST_SECRET_KEY_999", settingsJson.Body, StringComparison.Ordinal);
        Assert.Contains("rest-ok", settingsJson.Body, StringComparison.Ordinal);

        var settingsCsv = await ApiClient.GetAsync(site, "/api/v1/admin/audit.csv?objectType=settings", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, settingsCsv.StatusCode);
        Assert.DoesNotContain("REST_SECRET_KEY_999", settingsCsv.Body, StringComparison.Ordinal);
        Assert.Contains("rest-ok", settingsCsv.Body, StringComparison.Ordinal);
    }

    private static async Task VerifySettingsAndFieldRedactionAsync(TestSite site)
    {
        // 非法声明必须在构建期快速失败
        Assert.Throws<ArgumentException>(static () => AuditSensitiveSetting.ForFields("BadKey", ["pin"]));
        Assert.Throws<ArgumentException>(static () => AuditSensitiveSetting.ForFields("acme.bad", []));
        Assert.Throws<ArgumentException>(static () => AuditSensitiveSetting.ForFields("acme.bad", ["*"]));
        Assert.Throws<ArgumentException>(static () => AuditSensitiveSetting.ForFields("acme.bad", ["foo*bar"]));
        Assert.Throws<ArgumentException>(static () => AuditSensitiveSetting.ForFields("acme.bad", ["a..b"]));
        Assert.Throws<ArgumentException>(static () => AuditSensitiveSetting.ForFields("acme.bad", ["a\\xb"]));

        // 1) 内置 *key / *keys 启发式与非敏感边界
        const string keysSetting = "acme.keys";
        string[] keySentinels =
        [
            "OLD_RAW_KEY", "NEW_RAW_KEY",
            "OLD_MASTER_KEY", "NEW_MASTER_KEY",
            "OLD_SNAKE_KEY", "NEW_SNAKE_KEY",
            "OLD_DASH_KEY", "NEW_DASH_KEY",
            "OLD_SSH_KEY", "NEW_SSH_KEY",
            "OLD_SIGN_KEYS", "NEW_SIGN_KEYS",
            "OLD_COMP_KEY", "NEW_COMP_KEY",
        ];
        await using (var scope = site.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingStore>();
            using var v1 = JsonDocument.Parse("""
                {
                  "key": "OLD_RAW_KEY",
                  "masterKey": "OLD_MASTER_KEY",
                  "master_key": "OLD_SNAKE_KEY",
                  "api-key": "OLD_DASH_KEY",
                  "SSHKey": "OLD_SSH_KEY",
                  "signingKeys": ["OLD_SIGN_KEYS"],
                  "masterkey": "OLD_COMP_KEY",
                  "keywords": "public-keywords-1",
                  "metaKeywords": "public-meta-1",
                  "keyphrase": "public-phrase-1",
                  "akismetKeyStatus": "valid-1",
                  "hotkey": "Ctrl-K",
                  "monkey": "banana",
                  "HOTKEY": "Alt-K",
                  "keyName": "primary"
                }
                """);
            await settings.SaveAsync(keysSetting, v1.RootElement.Clone(), cancellationToken: Ct);

            using var v2 = JsonDocument.Parse("""
                {
                  "key": "NEW_RAW_KEY",
                  "masterKey": "NEW_MASTER_KEY",
                  "master_key": "NEW_SNAKE_KEY",
                  "api-key": "NEW_DASH_KEY",
                  "SSHKey": "NEW_SSH_KEY",
                  "signingKeys": ["NEW_SIGN_KEYS"],
                  "masterkey": "NEW_COMP_KEY",
                  "keywords": "public-keywords-2",
                  "metaKeywords": "public-meta-2",
                  "keyphrase": "public-phrase-2",
                  "akismetKeyStatus": "valid-2",
                  "hotkey": "Ctrl-P",
                  "monkey": "peach",
                  "HOTKEY": "Alt-P",
                  "keyName": "secondary"
                }
                """);
            await settings.SaveAsync(keysSetting, v2.RootElement.Clone(), cancellationToken: Ct);
        }

        var keyEntries = (await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Settings }))
            .Items.Where(static e => e.ObjectId == keysSetting).ToList();
        Assert.Equal(2, keyEntries.Count);
        foreach (var item in keyEntries)
        {
            var serialized = item.Summary + "\n" + item.Details?.GetRawText();
            foreach (var sentinel in keySentinels)
            {
                Assert.DoesNotContain(sentinel, serialized, StringComparison.Ordinal);
            }
        }

        var latestKeys = keyEntries[0].Details!.Value.GetRawText();
        foreach (var visible in new[] { "public-keywords-2", "public-meta-2", "public-phrase-2", "valid-2", "Ctrl-P", "peach", "Alt-P", "secondary" })
        {
            Assert.Contains(visible, latestKeys, StringComparison.Ordinal);
        }

        // 2) 插件多段追加声明（裸名任意深度 + 数组/字典 * 通配 + 转义点 + 兄弟字段明文保留 + 仅密文轮换保留事件）
        const string customMailKey = "acme.custom-mail";
        string[] mailSentinels =
        [
            "OLD_PIN_TOP", "NEW_PIN_TOP",
            "OLD_PIN_NESTED", "NEW_PIN_NESTED",
            "OLD_CONN_DSN", "NEW_CONN_DSN",
            "OLD_AUTH_CODE", "NEW_AUTH_CODE",
            "OLD_CIPHER", "NEW_CIPHER",
        ];
        await using (var scope = site.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingStore>();
            using var m1 = JsonDocument.Parse("""
                {
                  "legacyPin": "OLD_PIN_TOP",
                  "nested": { "legacyPin": "OLD_PIN_NESTED" },
                  "connections": [ { "host": "smtp1.example.test", "dsn": "OLD_CONN_DSN" } ],
                  "providers": { "primary": { "authCode": "OLD_AUTH_CODE", "label": "main-provider" } },
                  "meta.v1": { "cipher": "OLD_CIPHER" },
                  "diagnostics": { "dsn": "diag-public-value" }
                }
                """);
            await settings.SaveAsync(customMailKey, m1.RootElement.Clone(), cancellationToken: Ct);

            using var m2 = JsonDocument.Parse("""
                {
                  "legacyPin": "NEW_PIN_TOP",
                  "nested": { "legacyPin": "NEW_PIN_NESTED" },
                  "connections": [ { "host": "smtp1.example.test", "dsn": "NEW_CONN_DSN" } ],
                  "providers": { "primary": { "authCode": "NEW_AUTH_CODE", "label": "main-provider" } },
                  "meta.v1": { "cipher": "NEW_CIPHER" },
                  "diagnostics": { "dsn": "diag-public-value-2" }
                }
                """);
            await settings.SaveAsync(customMailKey, m2.RootElement.Clone(), cancellationToken: Ct);
        }

        var mailEntries = (await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Settings }))
            .Items.Where(static e => e.ObjectId == customMailKey).ToList();
        Assert.Equal(2, mailEntries.Count);
        foreach (var item in mailEntries)
        {
            Assert.NotNull(item.Details);
            var serialized = item.Summary + "\n" + item.Details.Value.GetRawText();
            foreach (var sentinel in mailSentinels)
            {
                Assert.DoesNotContain(sentinel, serialized, StringComparison.Ordinal);
            }
        }

        // 公开字段在 Details 中照常保留（创建与更新都应保留未被声明路径命中的同名字段 diagnostics.dsn）
        var createMailDetails = mailEntries[1].Details!.Value.GetRawText();
        var latestMailDetails = mailEntries[0].Details!.Value.GetRawText();
        Assert.Contains("diag-public-value", createMailDetails, StringComparison.Ordinal);
        Assert.Contains("smtp1.example.test", latestMailDetails, StringComparison.Ordinal);
        Assert.Contains("main-provider", latestMailDetails, StringComparison.Ordinal);
        Assert.Contains("diag-public-value-2", latestMailDetails, StringComparison.Ordinal);

        // 3) 整组设置脱敏（对象创建 → 标量更新 → 删除，全部只留元数据）
        const string vaultKey = "acme.vault";
        await using (var scope = site.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingStore>();
            using var obj = JsonDocument.Parse("""{"blob":"VAULT_SECRET_1","nested":{"pin":"VAULT_PIN_1"}}""");
            await settings.SaveAsync(vaultKey, obj.RootElement.Clone(), cancellationToken: Ct);
            using var scalar = JsonDocument.Parse("\"VAULT_SCALAR_2\"");
            await settings.SaveAsync(vaultKey, scalar.RootElement.Clone(), cancellationToken: Ct);
            Assert.True(await settings.DeleteAsync(vaultKey, Ct));
        }

        var vaultEntries = (await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Settings }))
            .Items.Where(static e => e.ObjectId == vaultKey).ToList();
        Assert.Equal(3, vaultEntries.Count);
        foreach (var item in vaultEntries)
        {
            Assert.Null(item.Details);
            foreach (var leaked in new[] { "VAULT_SECRET_1", "VAULT_PIN_1", "VAULT_SCALAR_2", "nested", "blob" })
            {
                Assert.DoesNotContain(leaked, item.Summary, StringComparison.Ordinal);
            }
        }

        // 4) 内容字段 fields.* 内置脱敏
        await using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            using var secretVal = JsonDocument.Parse("\"CONTENT_MASTER_KEY_SECRET\"");
            using var keywordsVal = JsonDocument.Parse("\"public-content-keywords\"");
            var saved = await contents.SaveAsync(new ContentDraft("secret-note")
            {
                Title = "带敏感字段的内容",
                Status = ContentStatus.Published,
                Fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
                {
                    ["master_key"] = secretVal.RootElement.Clone(),
                    ["keywords"] = keywordsVal.RootElement.Clone(),
                },
            }, Ct);
            Assert.False(saved.Vetoed);
        }

        var noteEntry = Assert.Single((await QueryAsync(site, new AuditQuery { ObjectType = AuditObjectTypes.Content("secret-note") })).Items);
        var noteText = noteEntry.Summary + "\n" + noteEntry.Details?.GetRawText();
        Assert.DoesNotContain("CONTENT_MASTER_KEY_SECRET", noteText, StringComparison.Ordinal);
        Assert.Contains("public-content-keywords", noteText, StringComparison.Ordinal);
    }

    private sealed class SensitiveSettingsTestPlugin : Plugin
    {
        public override void ConfigureServices(IServiceCollection services, PluginContext context)
        {
            services.AddAuditSensitiveSettingFields("acme.custom-mail", "legacyPin", "connections.*.dsn");
            services.AddAuditSensitiveSettingFields("acme.custom-mail", "providers.*.authCode", "meta\\.v1.cipher");
            services.AddAuditSensitiveSetting("acme.vault");
        }

        public override void Configure(IShellBuilder shell)
        {
            shell.ContentTypes.Add("secret-note", static type => type
                .Label("保密便签")
                .ItemLabel("保密便签")
                .Fields(static f => f.Text("master_key", "主密钥").Text("keywords", "关键词")));
        }
    }

    private static async Task<AuditPage> QueryAsync(TestSite site, AuditQuery query)
    {
        await using var scope = site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditLog>().QueryAsync(query with { PageSize = AuditQuery.MaxPageSize }, Ct);
    }

    private static async Task<IReadOnlyList<AuditActor>> ActorsAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditLog>().ActorsAsync(Ct);
    }
}
