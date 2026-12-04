using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Blocks;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Data.Entities;
using NetPress.Hooks;
using NetPress.Modules.Posts;
using NetPress.Routing;

namespace NetPress.Contents.Tests;

/// <summary>便签类型（不支持修订，挂主题分类法）、备忘类型（只留 2 条修订）、带字段的主题分类法；记录术语与修订钩子。</summary>
public sealed class TaxonomyPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("note", t => t.Label("便签").Supports(ContentFeature.Title | ContentFeature.Body).Public("/notes/{slug}").Taxonomies("topic"));
        shell.ContentTypes.Add("memo", t => t.Label("备忘").Public("/memos/{slug}").Revisions(keep: 2));
        shell.Taxonomies.Add("topic", t => t.Label("主题").Public("topic").Fields(f => f
            .Color("color", "颜色")
            .Integer("weight", "权重", indexed: true, min: 0)
            .Text("region", "地区", indexed: true)
            .Boolean("featured", "精选", indexed: true)
            .DateTime("launched_at", "上线时间", indexed: true)
            .Select("badges", "标记", ["a", "b", "c"], indexed: true, multiple: true)
            .Media("cover", "封面", indexed: true)));
        shell.Hooks.On(TermHooks.Saved, static (e, ctx) => Record(ctx, $"term-saved:{e.Term.Taxonomy}/{e.Term.Slug}:{(e.IsNew ? "new" : "update")}"), id: "term-saved");
        shell.Hooks.On(TermHooks.Deleted, static (e, ctx) => Record(ctx, $"term-deleted:{e.Taxonomy}/{e.Id}"), id: "term-deleted");
        shell.Hooks.On(ContentHooks.RevisionCreated, static (e, ctx) => Record(ctx, $"revision:{e.Revision.Kind}:{e.Revision.Title}"), id: "revision");
        shell.Hooks.On(ContentHooks.Restored, static (e, ctx) => Record(ctx, $"restored:{e.Revision.Id}:{e.Content.Title}"), id: "restored");
    }

    private static ValueTask Record(HookContext ctx, string entry)
    {
        ctx.Services.GetRequiredService<Recorder>().Add(entry);
        return ValueTask.CompletedTask;
    }
}

public sealed class TaxonomyRegistryTests
{
    [Fact]
    public void 注册修改与挂接关系取并集()
    {
        var registry = new TaxonomyRegistry(NullLogger<TaxonomyRegistry>.Instance);
        registry.Add("category", static t => t.Label("分类").Hierarchical().Public("category").For("post"));
        registry.Add("tag", static t => t.Label("标签").Public("tag"));
        registry.Modify("tag", static t => t.For("post", "page"));
        registry.Modify("missing", static t => t.For("post"));
        Assert.Throws<InvalidOperationException>(() => registry.Add("tag", static t => t.Label("再来")));
        Assert.Throws<ArgumentException>(() => registry.Add("Bad_Name", static t => t.Label("x")));
        Assert.Throws<ArgumentException>(() => registry.Add("x", static t => t.Public("Bad Segment")));
        registry.Freeze();
        Assert.Throws<InvalidOperationException>(() => registry.Add("later", static t => t.Label("晚了")));

        var post = new ContentTypeDefinition { Name = "post", Label = "文章" };
        var page = new ContentTypeDefinition { Name = "page", Label = "页面" };
        var eventType = new ContentTypeDefinition { Name = "event", Label = "活动", Taxonomies = ["category"] };
        Assert.Equal(["category", "tag"], registry.ForContentType(post).Select(static t => t.Name));
        Assert.Equal(["tag"], registry.ForContentType(page).Select(static t => t.Name));
        Assert.Equal(["category"], registry.ForContentType(eventType).Select(static t => t.Name));
        Assert.True(registry.Get("category").Hierarchical);
        Assert.Equal("netpress", registry.Get("tag").PluginId);
        Assert.Throws<KeyNotFoundException>(() => registry.Get("missing"));
    }
}

