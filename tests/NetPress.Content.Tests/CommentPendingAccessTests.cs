using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Data;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Settings;
using NetPress.Sites;
using NetPress.Testing;
using NetPress.Users;
using Testcontainers.PostgreSql;

namespace NetPress.Contents.Tests;

/// <summary>单站贯通本人待审的签名、真实提交、身份隔离、缓存和两种前台评论视图。</summary>
public sealed class CommentPendingAccessTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 本人待审凭据限定身份文章时效并贯通表单区块主题分页与定位()
    {
        var capture = new PendingCapture();
        var postgres = Environment.GetEnvironmentVariable("NETPRESS_COMMENT_PENDING_POSTGRES") == "1";
        await using var container = postgres ? new PostgreSqlBuilder("postgres:17-alpine").Build() : null;
        if (container is not null)
            await container.StartAsync(Ct);
        IDatabaseProvider provider = postgres ? new PostgreSqlDatabaseProvider() : new SqliteDatabaseProvider();
        await using var factory = new SiteFactory(new CaptureProvider(provider, capture), container?.GetConnectionString());
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CommentsPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        await using var scope = site.CreateScope();
        var services = scope.ServiceProvider;
        var comments = services.GetRequiredService<ICommentStore>();
        var threads = Assert.IsAssignableFrom<ICommentThreadStore>(comments);
        var locations = Assert.IsAssignableFrom<ICommentLocationStore>(comments);
        var accessor = services.GetRequiredService<IHttpContextAccessor>();
        var access = services.GetRequiredService<ICommentPendingAccess>();
        var clock = factory.Fixture.Clock;
        var failures = new List<string>();
        var scene = B("comments", children: [B("comments-title"), B("comment-template", children: [B("comment-content"), B("comment-date"), B("comment-reply-link")]), B("comments-pagination", children: [B("comments-pagination-previous"), B("comments-pagination-numbers"), B("comments-pagination-next")])]);
        var tree = new BlockTree { Blocks = [scene, B("post-comments-form"), B("latest-comments", new { commentsToShow = 20, displayContent = "full" })] };
        var article = await ContentAsync("pending-scene", tree);
        var other = await ContentAsync("pending-other", tree);
        var locked = await ContentAsync("pending-locked", tree, "secret");
        var first = await Seed(article, "approved-first");
        var own = await Seed(article, "own-user-pending", CommentStatus.Pending, user: users.Author.GetUserId());
        var sibling = await Seed(article, "same-email-stranger-pending", CommentStatus.Pending);
        var last = await Seed(article, "approved-last");
        var reply = await Seed(article, "approved-reply", parent: first.Id);
        var ownReply = await Seed(article, "own-user-pending-reply", CommentStatus.Pending, first.Id, users.Author.GetUserId());
        var spam = await Seed(article, "own-spam-secret", CommentStatus.Spam, user: users.Author.GetUserId());
        var trash = await Seed(article, "own-trash-secret", CommentStatus.Trashed, user: users.Author.GetUserId());
        await Seed(other, "other-pending-secret", CommentStatus.Pending);
        await Seed(locked, "locked-pending-secret", CommentStatus.Pending, user: users.Author.GetUserId());
        var discussion = new DiscussionSettings { ModerateAll = true, ApproveKnown = false, Paginate = true, CommentsPerPage = 1, DefaultLastPage = false, ThreadDepth = 3 };
        await services.GetRequiredService<ISiteOptions>().SaveDiscussionAsync(discussion, Ct);

        // 真实防伪表单创建匿名待审；旧定位和旧凭据必须由本次成功提交替换。
        var formResponse = await site.SendAsync("/pending-scene", Ct);
        using var formPage = Parse(formResponse.Body);
        var form = formPage.QuerySelector(".np-post-comments-form form")!;
        Assert.NotNull(form);
        var fields = form.QuerySelectorAll("input[type=hidden]").ToDictionary(input => input.GetAttribute("name")!, input => input.GetAttribute("value")!);
        fields["authorName"] = "待审访客";
        fields["authorEmail"] = "same@example.com";
        fields["body"] = "submitted-pending-secret";
        fields["rememberCommenter"] = "yes";
        fields["returnUrl"] = "/pending-scene?cpage=99&tag=keep&unapproved=999&moderation-hash=old#stale";
        var submitted = await ApiClient.FormAsync(site, form.GetAttribute("action")!, fields, ApiClient.Headers(("Cookie", ApiClient.Cookie(formResponse, "np_csrf"))), Ct);
        Assert.Equal(302, submitted.StatusCode);
        var redirect = submitted.Headers.Location.ToString();
        var query = QueryHelpers.ParseQuery(redirect.Split('?', 2)[1].Split('#')[0]);
        var id = long.Parse(query["unapproved"].ToString(), CultureInfo.InvariantCulture);
        var pending = (await comments.GetAsync(id, Ct))!;
        var token = query["moderation-hash"].ToString();
        var remember = ApiClient.Cookie(submitted, "np_comment_author");
        var proof = Proof(id, token);
        Check(pending.Status == CommentStatus.Pending && pending.ContentId == article.Id, "真实提交必须保存待审");
        Check(query["cpage"] == "3" && query["tag"] == "keep" && query["unapproved"].Count == 1 && token != "old" && redirect.EndsWith($"#comment-{id}", StringComparison.Ordinal), "POST 应按刚签发的凭据定位第三页并替换旧参数和片段");

        // 先集中采集独立 HTTP 结果；最后统一断言，避免首次失败遮住其他安全证据。
        var httpCases = new (string Name, string Path, ClaimsPrincipal? User, string? Cookie, bool Visible)[]
        {
            ("anonymous", "/pending-scene?cpage=99", null, null, false),
            ("remember-only", "/pending-scene?cpage=99", null, remember, false),
            ("valid", "/pending-scene?cpage=3" + proof, null, null, true),
            ("forged-id", "/pending-scene?cpage=99" + Proof(sibling.Id, token), null, null, false),
            ("tampered", "/pending-scene?cpage=99" + Proof(id, token[..^4] + "xxxx"), null, null, false),
            ("missing-id", "/pending-scene?cpage=99&moderation-hash=" + Uri.EscapeDataString(token), null, null, false),
            ("missing-token", $"/pending-scene?cpage=99&unapproved={id}", null, null, false),
            ("duplicate-id", "/pending-scene?cpage=99" + proof + $"&unapproved={id}", null, null, false),
            ("duplicate-token", "/pending-scene?cpage=99" + proof + "&moderation-hash=" + Uri.EscapeDataString(token), null, null, false),
            ("cross-content", "/pending-other?cpage=99" + proof, null, null, false),
            ("other-user", "/pending-scene?cpage=99", users.Editor, null, false),
            ("owner", "/pending-scene?cpage=2", users.Author, null, false),
            ("locked", "/pending-locked?cpage=99" + proof, users.Author, null, false),
        };
        var responses = new Dictionary<string, TestResponse>();
        foreach (var item in httpCases)
            responses[item.Name] = await ApiClient.GetAsync(site, item.Path, item.User, item.Cookie is null ? null : ApiClient.Headers(("Cookie", item.Cookie)), Ct);
        var publicApi = await site.SendAsync($"/api/v1/content/post/{article.Id}/comments?x=1" + proof, Ct);
        var replyResponse = await site.SendAsync($"/pending-scene?cpage=3&replytocom={id}" + proof, Ct);
        foreach (var item in httpCases)
        {
            var response = responses[item.Name];
            Check(response.StatusCode == 200, item.Name + ": HTTP 200");
            using var doc = Parse(response.Body);
            Check((doc.QuerySelector(".wp-block-comments")?.TextContent.Contains(pending.Body, StringComparison.Ordinal) == true) == item.Visible, item.Name + ": 块正文凭据隔离");
            Check((doc.QuerySelector(".comments")?.TextContent.Contains(pending.Body, StringComparison.Ordinal) == true) == item.Visible, item.Name + ": 传统主题凭据隔离");
            foreach (var secret in new[] { sibling.Body, spam.Body, trash.Body, "other-pending-secret", "locked-pending-secret" })
                Check(!doc.Body!.TextContent.Contains(secret, StringComparison.Ordinal), item.Name + ": 禁止泄露 " + secret);
            if (item.Path.Contains("unapproved", StringComparison.Ordinal) || item.Path.Contains("moderation-hash", StringComparison.Ordinal) || item.User is not null)
                Check(response.Headers.CacheControl.ToString().Contains("no-store", StringComparison.Ordinal), item.Name + ": no-store");
        }
        Check(!publicApi.Body.Contains(pending.Body, StringComparison.Ordinal) && !publicApi.Body.Contains(own.Body, StringComparison.Ordinal), "公开 API 不返回任何待审");
        using (var valid = Parse(responses["valid"].Body))
        {
            Check(valid.QuerySelector(".wp-block-comments .comment-awaiting-moderation") is not null && valid.QuerySelector(".comments .comment-awaiting-moderation") is not null, "两种视图都应标记等待审核");
            Check(valid.QuerySelector(".wp-block-comments-title")?.TextContent.Contains('3') == true, "标题计数只包含三个 approved");
            Check(valid.QuerySelector(".wp-block-latest-comments")?.TextContent.Contains(pending.Body, StringComparison.Ordinal) != true, "最新评论不得列出 pending");
            foreach (var link in valid.QuerySelectorAll(".wp-block-comments a[href], .comments a.comment-reply-link"))
            {
                var href = link.GetAttribute("href")!;
                if (href.StartsWith("/pending-scene", StringComparison.Ordinal))
                    Check(href.Contains("moderation-hash=", StringComparison.Ordinal), "本人文章评论链接保留 proof: " + href);
            }
            Check(valid.QuerySelector(".np-post-comments-form [name=returnUrl]")?.GetAttribute("value")?.Contains("moderation-hash=", StringComparison.Ordinal) == true, "表单 returnUrl 保留 proof");
        }
        using (var remembered = Parse(responses["remember-only"].Body))
            Check(remembered.QuerySelector(".np-post-comments-form [name=authorEmail]")?.GetAttribute("value") == "same@example.com", "remember cookie 仍仅用于回填邮箱");
        using (var owner = Parse(responses["owner"].Body))
        {
            Check(owner.QuerySelector(".wp-block-comments")?.TextContent.Contains(own.Body, StringComparison.Ordinal) == true && owner.QuerySelector(".comments")?.TextContent.Contains(own.Body, StringComparison.Ordinal) == true, "本人登录两种视图可读自己的待审根");
            var latestLink = owner.QuerySelector($".wp-block-latest-comments__comment-link[href$='#comment-{last.Id}']")?.GetAttribute("href");
            Check(latestLink?.Contains("cpage=3", StringComparison.Ordinal) == true, "最新评论仍只列 approved，但链接位置计入本人待审根");
            Check(owner.QuerySelector(".wp-block-latest-comments")?.TextContent.Contains(own.Body, StringComparison.Ordinal) != true, "登录本人待审也不能进入最新评论");
        }
        using (var replyPage = Parse(replyResponse.Body))
        {
            Check(replyPage.QuerySelector(".np-post-comments-form [name=parentId]")?.GetAttribute("value") == id.ToString(CultureInfo.InvariantCulture), "有效 pending 可作为回复目标");
            Check(replyPage.QuerySelector(".np-post-comments-form .cancel-reply")?.GetAttribute("href")?.Contains("moderation-hash=", StringComparison.Ordinal) == true, "取消回复保留 proof");
        }

        // 使用同一存储作用域换身份和凭据，直接验证热缓存键与 SQL 形状。
        var context = Context();
        await using var readScope = site.CreateScope();
        threads = (ICommentThreadStore)readScope.ServiceProvider.GetRequiredService<ICommentStore>();
        locations = (ICommentLocationStore)threads;
        comments = threads;
        access = readScope.ServiceProvider.GetRequiredService<ICommentPendingAccess>();
        var threadQuery = new CommentThreadQuery(article.Id) { IncludeOwnPending = true };
        var locationQuery = new CommentLocationQuery([first.Id, last.Id, reply.Id, own.Id, ownReply.Id, pending.Id, sibling.Id, spam.Id, trash.Id], 1) { IncludeOwnPending = true, ChronologicalPages = true };
        var anonymous = await ReadThread(threadQuery, 2);
        Check(anonymous.Total == 2 && anonymous.ApprovedCount == 3 && Ids(anonymous).SequenceEqual(new[] { first.Id, reply.Id, last.Id }), "无 proof 的 SDK 仍 approved-only");
        await ReadThread(threadQuery, 0);
        context.Request.QueryString = new QueryString("?x=1" + proof);
        var signed = await ReadThread(threadQuery, 2);
        Check(signed.Total == 3 && signed.ApprovedCount == 3 && Ids(signed).Contains(id) && !Ids(signed).Contains(sibling.Id), "匿名 proof 只补签名的一条");
        await ReadThread(threadQuery, 0);
        var signedLocations = await ReadLocations(locationQuery, 1);
        Check(signedLocations[pending.Id].Page == 3 && !signedLocations.ContainsKey(own.Id) && !signedLocations.ContainsKey(sibling.Id), "位置按签名可见根分页");
        await ReadLocations(locationQuery, 0);
        var defaultPage = await ReadThread(threadQuery with { IncludeOwnPending = false }, 2);
        Check(!Ids(defaultPage).Contains(id), "SDK 默认开关关闭不补待审");
        var defaultLocations = await ReadLocations(locationQuery with { IncludeOwnPending = false }, 1);
        Check(!defaultLocations.ContainsKey(id), "定位默认开关关闭不补待审");
        Check(access.Read() == pending.Ref, "GET 完整凭据读取受信引用");
        Check(access.Preserve("/pending-other?unapproved=8&moderation-hash=old#comments", other.Id) == "/pending-other#comments", "不能把 proof 传播到别篇并清除陈旧 proof");
        context.Request.QueryString = QueryString.Empty;
        SetIdentity(users.Author);
        var ownerThread = await ReadThread(threadQuery, 2);
        Check(ownerThread.Total == 3 && ownerThread.ApprovedCount == 3 && Ids(ownerThread).Contains(own.Id) && Ids(ownerThread).Contains(ownReply.Id) && !Ids(ownerThread).Contains(id) && !Ids(ownerThread).Contains(spam.Id) && !Ids(ownerThread).Contains(trash.Id), "登录身份仅读本人 pending 且回复不占根页额");
        var ownerLocations = await ReadLocations(locationQuery, 1);
        Check(ownerLocations.TryGetValue(own.Id, out var ownLocation) && ownLocation.Page == 2 && ownerLocations.TryGetValue(ownReply.Id, out var replyLocation) && replyLocation.Page == 1 && ownerLocations[last.Id].Page == 3, "本人 pending 根改变位置但回复跟随父页");
        await ReadThread(threadQuery, 0);
        SetIdentity(users.Editor);
        var stranger = await ReadThread(threadQuery, 2);
        Check(!Ids(stranger).Contains(own.Id) && !Ids(stranger).Contains(id), "同作用域换身份不得热复用本人待审");
        Check(!((await ReadLocations(locationQuery, 1)).ContainsKey(own.Id)), "定位缓存随身份隔离");
        SetIdentity(new ClaimsPrincipal(new ClaimsIdentity()));
        context.Request.QueryString = new QueryString("?x=1" + proof);
        var cacheFeature = new CacheProbe();
        context.Features.Set<IPageCacheFeature>(cacheFeature);
        Check(access.Read() == pending.Ref && cacheFeature.Excluded && context.Response.Headers.CacheControl.ToString().Contains("no-store", StringComparison.Ordinal), "凭据读取排除共享页面缓存");

        var renderer = services.GetRequiredService<IBlockRenderer>();
        var preview = await renderer.RenderBlockAsync(scene, new BlockRenderOptions { Preview = true, Context = new Dictionary<string, object?> { [BlockContextKeys.ContentId] = article.Id, [BlockContextKeys.Content] = article, [BlockContextKeys.ContentType] = "post" } }, Ct);
        Check(!preview.Html.Value.Contains(pending.Body, StringComparison.Ordinal), "编辑预览即使有合法 proof 仍 approved-only");
        foreach (var status in new[] { CommentStatus.Approved, CommentStatus.Spam, CommentStatus.Trashed, CommentStatus.Pending })
        {
            accessor.HttpContext = context;
            await comments.SetStatusAsync(id, status, Ct);
            var refreshed = await threads.QueryThreadAsync(threadQuery, Ct);
            Check(Ids(refreshed).Contains(id) == (status is CommentStatus.Approved or CommentStatus.Pending), "同作用域状态变更立即刷新: " + status);
            var located = await locations.LocateAsync(locationQuery, Ct);
            Check(located.ContainsKey(id) == (status is CommentStatus.Approved or CommentStatus.Pending), "定位状态变更立即刷新: " + status);
            var refreshedHttp = await site.SendAsync("/pending-scene?cpage=99" + proof, Ct);
            Check(refreshedHttp.Body.Contains(pending.Body, StringComparison.Ordinal) == (status is CommentStatus.Approved or CommentStatus.Pending), "HTTP 状态变更立即刷新: " + status);
        }
        context = Context();
        context.Request.QueryString = new QueryString("?x=1" + proof);
        var protection = services.GetRequiredService<IDataProtectionProvider>();
        var siteInfo = services.GetRequiredService<ISiteInfo>();
        var otherSite = (ICommentPendingAccess)Activator.CreateInstance(access.GetType(), accessor, protection, clock, new OtherSite(siteInfo.Current with { Url = "https://other.example/site" }))!;
        Check(otherSite.Read() is null, "同一 protection provider 的不同站点 purpose 拒绝凭据");
        var futureProtector = protection.CreateProtector("NetPress.CommentPendingAccess.v1", new Uri(siteInfo.Current.Url).GetLeftPart(UriPartial.Path).TrimEnd('/'));
        var future = futureProtector.Protect($"{id}:{article.Id}:{clock.GetUtcNow().ToUnixTimeSeconds() + 1}");
        context.Request.QueryString = new QueryString("?x=1" + Proof(id, future));
        Check(access.Read() is null, "未来时间戳不能获得授权");
        foreach (var malformed in new[] { "?unapproved=-1&moderation-hash=x", "?unapproved=1&unapproved=2&moderation-hash=x", "?unapproved=1", "?moderation-hash=x" })
        {
            context.Request.QueryString = new QueryString(malformed);
            var feature = new CacheProbe();
            context.Features.Set<IPageCacheFeature>(feature);
            Check(access.Read() is null && feature.Excluded, "无效待审意图也排除共享缓存: " + malformed);
        }
        SetIdentity(users.Author);
        context.Request.QueryString = QueryString.Empty;
        var loginFeature = new CacheProbe();
        context.Features.Set<IPageCacheFeature>(loginFeature);
        access.Read();
        Check(loginFeature.Excluded && context.Response.Headers.CacheControl.ToString().Contains("no-store", StringComparison.Ordinal), "登录读取始终 no-store 并 Exclude");
        SetIdentity(new ClaimsPrincipal(new ClaimsIdentity()));
        context.Request.Method = "POST";
        var freshToken = access.Issue(pending);
        Check(access.Read() == pending.Ref, "POST 签发后同请求立即读取以定位 redirect");
        context.Request.Method = "GET";
        Check(access.Read() is null, "POST 的已签引用不能替代后续 GET 的查询参数");
        await Assert.ThrowsAsync<ArgumentException>(() => Task.FromResult(access.Issue(first)));
        context.Request.QueryString = new QueryString("?x=1" + Proof(id, freshToken));
        var beforeExpiry = await threads.QueryThreadAsync(threadQuery, Ct);
        clock.Advance(TimeSpan.FromSeconds(599));
        Check(access.Read() == pending.Ref, "599 秒仍有效");
        clock.Advance(TimeSpan.FromSeconds(1));
        Check(access.Read() is null, "600 秒排他过期边界");
        var afterExpiry = await threads.QueryThreadAsync(threadQuery, Ct);
        Check(Ids(beforeExpiry).Contains(id) && !Ids(afterExpiry).Contains(id), "同一存储缓存不能跨凭据过期沿用 pending");
        var expiredHttp = await site.SendAsync("/pending-scene?cpage=99" + Proof(id, freshToken), Ct);
        Check(!expiredHttp.Body.Contains(pending.Body, StringComparison.Ordinal) && expiredHttp.Headers.CacheControl.ToString().Contains("no-store", StringComparison.Ordinal), "过期 HTTP 不复用已签正文且 no-store");
        accessor.HttpContext = null;
        output.WriteLine($"provider={provider.Name}; HTTP cases={responses.Count}; failures={failures.Count}");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        void Check(bool condition, string message)
        {
            output.WriteLine((condition ? "PASS " : "FAIL ") + message);
            if (!condition)
                failures.Add(message);
        }
        void SetIdentity(ClaimsPrincipal principal)
        {
            ((ScenePrincipal)context.User).Reader = principal;
        }
        DefaultHttpContext Context()
        {
            var http = new DefaultHttpContext { RequestServices = services, User = new ScenePrincipal() };
            http.Request.Method = "GET";
            http.Request.Path = "/pending-scene";
            accessor.HttpContext = http;
            return http;
        }
        async Task<CommentThreadPage> ReadThread(CommentThreadQuery intent, int expected)
        {
            capture.Start();
            var result = await threads.QueryThreadAsync(intent, Ct);
            capture.Active = false;
            Check(capture.Commands.Count == expected, $"thread SQL expected={expected}, actual={capture.Commands.Count}");
            foreach (var sql in capture.Commands)
                output.WriteLine(sql);
            return result;
        }
        async Task<IReadOnlyDictionary<long, CommentLocation>> ReadLocations(CommentLocationQuery intent, int expected)
        {
            capture.Start();
            var result = await locations.LocateAsync(intent, Ct);
            capture.Active = false;
            Check(capture.Commands.Count == expected, $"location SQL expected={expected}, actual={capture.Commands.Count}");
            foreach (var sql in capture.Commands)
            {
                Check(sql.Contains("ROW_NUMBER() OVER", StringComparison.Ordinal) && sql.Contains("WITH RECURSIVE visible", StringComparison.Ordinal) && !sql.Contains("SELECT comment.*", StringComparison.Ordinal), "批量位置 SQL 只读位置且数据库排行");
                output.WriteLine(sql);
            }
            return result;
        }
        async Task<Content> ContentAsync(string slug, BlockTree body, string? password = null)
        {
            var saved = await services.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post") { Title = slug, Slug = slug, Body = body, Status = ContentStatus.Published, AuthorId = users.Admin.GetUserId(), CommentsOpen = true, Password = password }, Ct);
            Assert.False(saved.Vetoed, string.Join(";", saved.Messages));
            return saved.Content!;
        }
        async Task<Comment> Seed(Content owner, string body, string status = CommentStatus.Approved, long? parent = null, long? user = null)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            var saved = await comments.SaveAsync(new CommentDraft(owner.Id) { Imported = true, AuthorName = "访客", AuthorEmail = "same@example.com", Body = body, Status = status, ParentId = parent, UserId = user, CreatedAt = clock.GetUtcNow() }, Ct);
            Assert.False(saved.Vetoed, string.Join(";", saved.Messages));
            return saved.Comment!;
        }
    }

    private static string Proof(long id, string token) => $"&unapproved={id}&moderation-hash={Uri.EscapeDataString(token)}";
    private static IHtmlDocument Parse(string html) => new HtmlParser().ParseDocument(html);
    private static Block B(string name, object? attrs = null, Block[]? children = null) => new() { Type = "core/" + name, Attrs = attrs is null ? null : JsonSerializer.SerializeToElement(attrs), Children = children ?? [] };
    private static long[] Ids(CommentThreadPage page) => Flatten(page.Items).ToArray();
    private static IEnumerable<long> Flatten(IReadOnlyList<CommentNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node.Comment.Id;
            foreach (var id in Flatten(node.Replies))
                yield return id;
        }
    }
    private sealed class ScenePrincipal : ClaimsPrincipal
    {
        public ClaimsPrincipal Reader { get; set; } = new(new ClaimsIdentity());
        public override IEnumerable<ClaimsIdentity> Identities => Reader.Identities;
        public override System.Security.Principal.IIdentity? Identity => Reader.Identity;
        public override Claim? FindFirst(string type) => Reader.FindFirst(type);
    }
    private sealed record OtherSite(SiteInfo Current) : ISiteInfo;
    private sealed class CacheProbe : IPageCacheFeature
    {
        public bool Excluded { get; private set; }
        public void Exclude() => Excluded = true;
        public void AddTag(string tag) { }
    }
    private sealed class CaptureProvider(IDatabaseProvider inner, PendingCapture capture) : IDatabaseProvider
    {
        public string Name => inner.Name;
        public IDatabaseFeatures Features => inner.Features;
        public void Configure(DbContextOptionsBuilder options, string connectionString)
        {
            inner.Configure(options, connectionString);
            options.AddInterceptors(capture);
        }
        public void Configure(DbContextOptionsBuilder options, string connectionString, string migrationsHistoryTable, Assembly migrationsAssembly)
        {
            inner.Configure(options, connectionString, migrationsHistoryTable, migrationsAssembly);
            options.AddInterceptors(capture);
        }
        public NetPress.Plugins.IDistributedLock? CreateLock(string connectionString) => inner.CreateLock(connectionString);
    }
    private sealed class PendingCapture : DbCommandInterceptor
    {
        public bool Active { get; set; }
        public List<string> Commands { get; } = [];
        public void Start() { Commands.Clear(); Active = true; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText.Replace("\"", "", StringComparison.Ordinal);
            if (Active && (sql.Contains("WITH RECURSIVE visible", StringComparison.Ordinal) || sql.Contains("FROM comments", StringComparison.OrdinalIgnoreCase) && sql.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase)))
                Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
