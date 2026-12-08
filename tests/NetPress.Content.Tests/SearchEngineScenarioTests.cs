using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Admin.Services;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Jobs;
using NetPress.Kernel.Shells;
using NetPress.Modules.Posts;
using NetPress.Modules.Search;
using NetPress.Plugins.Meilisearch;
using NetPress.Search;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// 全文检索引擎综合场景测试（遵循「一个站点一条场景」）：
/// 1) 内置三库原生倒排引擎 + 多语种中英分词/符号/否定短语 + SearchHooks 扩展与排除 + 密码与私有权限隔离 + 术语/作者变更同步 + 零空窗重建与版本守卫 + 后台/健康状态接口；
/// 2) 官方 Meilisearch 适配器插件替换 ISearchProvider + 站点隔离默认 UID + 路径大小写敏感凭据校验 + 异步队列乱序防丢 + 过期索引权限复核 + 202 任务终态轮询与失败感知 + swap-indexes 零停机重建 + 404/故障降级 + 切回内置自动补建。
/// </summary>
public sealed class SearchEngineScenarioTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 内置全文搜索引擎与钩子权限管理全链路()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(SearchPlugin), typeof(SearchHookProbePlugin)],
            configure: null,
            cancellationToken: Ct);

        var users = await TestUsers.CreateAsync(site, Ct);

        long titlePostId;
        long bodyPostId;
        long plainCPostId;
        long privatePostId;
        long protectedPostId;
        long excludedPostId;
        long categoryId;

        using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();

            var category = (await terms.SaveAsync(new TermDraft("category") { Name = "分布式架构", Slug = "distributed-arch" }, Ct)).Term!;
            categoryId = category.Id;

            var titlePost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "全文检索引擎实践指南",
                Slug = "fts-guide",
                Status = ContentStatus.Published,
                Excerpt = "系统介绍倒排索引与中文分词。",
                Body = BlockTree.FromText("支持 SQLite FTS5 与 PostgreSQL GIN，还有茶文化示例。"),
                Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [categoryId] },
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            titlePostId = titlePost.Id;

            var bodyPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "普通随笔",
                Slug = "plain-note",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("本文在正文中提到 全文检索引擎 以及 C++ 与 100% red blue 性能对比。"),
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            bodyPostId = bodyPost.Id;

            // 仅含单独字母 C 的干扰文章：用于验证 C++ 不会退化为 C 导致误命中
            var plainCPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "语言演进笔记",
                Slug = "plain-c-note",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("经典 C 语言和现代系统编程，没有加号。"),
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            plainCPostId = plainCPost.Id;

            var privatePost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "内部评审纪要 全文检索方案",
                Slug = "private-review",
                Status = ContentStatus.Private,
                Body = BlockTree.FromText("仅供作者与编辑审阅的私有全文检索方案。"),
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            privatePostId = privatePost.Id;

            var protectedPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "加密标题归档",
                Slug = "protected-archive",
                Status = ContentStatus.Published,
                Password = "vault-password",
                Excerpt = "绝密摘要暗语-凤凰",
                Body = BlockTree.FromText("绝密正文暗语-麒麟"),
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            protectedPostId = protectedPost.Id;

            var excludedPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "被钩子排除的全文检索文章",
                Slug = "noindex-excluded",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("全文检索引擎不应命中被 SearchHooks.Document 排除的文档。"),
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            excludedPostId = excludedPost.Id;
        }

        // 1. 中文多字、单字、分类名、符号精确匹配、否定短语、Fail-Closed 默认范围与钩子扩展/排除
        using (var scope = site.CreateScope())
        {
            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            var tokenizer = scope.ServiceProvider.GetRequiredService<ISearchTokenizer>();
            var docBuilder = scope.ServiceProvider.GetRequiredService<ISearchDocumentBuilder>();
            Assert.Equal("database", provider.Name);
            Assert.True(provider.Capabilities.SupportsTransactionalIndexing);
            Assert.True(provider.Capabilities.UsesHostTokenizer);
            Assert.True(provider.Capabilities.SupportsPrivateVisibility);
            Assert.Equal("multilingual-v1", tokenizer.Version);
            Assert.IsAssignableFrom<ISearchStagingProvider>(provider);

            // 批量构建契约验证（含 CreatedAt 与零 N+1）
            var batchDocs = await docBuilder.BuildBatchAsync([titlePostId, bodyPostId], Ct);
            Assert.Equal(2, batchDocs.Count);
            Assert.NotEqual(default, batchDocs[titlePostId].CreatedAt);

            // 标题命中高于正文命中，且被 SearchHooks.Document 标记 Excluded 的文章不出现
            var main = await provider.SearchAsync(new SearchRequest
            {
                Query = "全文检索引擎",
                Types = ["post"],
                IncludeSnippets = true,
            }, Ct);
            Assert.Equal(2, main.Total);
            Assert.Equal([titlePostId, bodyPostId], main.Hits.Select(static h => h.ContentId));
            Assert.DoesNotContain(main.Hits, h => h.ContentId == excludedPostId);
            Assert.Contains("全文检索引擎", main.Hits[1].Snippet ?? "", StringComparison.Ordinal);

            // 否定短语 -"red blue" 精确排除含该短语的正文文章
            var negatedPhrase = await provider.SearchAsync(new SearchRequest
            {
                Query = "全文检索引擎 -\"red blue\"",
                Types = ["post"],
            }, Ct);
            Assert.Equal(titlePostId, Assert.Single(negatedPhrase.Hits).ContentId);

            // 单字中文召回（“茶”）
            var singleChar = await provider.SearchAsync(new SearchRequest
            {
                Query = "茶",
                Types = ["post"],
            }, Ct);
            Assert.Equal(titlePostId, Assert.Single(singleChar.Hits).ContentId);

            // 分类名命中（“分布式架构”）
            var byCategory = await provider.SearchAsync(new SearchRequest
            {
                Query = "分布式架构",
                Types = ["post"],
            }, Ct);
            Assert.Equal(titlePostId, Assert.Single(byCategory.Hits).ContentId);

            // 符号精确二次核验：C++ 只命中 bodyPostId，不误命中仅有普通 C 的 plainCPostId，C# 返回空
            var cpp = await provider.SearchAsync(new SearchRequest
            {
                Query = "C++",
                Types = ["post"],
            }, Ct);
            Assert.Equal(bodyPostId, Assert.Single(cpp.Hits).ContentId);
            Assert.DoesNotContain(cpp.Hits, h => h.ContentId == plainCPostId);
            var csharp = await provider.SearchAsync(new SearchRequest
            {
                Query = "C#",
                Types = ["post"],
            }, Ct);
            Assert.Empty(csharp.Hits);

            // SearchHooks.Document 注入的附加字段可被检索
            var hookInjected = await provider.SearchAsync(new SearchRequest
            {
                Query = "代号极光",
                Types = ["post"],
            }, Ct);
            Assert.Equal(titlePostId, Assert.Single(hookInjected.Hits).ContentId);

            // 受密码保护文章：摘要、正文与扩展字段绝不进入索引
            Assert.Empty((await provider.SearchAsync(new SearchRequest { Query = "麒麟", Types = ["post"] }, Ct)).Hits);
            Assert.Empty((await provider.SearchAsync(new SearchRequest { Query = "凤凰", Types = ["post"] }, Ct)).Hits);

            // Fail-Closed 默认值验证：不显式填 Statuses 时默认只查公开内容，不泄露私有文章
            var defaultScopePrivate = await provider.SearchAsync(new SearchRequest
            {
                Query = "评审纪要",
                Types = ["post"],
            }, Ct);
            Assert.Empty(defaultScopePrivate.Hits);

            var authorPrivate = await provider.SearchAsync(new SearchRequest
            {
                Query = "评审纪要",
                Types = ["post"],
                Visibility = new SearchVisibility(users.Author.GetUserId()!.Value, ["post"], []),
            }, Ct);
            Assert.Equal(privatePostId, Assert.Single(authorPrivate.Hits).ContentId);

            var subscriberPrivate = await provider.SearchAsync(new SearchRequest
            {
                Query = "评审纪要",
                Types = ["post"],
                Visibility = new SearchVisibility(users.Subscriber.GetUserId()!.Value, ["post"], []),
            }, Ct);
            Assert.Empty(subscriberPrivate.Hits);

            // 联想建议仅搜标题且允许返回加密标题（不泄正文），且被排除文章不穿透建议回退
            var suggestions = await provider.SuggestAsync(new SearchSuggestRequest("加密标题", ["post"], 5), Ct);
            Assert.Equal(protectedPostId, Assert.Single(suggestions).ContentId);

            // ContentQuery.AuthorId + AuthorIds 不相交时必须返回空（与非全文路径契约一致）
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var disjointAuthors = await contents.QueryAsync(new ContentQuery
            {
                Types = ["post"],
                Statuses = [ContentStatus.Published],
                Search = "全文检索引擎",
                SearchBody = true,
                AuthorId = users.Author.GetUserId(),
                AuthorIds = [users.Subscriber.GetUserId()!.Value],
            }, Ct);
            Assert.Empty(disjointAuthors.Items);

            // 版本守卫验证：旧版本快照不得覆盖索引中的较新版本
            var currentDoc = batchDocs[titlePostId];
            await provider.IndexAsync([currentDoc with { Version = currentDoc.Version + 2, Title = "最新标题快照" }], Ct);
            await provider.IndexAsync([currentDoc with { Version = currentDoc.Version, Title = "过时旧标题" }], Ct);
            var guardCheck = await provider.SearchAsync(new SearchRequest { Query = "最新标题快照", Types = ["post"] }, Ct);
            Assert.Equal(titlePostId, Assert.Single(guardCheck.Hits).ContentId);
            Assert.Empty((await provider.SearchAsync(new SearchRequest { Query = "过时旧标题", Types = ["post"] }, Ct)).Hits);
            // 恢复真实版本与标题供后续步骤使用
            await provider.DeleteAsync([titlePostId], Ct);
            await provider.IndexAsync([currentDoc], Ct);
        }

        // 2. 分类改名与作者显示名修改自动同步索引
        using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var existing = await terms.GetAsync(categoryId, Ct);
            Assert.NotNull(existing);
            Assert.False((await terms.SaveAsync(new TermDraft("category")
            {
                Id = categoryId,
                Name = "云原生微内核",
                Slug = existing!.Slug,
                Version = existing.Version,
            }, Ct)).Vetoed);

            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            var renamed = await provider.SearchAsync(new SearchRequest { Query = "云原生微内核", Types = ["post"] }, Ct);
            Assert.Equal(titlePostId, Assert.Single(renamed.Hits).ContentId);

            var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var authorUser = await directory.GetAsync(users.Author.GetUserId()!.Value, Ct);
            Assert.NotNull(authorUser);
            Assert.False((await directory.SaveAsync(new UserDraft
            {
                Id = authorUser!.Id,
                UserName = authorUser.UserName,
                Email = authorUser.Email,
                DisplayName = "星辰架构师",
                Slug = authorUser.Slug,
                Roles = authorUser.Roles,
                Version = authorUser.Version,
            }, cancellationToken: Ct)).Vetoed);

            var byAuthorName = await provider.SearchAsync(new SearchRequest { Query = "星辰架构师", Types = ["post"] }, Ct);
            Assert.Contains(byAuthorName.Hits, h => h.ContentId == titlePostId);
        }

        // 3. 公开 /api/v1/search（含 Excluded 不穿透建议）、后台 /api/v1/admin/search/* 与站点健康检查
        var publicApi = await ApiClient.GetAsync(site, "/api/v1/search?q=" + Uri.EscapeDataString("代号极光"), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, publicApi.StatusCode);
        Assert.Equal(titlePostId, ApiClient.Json(publicApi).GetProperty("items")[0].GetProperty("id").GetInt64());

        var excludedSuggest = await ApiClient.GetAsync(site, "/api/v1/search?suggestions=true&q=" + Uri.EscapeDataString("被钩子排除"), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, excludedSuggest.StatusCode);
        Assert.Equal(0, ApiClient.Json(excludedSuggest).GetProperty("total").GetInt32());

        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.GetAsync(site, "/api/v1/admin/search/status", users.Subscriber, cancellationToken: Ct)).StatusCode);
        var adminStatus = await ApiClient.GetAsync(site, "/api/v1/admin/search/status", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, adminStatus.StatusCode);
        var statusJson = ApiClient.Json(adminStatus);
        Assert.Equal("database", statusJson.GetProperty("provider").GetString());
        Assert.True(statusJson.GetProperty("healthy").GetBoolean());
        Assert.Equal(5, statusJson.GetProperty("documentCount").GetInt64());

        var adminRebuild = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/search/rebuild", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, adminRebuild.StatusCode);
        var rebuildJson = ApiClient.Json(adminRebuild);
        Assert.False(rebuildJson.GetProperty("queued").GetBoolean());
        Assert.Equal(5, rebuildJson.GetProperty("indexed").GetInt32());

        var adminTest = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/search/test", new { query = "全文检索引擎", pageSize = 5 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, adminTest.StatusCode);
        var testJson = ApiClient.Json(adminTest);
        Assert.Equal("database", testJson.GetProperty("provider").GetString());
        Assert.Equal(2, testJson.GetProperty("total").GetInt32());
        Assert.Equal(titlePostId, testJson.GetProperty("hits")[0].GetProperty("id").GetInt64());

        using (var scope = site.CreateScope())
        {
            var health = await scope.ServiceProvider.GetRequiredService<SiteHealthService>().EvaluateAsync(Ct);
            var searchCheck = Assert.Single(health.Checks, static c => c.Id == SiteHealthService.Keys.Search);
            Assert.Equal(SiteHealthSeverity.Good, searchCheck.Severity);
        }

        // 4. 删除内容同步移除索引
        using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            Assert.True(await contents.DeleteAsync(bodyPostId, Ct));

            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            var afterDelete = await provider.SearchAsync(new SearchRequest { Query = "C++", Types = ["post"] }, Ct);
            Assert.Empty(afterDelete.Hits);
        }
    }

    [Fact]
    public async Task 官方Meilisearch插件替换契约与故障回退全链路()
    {
        var fakeMeili = new FakeMeilisearchServer();

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(SearchPlugin), typeof(MeilisearchPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: services => services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor(
                (shell, _) => shell.AddSingleton<IMeilisearchHttpSender>(fakeMeili))));

        var users = await TestUsers.CreateAsync(site, Ct);

        // 1. 安装启用但未配置时：透明委托内置数据库引擎，且默认索引名按站点 Uid 隔离；未启用时禁止触发 Meilisearch 重建
        using (var scope = site.CreateScope())
        {
            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            Assert.Equal("database", provider.Name);
            Assert.True(provider.Capabilities.SupportsTransactionalIndexing);

            var siteUid = scope.ServiceProvider.GetRequiredService<ISiteInfo>().Current.Uid;
            var initialSettings = ApiClient.Json(await ApiClient.GetAsync(site, "/api/netpress.meilisearch/v1/settings", users.Admin, cancellationToken: Ct));
            var defaultUid = initialSettings.GetProperty("indexUid").GetString() ?? "";
            Assert.StartsWith("netpress_", defaultUid, StringComparison.Ordinal);
            if (siteUid != Guid.Empty)
            {
                Assert.Equal($"netpress_{siteUid:N}"[..17], defaultUid);
            }
        }

        var rebuildBeforeEnable = await ApiClient.SendAsync(site, "POST", "/api/netpress.meilisearch/v1/rebuild", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, rebuildBeforeEnable.StatusCode);

        // 2. 后台配置校验与加密凭据保护：启用连接 + 连通性测试 + 路径大小写敏感防凭据外泄
        var testRes = await ApiClient.SendAsync(site, "POST", "/api/netpress.meilisearch/v1/test", new
        {
            endpoint = "http://meili.test:7700/TenantA",
            indexUid = "site_prod",
            apiKey = "master-secret-key",
            timeoutSeconds = 5,
            enabled = true,
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, testRes.StatusCode);
        Assert.Equal("1", testRes.Headers["X-NetPress-Long-Op"].ToString());
        Assert.True(ApiClient.Json(testRes).GetProperty("healthy").GetBoolean());
        Assert.Equal("Bearer master-secret-key", fakeMeili.LastAuthHeader);

        // 含换行符的 API Key 会在请求头构造阶段本地失败，未触达底层发送器，必须回落为 0
        var requestsBeforeBadHeader = fakeMeili.TotalRequests;
        var badHeaderTestRes = await ApiClient.SendAsync(site, "POST", "/api/netpress.meilisearch/v1/test", new
        {
            endpoint = "http://meili.test:7700/TenantA",
            indexUid = "site_prod",
            apiKey = "bad\nsecret-key",
            timeoutSeconds = 5,
            enabled = true,
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, badHeaderTestRes.StatusCode);
        Assert.False(ApiClient.Json(badHeaderTestRes).GetProperty("healthy").GetBoolean());
        Assert.Equal("0", badHeaderTestRes.Headers["X-NetPress-Long-Op"].ToString());
        Assert.Equal(requestsBeforeBadHeader, fakeMeili.TotalRequests);

        var saveRes = await ApiClient.SendAsync(site, "PUT", "/api/netpress.meilisearch/v1/settings", new
        {
            endpoint = "http://meili.test:7700/TenantA",
            indexUid = "site_prod",
            apiKey = "master-secret-key",
            timeoutSeconds = 5,
            enabled = true,
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saveRes.StatusCode);
        var savedJson = ApiClient.Json(saveRes);
        Assert.True(savedJson.GetProperty("enabled").GetBoolean());
        Assert.True(savedJson.GetProperty("hasApiKey").GetBoolean());
        Assert.True(savedJson.GetProperty("needsRebuild").GetBoolean());
        Assert.DoesNotContain("master-secret-key", saveRes.Body, StringComparison.Ordinal);

        // 反代路径大小写变更且未重输/清除 API Key 必须拒绝（防凭据外泄）
        var pathCaseDenied = await ApiClient.SendAsync(site, "PUT", "/api/netpress.meilisearch/v1/settings", new
        {
            endpoint = "http://meili.test:7700/tenanta",
            indexUid = "site_prod",
            timeoutSeconds = 5,
            enabled = true,
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status400BadRequest, pathCaseDenied.StatusCode);

        // 3. 启用后切换为异步任务索引：发布→撤回→再发布在消费前收敛为单一任务，不会误删
        long postId;
        using (var scope = site.CreateScope())
        {
            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            Assert.Equal("meilisearch", provider.Name);
            Assert.False(provider.Capabilities.SupportsTransactionalIndexing);
            Assert.True(provider.Capabilities.SupportsTypoTolerance);
            Assert.False(provider.Capabilities.UsesHostTokenizer);

            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var saved = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "Meilisearch 中文容错检索引擎",
                Slug = "meili-post",
                Status = ContentStatus.Published,
                Body = BlockTree.FromText("支持亚毫秒级中文全文检索与自动降级保护。"),
                AuthorId = users.Author.GetUserId(),
            }, Ct)).Content!;
            postId = saved.Id;

            // 索引尚未初始化（404）时，公开检索优雅降级至本地 SQL 而非返回伪空页
            var uninitializedSearch = await ApiClient.GetAsync(site, "/api/v1/search?q=" + Uri.EscapeDataString("自动降级保护"), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, uninitializedSearch.StatusCode);
            Assert.Equal(postId, ApiClient.Json(uninitializedSearch).GetProperty("items")[0].GetProperty("id").GetInt64());

            // 消费前：撤回为草稿再重新发布 → 统一同步键确保消费后仍保留在 Meilisearch 中
            var drafted = (await contents.SaveAsync(new ContentDraft("post")
            {
                Id = postId,
                Title = saved.Title,
                Slug = saved.Slug,
                Status = ContentStatus.Draft,
                Body = saved.Body,
                AuthorId = saved.AuthorId,
                Version = saved.Version,
            }, Ct)).Content!;
            var republished = (await contents.SaveAsync(new ContentDraft("post")
            {
                Id = postId,
                Title = drafted.Title,
                Slug = drafted.Slug,
                Status = ContentStatus.Published,
                Body = drafted.Body,
                AuthorId = drafted.AuthorId,
                Version = drafted.Version,
            }, Ct)).Content!;
            Assert.Equal(ContentStatus.Published, republished.Status);

            // 保存事务内未直连外部网络
            Assert.Empty(fakeMeili.LiveDocuments("site_prod"));

            var ran = await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
            Assert.True(ran >= 1);
            Assert.True(fakeMeili.SettingsSynced);
            Assert.True(fakeMeili.TaskPollCount >= 2);
            Assert.Contains(postId, fakeMeili.LiveDocuments("site_prod").Keys);
        }

        // 4. 公开检索命中 Meilisearch + 估算总数标识
        var meiliHit = await ApiClient.GetAsync(site, "/api/v1/search?q=" + Uri.EscapeDataString("容错检索"), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, meiliHit.StatusCode);
        Assert.Equal(postId, ApiClient.Json(meiliHit).GetProperty("items")[0].GetProperty("id").GetInt64());
        Assert.True(fakeMeili.SearchRequests >= 1);

        using (var scope = site.CreateScope())
        {
            var directResult = await scope.ServiceProvider.GetRequiredService<ISearchProvider>()
                .SearchAsync(new SearchRequest { Query = "容错检索", Types = ["post"] }, Ct);
            Assert.True(directResult.IsTotalEstimated);
        }

        // 5. 过期外部索引的可见性兜底（P1 #1 & #2）：主库已改密码/私有但外部索引尚未更新时，公开搜索与后台沙盒均不得泄露
        using (var scope = site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var latest = (await contents.GetAsync(postId, Ct))!;
            var protectedVersion = (await contents.SaveAsync(new ContentDraft("post")
            {
                Id = postId,
                Title = latest.Title,
                Slug = latest.Slug,
                Status = ContentStatus.Published,
                Password = "new-secret-password",
                Body = latest.Body,
                AuthorId = latest.AuthorId,
                Version = latest.Version,
            }, Ct)).Content!;

            // 此时未跑任务，Meilisearch 中仍是旧未加密正文；匿名公开搜索必须拦截不返回该文章
            var staleProtected = await ApiClient.GetAsync(site, "/api/v1/search?q=" + Uri.EscapeDataString("自动降级保护"), cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, staleProtected.StatusCode);
            Assert.Equal(0, ApiClient.Json(staleProtected).GetProperty("total").GetInt32());

            // 再改为私有且不跑任务，后台沙盒 /api/v1/admin/search/test 必须拦截且 total 扣减为 0
            var privateVersion = (await contents.SaveAsync(new ContentDraft("post")
            {
                Id = postId,
                Title = protectedVersion.Title,
                Slug = protectedVersion.Slug,
                Status = ContentStatus.Private,
                Body = protectedVersion.Body,
                AuthorId = protectedVersion.AuthorId,
                Version = protectedVersion.Version,
            }, Ct)).Content!;

            var staleSandbox = await ApiClient.SendAsync(site, "POST", "/api/v1/admin/search/test", new { query = "自动降级保护", pageSize = 5 }, users.Admin, cancellationToken: Ct);
            Assert.Equal(StatusCodes.Status200OK, staleSandbox.StatusCode);
            var staleSandboxJson = ApiClient.Json(staleSandbox);
            Assert.Equal(0, staleSandboxJson.GetProperty("total").GetInt32());
            Assert.Empty(staleSandboxJson.GetProperty("hits").EnumerateArray());

            // 恢复为公开无密码状态，验证零停机 swap-indexes 重建与远端 task 失败感知
            _ = (await contents.SaveAsync(new ContentDraft("post")
            {
                Id = postId,
                Title = privateVersion.Title,
                Slug = privateVersion.Slug,
                Status = ContentStatus.Published,
                Body = privateVersion.Body,
                AuthorId = privateVersion.AuthorId,
                Version = privateVersion.Version,
            }, Ct)).Content!;
        }

        // 6. 通过插件专属 /rebuild 触发零停机 swap-indexes 重建 + 远端任务失败报错不误报成功
        var pluginRebuild = await ApiClient.SendAsync(site, "POST", "/api/netpress.meilisearch/v1/rebuild", null, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, pluginRebuild.StatusCode);
        Assert.True(fakeMeili.SwapCount >= 1);
        Assert.Contains(postId, fakeMeili.LiveDocuments("site_prod").Keys);

        fakeMeili.FailNextTaskMessage = "index quota exceeded";
        using (var scope = site.CreateScope())
        {
            var mgr = scope.ServiceProvider.GetRequiredService<ISearchIndexManager>();
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => mgr.RebuildAsync(cancellationToken: Ct));
            Assert.Contains("index quota exceeded", ex.Message, StringComparison.Ordinal);
            // 中途失败后在线索引保持完好
            Assert.Contains(postId, fakeMeili.LiveDocuments("site_prod").Keys);
        }

        // 7. 模拟 Meilisearch 宕机：管理状态报告异常，公开检索自动降级 SQL 返回 200
        fakeMeili.ForceUnavailable = true;
        var degradedStatus = await ApiClient.GetAsync(site, "/api/v1/admin/search/status", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, degradedStatus.StatusCode);
        Assert.False(ApiClient.Json(degradedStatus).GetProperty("healthy").GetBoolean());

        var degradedSearch = await ApiClient.GetAsync(site, "/api/v1/search?q=" + Uri.EscapeDataString("自动降级保护"), cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, degradedSearch.StatusCode);
        Assert.Equal(postId, ApiClient.Json(degradedSearch).GetProperty("items")[0].GetProperty("id").GetInt64());

        // 8. 停用 Meilisearch 切回内置数据库引擎：自动入队本地重建，执行后启用期间新增的文章立即在本地可检
        fakeMeili.ForceUnavailable = false;
        var disableRes = await ApiClient.SendAsync(site, "PUT", "/api/netpress.meilisearch/v1/settings", new
        {
            endpoint = "http://meili.test:7700/TenantA",
            indexUid = "site_prod",
            timeoutSeconds = 5,
            enabled = false,
        }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, disableRes.StatusCode);
        Assert.True(ApiClient.Json(disableRes).GetProperty("switchedBackToLocal").GetBoolean());

        Assert.True(await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct) >= 1);
        using (var scope = site.CreateScope())
        {
            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            Assert.Equal("database", provider.Name);
            var localHit = await provider.SearchAsync(new SearchRequest { Query = "自动降级保护", Types = ["post"] }, Ct);
            Assert.Equal(postId, Assert.Single(localHit.Hits).ContentId);
        }
    }

    /// <summary>验证 SearchHooks.Document 追加可检索文本与排除文档的测试插件。</summary>
    private sealed class SearchHookProbePlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            shell.Hooks.FilterAsync(SearchHooks.Document, static (doc, args, _) =>
            {
                if (string.Equals(args.Content.Slug, "noindex-excluded", StringComparison.Ordinal))
                {
                    return ValueTask.FromResult(doc with { Excluded = true });
                }

                if (string.Equals(args.Content.Slug, "fts-guide", StringComparison.Ordinal))
                {
                    var extra = new Dictionary<string, string>(doc.ExtraText, StringComparer.Ordinal)
                    {
                        ["codename"] = "代号极光",
                    };
                    return ValueTask.FromResult(doc with { ExtraText = extra });
                }

                return ValueTask.FromResult(doc);
            }, id: "probe-document");
        }
    }

    /// <summary>进程内 Meilisearch REST v1 模拟服务端：支持多索引、异步 202 任务轮询、swap-indexes 与失败注入。</summary>
    private sealed class FakeMeilisearchServer : IMeilisearchHttpSender
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, Dictionary<long, JsonElement>> _indexes = new(StringComparer.Ordinal);
        private readonly Dictionary<long, (string Status, string? ErrorCode, string? ErrorMessage, Action? OnPoll)> _tasks = [];
        private long _nextTaskUid = 1;

        public int TotalRequests { get; private set; }
        public bool SettingsSynced { get; private set; }
        public int SearchRequests { get; private set; }
        public int TaskPollCount { get; private set; }
        public int SwapCount { get; private set; }
        public string? LastAuthHeader { get; private set; }
        public bool ForceUnavailable { get; set; }
        public string? FailNextTaskMessage { get; set; }

        public Dictionary<long, JsonElement> LiveDocuments(string indexUid)
        {
            lock (_gate)
            {
                return _indexes.TryGetValue(indexUid, out var docs)
                    ? new Dictionary<long, JsonElement>(docs)
                    : new Dictionary<long, JsonElement>();
            }
        }

        public async Task<MeilisearchHttpResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                TotalRequests++;
            }

            if (ForceUnavailable)
            {
                throw new HttpRequestException("Meilisearch simulated outage", null, HttpStatusCode.ServiceUnavailable);
            }

            var path = StripPrefix(request.RequestUri!.AbsolutePath);
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);

            lock (_gate)
            {
                LastAuthHeader = request.Headers.Authorization?.ToString();

                if (request.Method == HttpMethod.Get && path == "/health")
                {
                    return new MeilisearchHttpResponse(HttpStatusCode.OK, "{\"status\":\"available\"}");
                }

                if (request.Method == HttpMethod.Get && path.StartsWith("/tasks/", StringComparison.Ordinal))
                {
                    TaskPollCount++;
                    var uid = long.Parse(path["/tasks/".Length..], System.Globalization.CultureInfo.InvariantCulture);
                    if (_tasks.TryGetValue(uid, out var task))
                    {
                        task.OnPoll?.Invoke();
                        _tasks[uid] = (task.Status, task.ErrorCode, task.ErrorMessage, null);
                        if (task.Status == "failed")
                        {
                            var failedJson = JsonSerializer.Serialize(new
                            {
                                uid,
                                status = "failed",
                                error = new { code = task.ErrorCode ?? "internal", message = task.ErrorMessage ?? "failed" },
                            });
                            return new MeilisearchHttpResponse(HttpStatusCode.OK, failedJson);
                        }

                        return new MeilisearchHttpResponse(HttpStatusCode.OK, $"{{\"uid\":{uid},\"status\":\"succeeded\"}}");
                    }

                    return new MeilisearchHttpResponse(HttpStatusCode.NotFound, "{}");
                }

                if (request.Method == HttpMethod.Post && path == "/indexes")
                {
                    using var req = JsonDocument.Parse(body);
                    var uid = req.RootElement.GetProperty("uid").GetString()!;
                    var exists = _indexes.ContainsKey(uid);
                    return EnqueueTask(() =>
                    {
                        if (!_indexes.ContainsKey(uid))
                        {
                            _indexes[uid] = [];
                        }
                    }, alreadyExists: exists);
                }

                if (request.Method == HttpMethod.Post && path == "/swap-indexes")
                {
                    using var req = JsonDocument.Parse(body);
                    var pair = req.RootElement[0].GetProperty("indexes");
                    var left = pair[0].GetString()!;
                    var right = pair[1].GetString()!;
                    return EnqueueTask(() =>
                    {
                        var leftDocs = _indexes.GetValueOrDefault(left) ?? [];
                        var rightDocs = _indexes.GetValueOrDefault(right) ?? [];
                        _indexes[left] = rightDocs;
                        _indexes[right] = leftDocs;
                        SwapCount++;
                    });
                }

                if (path.StartsWith("/indexes/", StringComparison.Ordinal))
                {
                    var rest = path["/indexes/".Length..];
                    var slash = rest.IndexOf('/');
                    var indexUid = slash < 0 ? rest : rest[..slash];
                    var suffix = slash < 0 ? "" : rest[slash..];

                    if (request.Method == HttpMethod.Delete && suffix.Length == 0)
                    {
                        if (!_indexes.ContainsKey(indexUid))
                        {
                            return new MeilisearchHttpResponse(HttpStatusCode.NotFound, "{}");
                        }

                        return EnqueueTask(() => _indexes.Remove(indexUid));
                    }

                    if (request.Method == HttpMethod.Get && suffix == "/stats")
                    {
                        if (!_indexes.TryGetValue(indexUid, out var docs))
                        {
                            return new MeilisearchHttpResponse(HttpStatusCode.NotFound, "{\"code\":\"index_not_found\"}");
                        }

                        return new MeilisearchHttpResponse(HttpStatusCode.OK, $"{{\"numberOfDocuments\":{docs.Count}}}");
                    }

                    if (request.Method == HttpMethod.Patch && suffix == "/settings")
                    {
                        return EnqueueTask(() =>
                        {
                            if (!_indexes.ContainsKey(indexUid))
                            {
                                _indexes[indexUid] = [];
                            }

                            SettingsSynced = true;
                        });
                    }

                    if (request.Method == HttpMethod.Post && suffix == "/documents")
                    {
                        var items = new List<(long Id, JsonElement Doc)>();
                        using (var doc = JsonDocument.Parse(body))
                        {
                            foreach (var item in doc.RootElement.EnumerateArray())
                            {
                                items.Add((item.GetProperty("id").GetInt64(), item.Clone()));
                            }
                        }

                        return EnqueueTask(() =>
                        {
                            if (!_indexes.TryGetValue(indexUid, out var target))
                            {
                                target = [];
                                _indexes[indexUid] = target;
                            }

                            foreach (var (id, item) in items)
                            {
                                target[id] = item;
                            }
                        });
                    }

                    if (request.Method == HttpMethod.Post && suffix == "/documents/delete-batch")
                    {
                        var ids = new List<long>();
                        using (var doc = JsonDocument.Parse(body))
                        {
                            foreach (var item in doc.RootElement.EnumerateArray())
                            {
                                ids.Add(item.GetInt64());
                            }
                        }

                        return EnqueueTask(() =>
                        {
                            if (_indexes.TryGetValue(indexUid, out var target))
                            {
                                foreach (var id in ids)
                                {
                                    target.Remove(id);
                                }
                            }
                        });
                    }

                    if (request.Method == HttpMethod.Delete && suffix == "/documents")
                    {
                        return EnqueueTask(() =>
                        {
                            if (_indexes.TryGetValue(indexUid, out var target))
                            {
                                target.Clear();
                            }
                        });
                    }

                    if (request.Method == HttpMethod.Post && suffix == "/search")
                    {
                        SearchRequests++;
                        if (!_indexes.TryGetValue(indexUid, out var target))
                        {
                            return new MeilisearchHttpResponse(HttpStatusCode.NotFound, "{\"code\":\"index_not_found\"}");
                        }

                        using var req = JsonDocument.Parse(body);
                        var q = req.RootElement.GetProperty("q").GetString() ?? "";
                        var hits = new List<object>();
                        foreach (var entry in target.Values)
                        {
                            var title = entry.GetProperty("title").GetString() ?? "";
                            var text = entry.GetProperty("body").GetString() ?? "";
                            if (title.Contains(q, StringComparison.OrdinalIgnoreCase) || text.Contains(q, StringComparison.OrdinalIgnoreCase))
                            {
                                hits.Add(new
                                {
                                    id = entry.GetProperty("id").GetInt64(),
                                    type = entry.GetProperty("type").GetString(),
                                    title,
                                    slug = entry.GetProperty("slug").GetString(),
                                    isProtected = entry.GetProperty("isProtected").GetBoolean(),
                                    _rankingScore = title.Contains(q, StringComparison.OrdinalIgnoreCase) ? 0.98 : 0.72,
                                    _formatted = new { body = text },
                                });
                            }
                        }

                        var payload = JsonSerializer.Serialize(new { hits, estimatedTotalHits = hits.Count });
                        return new MeilisearchHttpResponse(HttpStatusCode.OK, payload);
                    }
                }

                return new MeilisearchHttpResponse(HttpStatusCode.NotFound, "{}");
            }
        }

        private MeilisearchHttpResponse EnqueueTask(Action apply, bool alreadyExists = false)
        {
            var taskUid = _nextTaskUid++;
            if (alreadyExists)
            {
                _tasks[taskUid] = ("failed", "index_already_exists", "Index already exists.", null);
                return new MeilisearchHttpResponse(HttpStatusCode.Accepted, $"{{\"taskUid\":{taskUid},\"status\":\"enqueued\"}}");
            }

            if (FailNextTaskMessage is { } failure)
            {
                FailNextTaskMessage = null;
                _tasks[taskUid] = ("failed", "internal", failure, null);
                return new MeilisearchHttpResponse(HttpStatusCode.Accepted, $"{{\"taskUid\":{taskUid},\"status\":\"enqueued\"}}");
            }

            // 模拟真实 Meilisearch 异步模型：直到客户端轮询 /tasks/{uid} 时才落地变更
            _tasks[taskUid] = ("succeeded", null, null, apply);
            return new MeilisearchHttpResponse(HttpStatusCode.Accepted, $"{{\"taskUid\":{taskUid},\"status\":\"enqueued\"}}");
        }

        private static string StripPrefix(string path)
        {
            foreach (var marker in new[] { "/health", "/tasks/", "/indexes", "/swap-indexes" })
            {
                var idx = path.IndexOf(marker, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    return path[idx..];
                }
            }

            return path;
        }
    }
}