/// <summary>术语与修订：术语保存生成 slug、同分类法内唯一、分层与父术语校验、字段、查询与删除；内容挂术语的校验、关联与计数；多分类法包含排除、后代、状态计数与缓存失效；保存生成修订、发布记为 publish、没变化不记、自动保存每人一条、可恢复、删内容连带删；不支持修订的类型不记，按类型保留条数。</summary>
public sealed class TermStoreAndRevisionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 术语校验挂术语计数按术语查询与修订自动保存恢复()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(TaxonomyPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();

        // —— 步骤：术语保存生成 slug，同分类法内唯一，分层与父术语校验 ——
        // 站点启动时建默认分类「未分类」也会触发保存钩子，这里只看之后的
        Assert.Equal(["term-saved:category/uncategorized:new"], factory.Recorder.Events);
        factory.Recorder.Clear();

        var tech = (await store.SaveAsync(new TermDraft("category") { Name = " 技术 ", Description = " 技术文章 " }, Ct)).Term!;
        Assert.True(tech.Id > 0);
        Assert.NotEqual(Guid.Empty, tech.Uid);
        Assert.Equal("技术", tech.Name);
        Assert.Equal("技术", tech.Slug);
        Assert.Equal("技术文章", tech.Description);
        Assert.Null(tech.ParentId);
        Assert.Equal(0, tech.Count);
        Assert.Equal(0, tech.Version);
        Assert.Equal(["term-saved:category/技术:new"], factory.Recorder.Events);

        var again = (await store.SaveAsync(new TermDraft("category") { Name = "技术" }, Ct)).Term!;
        Assert.Equal("技术-2", again.Slug);
        var dotnet = (await store.SaveAsync(new TermDraft("category") { Name = ".NET", Slug = "dotnet", ParentId = tech.Id }, Ct)).Term!;
        Assert.Equal(tech.Id, dotnet.ParentId);
        var efcore = (await store.SaveAsync(new TermDraft("category") { Name = "EF Core", ParentId = dotnet.Id }, Ct)).Term!;
        Assert.Equal("ef-core", efcore.Slug);

        var flat = await store.SaveAsync(new TermDraft("tag") { Name = "x", ParentId = tech.Id }, Ct);
        Assert.Equal(["分类法 tag 不分层，术语不能有父术语"], flat.Messages);
        var wrongParent = await store.SaveAsync(new TermDraft("category") { Name = "y", ParentId = 9999 }, Ct);
        Assert.Equal(["父术语 9999 不存在或不属于分类法 category"], wrongParent.Messages);
        var self = await store.SaveAsync(tech.ToDraft() with { ParentId = tech.Id }, Ct);
        Assert.Equal(["术语不能以自己为父术语"], self.Messages);
        var cycle = await store.SaveAsync(tech.ToDraft() with { ParentId = efcore.Id }, Ct);
        Assert.Equal([$"父术语 {efcore.Id} 是本术语的后代，会成环"], cycle.Messages);
        var empty = await store.SaveAsync(new TermDraft("tag") { Name = "  " }, Ct);
        Assert.Equal(["术语名称不能为空"], empty.Messages);
        var tooLongName = await store.SaveAsync(new TermDraft("tag") { Name = new string('名', 201) }, Ct);
        Assert.Equal(["术语名称不能超过 200 个字符"], tooLongName.Messages);
        await Assert.ThrowsAsync<ContentException>(() => store.SaveAsync(new TermDraft("nope") { Name = "x" }, Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.SaveAsync(new TermDraft("tag") { Name = "x", Slug = "a/b" }, Ct));
        await Assert.ThrowsAsync<ContentConflictException>(() => store.SaveAsync(tech.ToDraft() with { Version = 5, Name = "改" }, Ct));
        await Assert.ThrowsAsync<ContentNotFoundException>(() => store.SaveAsync(new TermDraft("category") { Id = 9999, Name = "x" }, Ct));
        // 冲突或保存失败后不能污染当前作用域 ChangeTracker：同一作用域后续保存仍可正常成功
        var afterConflict = await store.SaveAsync(new TermDraft("tag") { Name = "recovery-ok" }, Ct);
        Assert.False(afterConflict.Vetoed);
        Assert.True(await store.DeleteAsync(afterConflict.Term!.Id, Ct));

        // 字段：主题分类法的颜色与权重
        var topic = await store.SaveAsync(new TermDraft("topic") { Name = "红", Fields = FieldTypeTests.Fields(("color", "\"#FF0000\""), ("weight", "-1")) }, Ct);
        Assert.Equal(["权重（weight）不能小于 0"], topic.Messages);
        var red = (await store.SaveAsync(new TermDraft("topic") { Name = "红", Fields = FieldTypeTests.Fields(("color", "\"#FF0000\""), ("weight", "3")) }, Ct)).Term!;
        Assert.Equal("#ff0000", red.Fields["color"].GetString());
        Assert.Equal(3, red.Fields["weight"].GetInt32());
        var unknownField = await store.SaveAsync(new TermDraft("tag") { Name = "z", Fields = FieldTypeTests.Fields(("color", "\"#000\"")) }, Ct);
        Assert.Equal(["分类法 tag 没有声明字段「color」"], unknownField.Messages);

        // 术语字段索引：写入、筛选、排序（多值取最小，升降序均缺失值在后，同值按 ID 升序）、校验错误与回填
        var termDb = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var zero = (await store.SaveAsync(new TermDraft("topic")
        {
            Name = "零权",
            Slug = "zero",
            Fields = FieldTypeTests.Fields(("weight", "0"), ("region", "\"jp\""), ("featured", "true"), ("launched_at", "\"2026-11-01T00:00:00Z\""), ("badges", "[\"b\",\"a\"]"), ("cover", "11")),
        }, Ct)).Term!;
        var tie = (await store.SaveAsync(new TermDraft("topic")
        {
            Name = "同权",
            Slug = "tie",
            Fields = FieldTypeTests.Fields(("weight", "3"), ("region", "\"jp-east\""), ("featured", "false"), ("launched_at", "\"2026-11-02T00:00:00Z\""), ("badges", "[\"b\",\"c\"]"), ("cover", "22")),
        }, Ct)).Term!;
        var missing = (await store.SaveAsync(new TermDraft("topic") { Name = "缺省", Slug = "missing" }, Ct)).Term!;

        Assert.Equal(1, await termDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == red.Id, Ct));
        Assert.Equal(7, await termDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == zero.Id, Ct));
        Assert.Equal(0, await termDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == missing.Id, Ct));

        var topicQuery = TermQuery.For("topic");
        Assert.Equal([zero.Id, red.Id, tie.Id, missing.Id], (await store.QueryAsync(topicQuery.OrderByFieldValue("weight"), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([red.Id, tie.Id, zero.Id, missing.Id], (await store.QueryAsync(topicQuery.OrderByFieldValue("weight", descending: true), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([zero.Id, tie.Id, red.Id, missing.Id], (await store.QueryAsync(topicQuery.OrderByFieldValue("badges"), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([tie.Id, zero.Id, red.Id, missing.Id], (await store.QueryAsync(topicQuery.OrderByFieldValue("badges", descending: true), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([zero.Id, tie.Id], (await store.QueryAsync(topicQuery.WhereField("region", FieldOp.StartsWith, "jp").OrderByFieldValue("launched_at"), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([tie.Id], (await store.QueryAsync(topicQuery.WhereField("region", FieldOp.Contains, "east"), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([zero.Id], (await store.QueryAsync(topicQuery.WhereField("featured", FieldOp.Equal, true), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([zero.Id], (await store.QueryAsync(topicQuery.WhereField("cover", FieldOp.Equal, 11), Ct)).Items.Select(static t => t.Id));
        Assert.Equal([red.Id, tie.Id, missing.Id], (await store.QueryAsync(topicQuery.WhereField("cover", FieldOp.NotEqual, 11).OrderByFieldValue("weight"), Ct)).Items.Select(static t => t.Id));
        // 多值字段筛选不产生重复行，Total 准确，且与 TermOrder.Include 协同工作
        var multiMatch = await store.QueryAsync(topicQuery.WhereField("badges", FieldOp.Equal, "b").OrderByFieldValue("weight").Paged(1, 1), Ct);
        Assert.Equal(2, multiMatch.Total);
        Assert.Equal([zero.Id], multiMatch.Items.Select(static t => t.Id));
        Assert.Equal([red.Id, missing.Id], (await store.QueryAsync(topicQuery.WhereField("badges", FieldOp.NotEqual, "b").OrderByFieldValue("weight"), Ct)).Items.Select(static t => t.Id));
        var includeFiltered = await store.QueryAsync(topicQuery.WhereField("weight", FieldOp.GreaterOrEqual, 0) with { Ids = [tie.Id, missing.Id, zero.Id], Order = TermOrder.Include }, Ct);
        Assert.Equal([tie.Id, zero.Id], includeFiltered.Items.Select(static t => t.Id));
        Assert.Equal(2, includeFiltered.Total);

        // 非法查询明确报错：缺分类法、未注册分类法、未声明/未索引字段、非法值与 Include 排序冲突
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(new TermQuery().WhereField("weight", FieldOp.Equal, 3), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(TermQuery.For("nope").WhereField("weight", FieldOp.Equal, 3), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(topicQuery.WhereField("color", FieldOp.Equal, "#ff0000"), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(topicQuery.OrderByFieldValue("color"), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(topicQuery.WhereField("weight", FieldOp.Equal, "not-a-number"), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(topicQuery.WhereField("launched_at", FieldOp.Equal, "not-a-date"), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(topicQuery.WhereField("cover", FieldOp.Greater, 1), Ct));
        await Assert.ThrowsAsync<ContentException>(() => store.QueryAsync(topicQuery.OrderByFieldValue("weight") with { Ids = [red.Id], Order = TermOrder.Include }, Ct));

        // 改值、清空与删除同步更新/级联清理索引行，重建任务可恢复历史索引
        var updatedTie = (await store.SaveAsync(tie.ToDraft() with { Fields = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal) }, Ct)).Term!;
        Assert.Equal(0, await termDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == updatedTie.Id, Ct));
        Assert.Equal(7, await termDb.TermFieldIndex.Where(i => i.TermId == zero.Id).ExecuteDeleteAsync(Ct));
        Assert.Equal(0, (await store.QueryAsync(topicQuery.WhereField("region", FieldOp.Equal, "jp"), Ct)).Total);
        var termIndexer = scope.ServiceProvider.GetRequiredService<ITermIndexer>();
        Assert.Equal(4, await termIndexer.ReindexAsync("topic", Ct));
        Assert.Equal(7, await termDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == zero.Id, Ct));
        Assert.Equal(1, (await store.QueryAsync(topicQuery.WhereField("region", FieldOp.Equal, "jp"), Ct)).Total);
        await Assert.ThrowsAsync<ContentException>(() => termIndexer.ReindexAsync("nope", Ct));
        Assert.True(await store.DeleteAsync(zero.Id, Ct));
        Assert.Equal(0, await termDb.TermFieldIndex.AsNoTracking().CountAsync(i => i.TermId == zero.Id, Ct));
        Assert.True(await store.DeleteAsync(updatedTie.Id, Ct));
        Assert.True(await store.DeleteAsync(missing.Id, Ct));

        // 读取与查询
        Assert.Equal(tech, await store.GetAsync(tech.Id, Ct));
        Assert.Equal(dotnet, await store.FindAsync("category", "dotnet", Ct));
        Assert.Null(await store.FindAsync("tag", "dotnet", Ct));
        Assert.Equal(["技术", "技术-2", "uncategorized"], (await store.QueryAsync(TermQuery.For("category") with { TopLevel = true }, Ct)).Items.Select(static t => t.Slug));
        Assert.Equal(["dotnet"], (await store.QueryAsync(TermQuery.For("category") with { ParentId = tech.Id }, Ct)).Items.Select(static t => t.Slug));
        Assert.Equal(["ef-core"], (await store.QueryAsync(new TermQuery { Search = "ef" }, Ct)).Items.Select(static t => t.Slug));
        Assert.Equal(5, (await store.QueryAsync(TermQuery.For("category"), Ct)).Total);
        var pagedFirst = await store.QueryAsync(TermQuery.For("category").Paged(1, 2), Ct);
        Assert.Equal(2, pagedFirst.Items.Count);
        Assert.Equal(5, pagedFirst.Total);
        var pagedExact = await store.QueryAsync(TermQuery.For("category").Paged(1, 5), Ct);
        Assert.Equal(5, pagedExact.Items.Count);
        Assert.Equal(5, pagedExact.Total);
        var pagedSecond = await store.QueryAsync(TermQuery.For("category").Paged(2, 2), Ct);

        // 多分类法批量查询：参数校验、旧 ITermStore 兼容回退（含同名次序差异边界）、单条 SQL 与跨分块命令数
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.ForTaxonomiesAsync(null!, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ForTaxonomiesAsync(["category"], limitPerTaxonomy: 0, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.ForTaxonomiesAsync(["category"], limitPerTaxonomy: TermQuery.MaxPageSize + 1, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => store.ForTaxonomiesAsync(["category", " "], cancellationToken: Ct));
        var legacyTermStore = new LegacyTermStore(store);
        await Assert.ThrowsAsync<ArgumentException>(() => legacyTermStore.ForTaxonomiesAsync(["category", ""], cancellationToken: Ct));
        Assert.Equal(0, legacyTermStore.QueryCalls);

        var batchSqlCount = 0;
        IReadOnlyDictionary<string, IReadOnlyList<Term>> batched;
        using (new TermSqlObserver(cmd =>
        {
            if (cmd.Contains("terms", StringComparison.OrdinalIgnoreCase))
            {
                batchSqlCount++;
            }
        }))
        {
            batched = await store.ForTaxonomiesAsync(["category", "tag", "topic", "category"], limitPerTaxonomy: 3, hideEmpty: false, Ct);
        }

        Assert.Equal(1, batchSqlCount);
        var fallback = await legacyTermStore.ForTaxonomiesAsync(["category", "tag", "topic", "category"], limitPerTaxonomy: 3, hideEmpty: false, Ct);
        Assert.Equal(3, legacyTermStore.QueryCalls);
        Assert.Equal(batched.Count, fallback.Count);
        foreach (var key in new[] { "category", "tag", "topic" })
        {
            Assert.Equal(batched[key].Select(static t => t.Id), fallback[key].Select(static t => t.Id));
        }

        // 跨分块（52 个不同分类法 > 每块 50）恰好发 2 条 SQL，且第 2 块真实数据（topic）与首块（category）合并完整
        var chunkSqlCount = 0;
        var chunkInput = new List<string> { "category" };
        chunkInput.AddRange(Enumerable.Range(1, 49).Select(static i => $"chunk-pad-{i:D2}"));
        chunkInput.Add("topic");
        chunkInput.Add("tag");
        IReadOnlyDictionary<string, IReadOnlyList<Term>> chunked;
        using (new TermSqlObserver(cmd =>
        {
            if (cmd.Contains("terms", StringComparison.OrdinalIgnoreCase))
            {
                chunkSqlCount++;
            }
        }))
        {
            chunked = await store.ForTaxonomiesAsync(chunkInput, limitPerTaxonomy: 3, hideEmpty: false, Ct);
        }

        Assert.Equal(2, chunkSqlCount);
        Assert.Equal(52, chunked.Count);
        Assert.Equal(batched["category"].Select(static t => t.Id), chunked["category"].Select(static t => t.Id));
        Assert.Equal(batched["topic"].Select(static t => t.Id), chunked["topic"].Select(static t => t.Id));
        Assert.Empty(chunked["chunk-pad-49"]);

        // 同名术语截断：内置 ITermBatchStore 固定按 (Name ASC, Id ASC) 取较小 ID；自定义旧 ITermStore 回退保留其自身 TermOrder.Name 次序
        var builtInDup = await store.ForTaxonomiesAsync(["category", "topic"], limitPerTaxonomy: 4, hideEmpty: false, Ct);
        var builtInTechIds = builtInDup["category"].Where(static t => t.Name == "技术").Select(static t => t.Id).ToArray();
        Assert.Equal([tech.Id, again.Id], builtInTechIds);
        var reverseDupLegacy = new LegacyTermStore(store, reverseDuplicateNames: true);
        var legacyDup = await reverseDupLegacy.ForTaxonomiesAsync(["category"], limitPerTaxonomy: 4, hideEmpty: false, Ct);
        Assert.Equal([again.Id, tech.Id], legacyDup["category"].Where(static t => t.Name == "技术").Select(static t => t.Id));

        Assert.Empty(await store.ForTaxonomiesAsync([], cancellationToken: Ct));
        Assert.Empty(await legacyTermStore.ForTaxonomiesAsync([], cancellationToken: Ct));
        Assert.Equal(2, pagedSecond.Items.Count);
        Assert.Equal(5, pagedSecond.Total);
        var pagedBeyond = await store.QueryAsync(TermQuery.For("category").Paged(9, 2), Ct);
        Assert.Empty(pagedBeyond.Items);
        Assert.Equal(5, pagedBeyond.Total);
        var pagedEmpty = await store.QueryAsync(TermQuery.For("category") with { Search = "no-such-term" }, Ct);
        Assert.Empty(pagedEmpty.Items);
        Assert.Equal(0, pagedEmpty.Total);
        Assert.Equal(["dotnet", "ef-core"], (await store.DescendantsAsync(tech.Id, Ct)).Select(static t => t.Slug));
        Assert.Empty(await store.DescendantsAsync(efcore.Id, Ct));

        // 修改：slug 不变、版本 +1
        var renamed = (await store.SaveAsync(tech.ToDraft() with { Name = "技术与工程" }, Ct)).Term!;
        Assert.Equal("技术", renamed.Slug);
        Assert.Equal(1, renamed.Version);
        Assert.Contains("term-saved:category/技术:update", factory.Recorder.Events);

        // 删除中间节点：子术语挂到祖父下
        factory.Recorder.Clear();
        Assert.True(await store.DeleteAsync(dotnet.Id, Ct));
        Assert.False(await store.DeleteAsync(dotnet.Id, Ct));
        Assert.Equal(tech.Id, (await store.GetAsync(efcore.Id, Ct))!.ParentId);
        Assert.Equal([$"term-deleted:category/{dotnet.Id}"], factory.Recorder.Events);

        // 分层术语后代计数支持对象缓存并在新文章发布到子分类后自动失效更新。
        var initialDescCounts = await store.PublishedCountsAsync("category", includeDescendants: true, Ct);
        Assert.Equal(0, initialDescCounts[tech.Id]);
        var cachedDescCounts = await store.PublishedCountsAsync("category", includeDescendants: true, Ct);
        Assert.Same(initialDescCounts, cachedDescCounts);
        var childPost = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "后代计数文",
            Status = ContentStatus.Published,
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [efcore.Id] },
        }, Ct)).Content!;
        var updatedDescCounts = await store.PublishedCountsAsync("category", includeDescendants: true, Ct);
        Assert.Equal(1, updatedDescCounts[tech.Id]);
        Assert.Equal(1, updatedDescCounts[efcore.Id]);
        Assert.True(await contents.DeleteAsync(childPost.Id, Ct));

        // —— 步骤：内容挂术语校验关联并维护计数 ——
        var science = (await store.SaveAsync(new TermDraft("category") { Name = "科学" }, Ct)).Term!;
        var a = (await store.SaveAsync(new TermDraft("tag") { Name = "a" }, Ct)).Term!;
        var b = (await store.SaveAsync(new TermDraft("tag") { Name = "b" }, Ct)).Term!;

        var rejected = await contents.SaveAsync(new ContentDraft("page")
        {
            Title = "页",
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [science.Id], ["nope"] = [1] },
        }, Ct);
        Assert.Equal(["分类法 category 没有挂在内容类型 page 上", "分类法 nope 没有注册"], rejected.Messages);
        var wrongTaxonomy = await contents.SaveAsync(new ContentDraft("post") { Title = "x", Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [a.Id], ["tag"] = [9999] } }, Ct);
        Assert.Equal([$"术语 {a.Id} 不存在或不属于分类法 category", "术语 9999 不存在或不属于分类法 tag"], wrongTaxonomy.Messages);

        var post = (await contents.SaveAsync(new ContentDraft("post")
        {
            Title = "文",
            Status = ContentStatus.Published,
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [science.Id], ["tag"] = [b.Id, a.Id, b.Id], ["topic"] = [] },
        }, Ct)).Content!;
        Assert.Equal(["category", "tag"], post.Terms.Keys.Order(StringComparer.Ordinal));
        Assert.Equal([b.Id, a.Id], post.Terms["tag"]);
        Assert.Equal(post, await contents.GetAsync(post.Id, Ct));
        Assert.Equal(post, await contents.FindAsync("post", post.Slug, Ct));
        Assert.Equal(post, (await contents.QueryAsync(new ContentQuery { Types = ["post"] }, Ct)).Items.Single());
        var attached = await store.ForContentAsync(post.Id, Ct);
        Assert.Equal(["b", "a"], attached["tag"].Select(static t => t.Slug));
        Assert.Equal("科学", attached["category"].Single().Name);
        Assert.Equal(1, (await store.GetAsync(science.Id, Ct))!.Count);
        Assert.Equal(1, (await store.GetAsync(a.Id, Ct))!.Count);
        Assert.Equal(0, (await store.GetAsync(red.Id, Ct))!.Count);

        // 便签挂主题（通过内容类型声明的 Taxonomies）
        var note = (await contents.SaveAsync(new ContentDraft("note") { Title = "便签", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["topic"] = [red.Id] } }, Ct)).Content!;
        Assert.Equal([red.Id], note.Terms["topic"]);
        Assert.Equal(1, (await store.GetAsync(red.Id, Ct))!.Count);

        // 退回草稿：计数减；换术语：整体替换
        var draft = (await contents.SaveAsync(post.ToDraft() with { Status = ContentStatus.Draft }, Ct)).Content!;
        Assert.Equal(0, (await store.GetAsync(science.Id, Ct))!.Count);
        Assert.Equal(0, (await store.GetAsync(a.Id, Ct))!.Count);
        var swapped = (await contents.SaveAsync(draft.ToDraft() with { Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["tag"] = [a.Id] } }, Ct)).Content!;
        Assert.Equal([a.Id], swapped.Terms["tag"]);
        // 分类一个都没选：进默认分类「未分类」（同 WordPress）
        Assert.Equal([(await store.DefaultAsync("category", Ct))!.Id], swapped.Terms["category"]);
        Assert.Equal(1, (await store.GetAsync(a.Id, Ct))!.Count);
        Assert.Equal(0, (await store.GetAsync(b.Id, Ct))!.Count);
        Assert.Equal(0, (await store.GetAsync(science.Id, Ct))!.Count);
        Assert.Empty(await store.ForContentAsync(9999, Ct));

        // 删除内容：计数归零；删除术语：内容的关联解除
        Assert.True(await contents.DeleteAsync(swapped.Id, Ct));
        Assert.Equal(0, (await store.GetAsync(a.Id, Ct))!.Count);
        Assert.True(await store.DeleteAsync(red.Id, Ct));
        Assert.Empty((await contents.GetAsync(note.Id, Ct))!.Terms);

        // —— 步骤：按术语查询含后代，多条过滤取交集 ——
        var root = (await store.SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech" }, Ct)).Term!;
        var child = (await store.SaveAsync(new TermDraft("category") { Name = ".NET", Slug = "dotnet", ParentId = root.Id }, Ct)).Term!;
        var life = (await store.SaveAsync(new TermDraft("category") { Name = "生活", Slug = "life" }, Ct)).Term!;
        var x = (await store.SaveAsync(new TermDraft("tag") { Name = "x" }, Ct)).Term!;

        async Task<long> Create(string title, long? category, long? tag)
        {
            var draftTerms = new Dictionary<string, IReadOnlyList<long>>();
            if (category is { } c)
            {
                draftTerms["category"] = [c];
            }

            if (tag is { } t)
            {
                draftTerms["tag"] = [t];
            }

            var result = await contents.SaveAsync(new ContentDraft("post") { Title = title, Status = ContentStatus.Published, Terms = draftTerms }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            return result.Content!.Id;
        }

        var p1 = await Create("p1", root.Id, null);
        var p2 = await Create("p2", child.Id, x.Id);
        var p3 = await Create("p3", life.Id, null);
        var p4 = await Create("p4", null, x.Id);
        var query = new ContentQuery { Types = ["post"], Order = ContentOrder.TitleAscending };

        async Task<List<long>> Ids(ContentQuery q)
        {
            var full = await contents.QueryAsync(q, Ct);
            var outline = await Assert.IsAssignableFrom<IContentOutlineStore>(contents).QueryOutlineAsync(q, Ct);
            Assert.Equal(full.Total, outline.Total);
            Assert.Equal(full.Items.Select(static c => c.Id), outline.Items.Select(static c => c.Id));
            return [.. full.Items.Select(static c => c.Id)];
        }

        Assert.Equal([p1, p2], await Ids(query.InTerm("category", "tech")));
        Assert.Equal([p1], await Ids(query.InTerm("category", "tech", includeChildren: false)));
        Assert.Equal([p2], await Ids(query.InTerm("category", "dotnet")));
        Assert.Equal([p2, p3], await Ids(query.InTerms("category", "dotnet", "life")));
        Assert.Equal([p2, p4], await Ids(query.InTermIds("tag", x.Id)));
        // 跨分类法的术语 ID 不得命中当前分类法筛选
        Assert.Empty(await Ids(query.InTermIds("category", x.Id)));
        Assert.Empty(await Ids(query.InTermIds("tag", root.Id)));
        Assert.Equal([p2], await Ids(query.InTerm("category", "tech").InTerms("tag", "x")));
        Assert.Empty(await Ids(query.InTerm("category", "nope")));
        Assert.Empty(await Ids(query.InTerm("category", "life").InTerms("tag", "x")));
        Assert.Equal(2, (await contents.QueryAsync(query.InTerm("category", "tech").Paged(1, 1), Ct)).Total);
        await Assert.ThrowsAsync<ContentException>(() => contents.QueryAsync(query.InTerm("nope", "x"), Ct));

        // 同一站点交叉筛选：条件之间取交集，单项的 ID 与 slug 取并集，排除也包含没有该分类法关联的文章。
        var includeTech = new TermFilter("category", ["tech"], []);
        var includeLife = new TermFilter("category", [], [life.Id]);
        var includeTag = new TermFilter("tag", [], [x.Id]);
        Assert.False(includeTech.Exclude);
        Assert.True(includeTech.IncludeChildren);
        foreach (var selection in new (TermFilter[] Filters, long[] Expected)[]
        {
            ([includeTech, includeTag], [p2]),
            ([includeTech, includeTag with { Exclude = true }], [p1]),
            ([includeTech, new("category", ["dotnet"], []) { Exclude = true }], [p1]),
            ([includeTech with { Exclude = true }, includeTag], [p4]),
            ([includeTech with { Exclude = true }, includeTag with { Exclude = true }], [p3]),
            ([includeTech, includeTech with { Exclude = true }], []),
            ([includeTech, includeTech with { Exclude = true, IncludeChildren = false }], [p2]),
            ([includeTech with { Exclude = true }], [p3, p4]),
            ([includeTech with { Exclude = true, IncludeChildren = false }], [p2, p3, p4]),
            ([new("category", ["life"], [child.Id])], [p2, p3]),
            ([new("category", ["life"], [child.Id]) { Exclude = true }], [p1, p4]),
            ([new("category", [], [root.Id, life.Id], false)], [p1, p3]),
            ([new("category", ["tech", "life"], [])], [p1, p2, p3]),
            ([new("tag", [], []) { Exclude = true }], [p1, p2, p3, p4]),
            ([new("tag", ["missing"], []) { Exclude = true }], [p1, p2, p3, p4]),
            ([new("tag", [], [long.MaxValue]) { Exclude = true }], [p1, p2, p3, p4]),
            ([includeTech, new("tag", ["missing"], []) { Exclude = true }], [p1, p2]),
            ([new("tag", [], [])], []),
            ([new("tag", ["missing"], [long.MaxValue])], []),
        })
        {
            await AssertSelectionAsync(query with { TermFilters = selection.Filters }, selection.Expected);
        }

        // 连续复用同一条件的包含与排除结果，避免缓存键漏掉 Exclude 后相互串用。
        var techQuery = query with { TermFilters = [includeTech] };
        var withoutTech = query with { TermFilters = [includeTech with { Exclude = true }] };
        var lifeQuery = query with { TermFilters = [includeLife] };
        var withoutLife = query with { TermFilters = [includeLife with { Exclude = true }] };
        var taggedTech = query with { TermFilters = [includeTech, includeTag] };
        var untaggedTech = query with { TermFilters = [includeTech, includeTag with { Exclude = true }] };
        await AssertSelectionAsync(techQuery, [p1, p2]);
        await AssertSelectionAsync(withoutTech, [p3, p4]);
        await AssertSelectionAsync(techQuery, [p1, p2]);
        await AssertSelectionAsync(lifeQuery, [p3]);
        await AssertSelectionAsync(withoutLife, [p1, p2, p4]);

        // 移动子分类后，原父级和新父级的包含、排除查询以及术语解析缓存都刷新。
        var movedChild = await store.SaveAsync(child.ToDraft() with { ParentId = life.Id }, Ct);
        Assert.False(movedChild.Vetoed, string.Join("；", movedChild.Messages));
        await AssertSelectionAsync(techQuery, [p1]);
        await AssertSelectionAsync(withoutTech, [p2, p3, p4]);
        await AssertSelectionAsync(lifeQuery, [p2, p3]);
        await AssertSelectionAsync(withoutLife, [p1, p4]);
        Assert.False((await store.SaveAsync(movedChild.Term!.ToDraft() with { ParentId = root.Id }, Ct)).Vetoed);
        await AssertSelectionAsync(techQuery, [p1, p2]);
        await AssertSelectionAsync(withoutTech, [p3, p4]);
        await AssertSelectionAsync(lifeQuery, [p3]);
        await AssertSelectionAsync(withoutLife, [p1, p2, p4]);

        // 同一篇同时挂排除标签与其他标签也必须被排除；换关联后两种方向的查询立即刷新。
        await AssertSelectionAsync(taggedTech, [p2]);
        await AssertSelectionAsync(untaggedTech, [p1]);
        var originalP1 = (await contents.GetAsync(p1, Ct))!;
        var retagged = await contents.SaveAsync(originalP1.ToDraft() with
        {
            Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [root.Id], ["tag"] = [x.Id, b.Id] },
        }, Ct);
        Assert.False(retagged.Vetoed, string.Join("；", retagged.Messages));
        await AssertSelectionAsync(taggedTech, [p1, p2]);
        await AssertSelectionAsync(untaggedTech, []);

        // 状态计数忽略状态选择与分页，但保留同一组分类法条件。
        var unpublished = await contents.SaveAsync(retagged.Content!.ToDraft() with { Status = ContentStatus.Draft }, Ct);
        Assert.False(unpublished.Vetoed, string.Join("；", unpublished.Messages));
        await AssertSelectionAsync(taggedTech, [p1, p2]);
        await AssertSelectionAsync(untaggedTech, []);
        var publishedTagged = taggedTech.WithStatus(ContentStatus.Published).Paged(1, 1);
        Assert.Equal([p2], await Ids(publishedTagged));
        var statusCounts = await contents.CountByStatusAsync(publishedTagged, Ct);
        Assert.Equal(2, statusCounts.Count);
        Assert.Equal(1, statusCounts[ContentStatus.Published]);
        Assert.Equal(1, statusCounts[ContentStatus.Draft]);

        Assert.False((await contents.SaveAsync(unpublished.Content!.ToDraft() with { Status = originalP1.Status, Terms = originalP1.Terms }, Ct)).Vetoed);
        await AssertSelectionAsync(taggedTech, [p2]);
        await AssertSelectionAsync(untaggedTech, [p1]);

        async Task AssertSelectionAsync(ContentQuery selection, long[] expected)
        {
            var page = await contents.QueryAsync(selection, Ct);
            Assert.Equal(expected, page.Items.Select(static item => item.Id));
            Assert.Equal(expected.Length, page.Total);
            var counts = await contents.CountByStatusAsync(selection, Ct);
            Assert.Equal(expected.Length, counts.Values.Sum());
            Assert.Equal(page.Items.Select(static item => item.Status).Distinct().Order(StringComparer.Ordinal), counts.Keys.Order(StringComparer.Ordinal));
            foreach (var group in page.Items.GroupBy(static item => item.Status))
            {
                Assert.Equal(group.Count(), counts[group.Key]);
            }
        }

        // 由路由构造的主查询
        var route = new RouteValues { Kind = RouteKind.TermArchive, Path = "/category/tech", Types = ["post"], Taxonomy = "category", Term = "tech", Page = 1 };
        Assert.Equal([p1, p2], await Ids(ContentQuery.FromRoute(route) with { Order = ContentOrder.TitleAscending }));

        // —— 步骤：保存生成修订，发布记为 publish，没变化不记 ——
        factory.Recorder.Clear();
        var v0 = (await contents.SaveAsync(new ContentDraft("post") { Title = "初稿", Body = BlockTree.FromText("一"), AuthorId = 7 }, Ct)).Content!;
        var v1 = (await contents.SaveAsync(v0.ToDraft() with { Title = "二稿", Body = BlockTree.FromText("二") }, Ct)).Content!;
        var v2 = (await contents.SaveAsync(v1.ToDraft() with { Status = ContentStatus.Published }, Ct)).Content!;
        var v3 = (await contents.SaveAsync(v2.ToDraft() with { SortOrder = 5 }, Ct)).Content!;
        Assert.Equal(["revision:Manual:初稿", "revision:Manual:二稿", "revision:Publish:二稿"], factory.Recorder.Events.Where(static e => e.StartsWith("revision:", StringComparison.Ordinal)));

        var revisions = await contents.RevisionsAsync(v3.Id, cancellationToken: Ct);
        Assert.Equal([RevisionKind.Publish, RevisionKind.Manual, RevisionKind.Manual], revisions.Select(static r => r.Kind));
        Assert.Equal(["二稿", "二稿", "初稿"], revisions.Select(static r => r.Title));
        Assert.All(revisions, static r => Assert.Equal(7, r.AuthorId));
        Assert.Equal("一", revisions[2].Body.Blocks[0].GetString("text"));
        Assert.Equal(revisions[2], await contents.GetRevisionAsync(revisions[2].Id, Ct));
        Assert.Null(await contents.GetRevisionAsync(9999, Ct));

        // —— 步骤：自动保存同一作者只有一条，不进正式修订列表，正式保存后作废 ——
        var auto1 = await contents.AutosaveAsync(v3.ToDraft() with { Title = "自动一", AuthorId = 7 }, Ct);
        var auto2 = await contents.AutosaveAsync(v3.ToDraft() with { Title = "自动二", AuthorId = 7 }, Ct);
        var autoOther = await contents.AutosaveAsync(v3.ToDraft() with { Title = "别人", AuthorId = 8 }, Ct);
        Assert.Equal(auto1.Id, auto2.Id);
        Assert.NotEqual(auto1.Id, autoOther.Id);
        Assert.Equal(RevisionKind.Autosave, auto2.Kind);
        Assert.Equal(3, (await contents.RevisionsAsync(v3.Id, cancellationToken: Ct)).Count);
        Assert.Equal(3, await contents.CountRevisionsAsync(v3.Id, Ct));
        var withAutosaves = await contents.RevisionsAsync(v3.Id, includeAutosaves: true, cancellationToken: Ct);
        Assert.Equal(5, withAutosaves.Count);
        Assert.Equal(["别人", "自动二"], withAutosaves.Where(static r => r.Kind == RevisionKind.Autosave).Select(static r => r.Title).Order(StringComparer.Ordinal));
        Assert.Equal("二稿", (await contents.GetAsync(v3.Id, Ct))!.Title);
        // 旧库可能已经有重复草稿。后续保存应沿用最新一条，旧链接仍可读取。
        var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
        var legacy = new ContentRevisionRecord
        {
            ContentId = v3.Id,
            Kind = "autosave",
            AuthorId = 7,
            Title = "历史草稿",
            Body = auto2.Body.ToJson(),
            Fields = "{}",
            CreatedAt = auto2.CreatedAt.AddMinutes(-1).UtcDateTime,
        };
        db.ContentRevisions.Add(legacy);
        await db.SaveChangesAsync(Ct);
        Assert.Equal(auto2.Id, (await contents.AutosaveAsync(v3.ToDraft() with { AuthorId = 7, Title = "继续编辑" }, Ct)).Id);
        Assert.Equal("历史草稿", (await contents.GetRevisionAsync(legacy.Id, Ct))!.Title);
        var v4 = (await contents.SaveAsync(v3.ToDraft() with { Title = "三稿", AuthorId = 7 }, Ct)).Content!;
        Assert.Equal(["别人"], (await contents.RevisionsAsync(v4.Id, includeAutosaves: true, cancellationToken: Ct)).Where(static r => r.Kind == RevisionKind.Autosave).Select(static r => r.Title));
        await Assert.ThrowsAsync<ContentException>(() => contents.AutosaveAsync(new ContentDraft("post") { Title = "没 ID" }, Ct));
        await Assert.ThrowsAsync<ContentNotFoundException>(() => contents.AutosaveAsync(new ContentDraft("post") { Id = 9999, Title = "没有" }, Ct));

        // —— 步骤：恢复到初稿走完整保存路径，记一条新修订，触发 Restored ——
        factory.Recorder.Clear();
        var first = revisions[2];
        var restored = (await contents.RestoreAsync(v4.Id, first.Id, v4.Version, Ct)).Content!;
        Assert.Equal("初稿", restored.Title);
        Assert.Equal("一", restored.Body.Blocks[0].GetString("text"));
        Assert.Equal(ContentStatus.Published, restored.Status);
        Assert.Equal(5, restored.SortOrder);
        Assert.Equal(["revision:Manual:初稿", $"restored:{first.Id}:初稿"], factory.Recorder.Events);
        await Assert.ThrowsAsync<ContentConflictException>(() => contents.RestoreAsync(restored.Id, first.Id, v4.Version, Ct));
        await Assert.ThrowsAsync<ContentNotFoundException>(() => contents.RestoreAsync(restored.Id, 9999, restored.Version, Ct));
        await Assert.ThrowsAsync<ContentNotFoundException>(() => contents.RestoreAsync(9999, first.Id, 0, Ct));

        // 删内容：修订随之删除
        Assert.True(await contents.DeleteAsync(restored.Id, Ct));
        Assert.Empty(await contents.RevisionsAsync(restored.Id, includeAutosaves: true, cancellationToken: Ct));
        Assert.Equal(0, await contents.CountRevisionsAsync(restored.Id, Ct));

        // —— 步骤：不支持修订的类型不记，按类型保留条数 ——
        var unrevised = (await contents.SaveAsync(new ContentDraft("note") { Title = "便签" }, Ct)).Content!;
        Assert.Empty(await contents.RevisionsAsync(unrevised.Id, cancellationToken: Ct));
        var ex = await Assert.ThrowsAsync<ContentException>(() => contents.AutosaveAsync(unrevised.ToDraft() with { Title = "x" }, Ct));
        Assert.Contains("不支持修订", ex.Message, StringComparison.Ordinal);

        var memo = (await contents.SaveAsync(new ContentDraft("memo") { Title = "m1" }, Ct)).Content!;
        for (var i = 2; i <= 5; i++)
        {
            memo = (await contents.SaveAsync(memo.ToDraft() with { Title = $"m{i}" }, Ct)).Content!;
        }

        Assert.Equal(["m5", "m4"], (await contents.RevisionsAsync(memo.Id, cancellationToken: Ct)).Select(static r => r.Title));
    }
}

public sealed class SlugHistoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task slug改动后旧地址301新内容占用旧slug后不再跳转()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        Content post;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            post = (await store.SaveAsync(new ContentDraft("post") { Title = "Hello World", Status = ContentStatus.Published }, Ct)).Content!;
            post = (await store.SaveAsync(post.ToDraft() with { Slug = "hi" }, Ct)).Content!;
            Assert.Equal("hi", post.Slug);
            Assert.Equal(post, await store.FindBySlugHistoryAsync(["post", "page"], "hello-world", Ct));
            Assert.Null(await store.FindBySlugHistoryAsync(["page"], "hello-world", Ct));
            Assert.Null(await store.FindBySlugHistoryAsync(["post"], "hi", Ct));
        }

        var moved = await site.SendAsync("/hello-world?x=1", Ct);
        Assert.Equal(301, moved.StatusCode);
        Assert.Equal("/hi?x=1", moved.Headers.Location.ToString());
        Assert.Equal(200, (await site.SendAsync("/hi", Ct)).StatusCode);
        Assert.Contains("completed:301", factory.Recorder.Events);

        // 再改一次：两个旧地址都跳到最新的
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            post = (await store.SaveAsync(post.ToDraft() with { Slug = "hey" }, Ct)).Content!;
        }

        Assert.Equal("/hey", (await site.SendAsync("/hello-world", Ct)).Headers.Location.ToString());
        Assert.Equal("/hey", (await site.SendAsync("/hi", Ct)).Headers.Location.ToString());

        // 新内容占用了旧 slug：旧地址归新内容，不再跳转；未发布的内容不跳转
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            _ = await store.SaveAsync(new ContentDraft("post") { Title = "新", Slug = "hello-world", Status = ContentStatus.Published }, Ct);
            _ = await store.SaveAsync(post.ToDraft() with { Status = ContentStatus.Draft }, Ct);
            Assert.Null(await store.FindBySlugHistoryAsync(["post"], "hello-world", Ct));
        }

        var reclaimed = await site.SendAsync("/hello-world", Ct);
        Assert.Equal(200, reclaimed.StatusCode);
        Assert.Contains("<h1>新</h1>", reclaimed.Body, StringComparison.Ordinal);
        Assert.Equal(404, (await site.SendAsync("/hi", Ct)).StatusCode);
    }
}

public sealed class TermArchiveTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 术语归档页渲染术语信息分页与404()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(TaxonomyPlugin), typeof(RecorderPlugin)], cancellationToken: Ct);
        await using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var tech = (await terms.SaveAsync(new TermDraft("category") { Name = "技术", Slug = "tech", Description = "技术文章" }, Ct)).Term!;
            var dotnet = (await terms.SaveAsync(new TermDraft("category") { Name = ".NET", Slug = "dotnet", ParentId = tech.Id }, Ct)).Term!;
            var red = (await terms.SaveAsync(new TermDraft("topic") { Name = "红", Slug = "red" }, Ct)).Term!;
            for (var i = 1; i <= 11; i++)
            {
                var result = await contents.SaveAsync(new ContentDraft("post")
                {
                    Title = $"T{i}",
                    Status = ContentStatus.Published,
                    Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [i % 2 == 0 ? dotnet.Id : tech.Id] },
                }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
            }

            _ = await contents.SaveAsync(new ContentDraft("post") { Title = "无类", Status = ContentStatus.Published }, Ct);
            _ = await contents.SaveAsync(new ContentDraft("note") { Title = "便签", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["topic"] = [red.Id] } }, Ct);
        }

        var archive = await site.SendAsync("/category/tech", Ct);
        Assert.Equal(200, archive.StatusCode);
        Assert.Contains("<title>技术 · NetPress</title>", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<body class=\"archive taxonomy-category term-tech\">", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<h1 class=\"page-title\">技术</h1>", archive.Body, StringComparison.Ordinal);
        Assert.Contains("<p class=\"term-description\">技术文章</p>", archive.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/t11\"", archive.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("无类", archive.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/category/tech/page/2\"", archive.Body, StringComparison.Ordinal);
        Assert.Contains("resolved:TermArchive:ok", factory.Recorder.Events);

        var second = await site.SendAsync("/category/tech/page/2", Ct);
        Assert.Equal(200, second.StatusCode);
        Assert.Contains("<body class=\"archive taxonomy-category term-tech paged\">", second.Body, StringComparison.Ordinal);
        Assert.Contains("href=\"/t1\"", second.Body, StringComparison.Ordinal);

        var child = await site.SendAsync("/category/dotnet", Ct);
        Assert.Equal(200, child.StatusCode);
        Assert.Contains("href=\"/t10\"", child.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/t11\"", child.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("/category/dotnet/page/2", child.Body, StringComparison.Ordinal);

        var topic = await site.SendAsync("/topic/red", Ct);
        Assert.Equal(200, topic.StatusCode);
        Assert.Contains("href=\"/notes/%E4%BE%BF%E7%AD%BE\"", topic.Body, StringComparison.Ordinal);

        Assert.Equal(404, (await site.SendAsync("/category/nope", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/category/dotnet/page/2", Ct)).StatusCode);
        Assert.Equal(404, (await site.SendAsync("/tag/x", Ct)).StatusCode);
        Assert.Contains("resolved:TermArchive:404", factory.Recorder.Events);
    }
}

file sealed class LegacyTermStore(ITermStore inner, bool reverseDuplicateNames = false) : ITermStore
{
    public int QueryCalls { get; private set; }

    public Task<TermSaveResult> SaveAsync(TermDraft draft, CancellationToken cancellationToken = default) => inner.SaveAsync(draft, cancellationToken);
    public Task<Term?> GetAsync(long id, CancellationToken cancellationToken = default) => inner.GetAsync(id, cancellationToken);
    public Task<Term?> FindAsync(string taxonomy, string slug, CancellationToken cancellationToken = default) => inner.FindAsync(taxonomy, slug, cancellationToken);
    public async Task<TermPage> QueryAsync(TermQuery query, CancellationToken cancellationToken = default)
    {
        QueryCalls++;
        var page = await inner.QueryAsync(query, cancellationToken);
        if (!reverseDuplicateNames || query.Order != TermOrder.Name)
        {
            return page;
        }

        // 模拟旧实现仅保证名称升序、同名项按 ID 倒序的差异边界。
        var reordered = page.Items.OrderBy(static t => t.Name, StringComparer.Ordinal).ThenByDescending(static t => t.Id).ToArray();
        return page with { Items = reordered };
    }
    public Task<IReadOnlyDictionary<long, int>> PublishedCountsAsync(string taxonomy, bool includeDescendants = false, CancellationToken cancellationToken = default) => inner.PublishedCountsAsync(taxonomy, includeDescendants, cancellationToken);
    public Task<IReadOnlyList<Term>> DescendantsAsync(long id, CancellationToken cancellationToken = default) => inner.DescendantsAsync(id, cancellationToken);
    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) => inner.DeleteAsync(id, cancellationToken);
    public Task<Term?> DefaultAsync(string taxonomy, CancellationToken cancellationToken = default) => inner.DefaultAsync(taxonomy, cancellationToken);
    public Task SetDefaultAsync(string taxonomy, long termId, CancellationToken cancellationToken = default) => inner.SetDefaultAsync(taxonomy, termId, cancellationToken);
    public Task<IReadOnlyDictionary<string, IReadOnlyList<Term>>> ForContentAsync(long contentId, CancellationToken cancellationToken = default) => inner.ForContentAsync(contentId, cancellationToken);
    public Task<IReadOnlyDictionary<long, IReadOnlyDictionary<string, IReadOnlyList<Term>>>> ForContentsAsync(IReadOnlyList<long> contentIds, CancellationToken cancellationToken = default) => inner.ForContentsAsync(contentIds, cancellationToken);
}

file sealed class TermSqlObserver : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private static readonly AsyncLocal<Action<string>?> Current = new();
    private readonly Action<string>? _previous;
    private readonly List<IDisposable> _subscriptions = [];

    public TermSqlObserver(Action<string> onCommand)
    {
        _previous = Current.Value;
        Current.Value = onCommand;
        _subscriptions.Add(System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(this));
    }

    public void OnNext(System.Diagnostics.DiagnosticListener value)
    {
        if (value.Name == Microsoft.EntityFrameworkCore.DbLoggerCategory.Name)
        {
            _subscriptions.Add(value.Subscribe(this));
        }
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Key == Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuting.Name
            && value.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data
            && Current.Value is { } callback)
        {
            callback(data.Command.CommandText);
        }
    }

    public void OnError(Exception error)
    {
    }

    public void OnCompleted()
    {
    }

    public void Dispose()
    {
        Current.Value = _previous;
        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
    }
}
