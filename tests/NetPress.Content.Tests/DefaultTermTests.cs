using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Modules.Posts;
using NetPress.Settings;

namespace NetPress.Contents.Tests;

/// <summary>声明了默认术语的分类法（「影集」挂在相册上，默认「未归档」）。</summary>
public sealed class AlbumPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        shell.ContentTypes.Add("photo", t => t.Label("相片").Public("/photos/{slug}"));
        shell.Taxonomies.Add("album", t => t.Label("影集").Hierarchical().For("photo").DefaultTerm("unfiled", "未归档", new Dictionary<string, string> { ["en"] = "Unfiled" }));
    }
}

/// <summary>默认术语（同 WordPress 的「未分类」与 register_taxonomy 的 default_term）：装好就有、保存时补上、不能删、删别的时改挂、可以换、按站点语言起名。</summary>
public sealed class DefaultTermTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void 默认术语的名称按站点语言取()
    {
        var declared = new TaxonomyDefaultTerm("uncategorized", "未分类")
        {
            Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = "Uncategorized", ["en-GB"] = "Uncategorised", ["zh-TW"] = "未分類" },
        };
        Assert.Equal("未分类", declared.NameFor("zh-CN"));
        Assert.Equal("未分類", declared.NameFor("zh-TW"));
        Assert.Equal("Uncategorized", declared.NameFor("en-US"));
        Assert.Equal("Uncategorised", declared.NameFor("en-GB"));
        Assert.Equal("未分类", declared.NameFor("ja-JP"));
        Assert.Equal("未分类", declared.NameFor(null));

        Assert.Throws<ArgumentException>(() => new TaxonomyBuilder(new TaxonomyDefinition { Name = "x" }).DefaultTerm("Bad Slug", "名字"));
        var built = new TaxonomyBuilder(new TaxonomyDefinition { Name = "x" }).ItemLabel("分类").DefaultTerm("uncategorized", "未分类").Definition;
        Assert.Equal("分类", built.ItemLabel);
        Assert.Equal(new TaxonomyDefaultTerm("uncategorized", "未分类"), built.DefaultTerm);
    }

    [Fact]
    public async Task 站点装好就有未分类并记进设置()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();

        // Shell 启动时已经建好：分类目录里第一条就是它（同 WordPress 装好后 term_id 1 的「未分类」）
        var all = await terms.QueryAsync(TermQuery.For("category"), Ct);
        var fallback = Assert.Single(all.Items);
        Assert.Equal("未分类", fallback.Name);
        Assert.Equal(PostsPlugin.UncategorizedSlug, fallback.Slug);
        Assert.Equal(fallback, await terms.DefaultAsync("category", Ct));

        // 选的是哪一条记在设置里（分类法 → 术语 ID）
        var stored = await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(TermStore.DefaultTermsKey, Ct);
        Assert.Equal(fallback.Id, stored!.Value.GetProperty("category").GetInt64());

        // 幂等；没声明默认术语的分类法（标签）为 null
        Assert.Equal(fallback.Id, (await terms.DefaultAsync("category", Ct))!.Id);
        Assert.Single((await terms.QueryAsync(TermQuery.For("category"), Ct)).Items);
        Assert.Null(await terms.DefaultAsync("tag", Ct));
        Assert.Null(await terms.DefaultAsync("nope", Ct));
    }

    [Fact]
    public async Task 这个版本之前的站点没有默认术语时按需补上并沿用同slug的那条()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        long existing;
        await using (var scope = site.CreateScope())
        {
            // 模拟老站点：没有设置、没有默认分类，只有一条用户自己建的 slug 正好是 uncategorized 的分类
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await db.Settings.Where(s => s.Key == TermStore.DefaultTermsKey).ExecuteDeleteAsync(Ct);
            await db.Terms.Where(t => t.Taxonomy == "category").ExecuteDeleteAsync(Ct);
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            existing = (await terms.SaveAsync(new TermDraft("category") { Name = "杂谈", Slug = PostsPlugin.UncategorizedSlug }, Ct)).Term!.Id;
        }

        await using (var scope = site.CreateScope())
        {
            var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var fallback = await terms.DefaultAsync("category", Ct);
            Assert.Equal(existing, fallback!.Id);
            Assert.Equal("杂谈", fallback.Name);
            Assert.Single((await terms.QueryAsync(TermQuery.For("category"), Ct)).Items);
        }

        await using (var scope = site.CreateScope())
        {
            // 一条都没有：按站点语言的名字建
            var db = scope.ServiceProvider.GetRequiredService<NetPressDbContext>();
            await db.Settings.Where(s => s.Key == TermStore.DefaultTermsKey).ExecuteDeleteAsync(Ct);
            await db.Terms.Where(t => t.Taxonomy == "category").ExecuteDeleteAsync(Ct);
            await db.Sites.ExecuteUpdateAsync(s => s.SetProperty(x => x.Locale, "en-US"), Ct);
            var created = await scope.ServiceProvider.GetRequiredService<ITermStore>().DefaultAsync("category", Ct);
            Assert.Equal("Uncategorized", created!.Name);
            Assert.Equal(PostsPlugin.UncategorizedSlug, created.Slug);
        }
    }

    [Fact]
    public async Task 文章没选分类时保存进默认分类页面不受影响()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var fallback = (await terms.DefaultAsync("category", Ct))!;
        var travel = (await terms.SaveAsync(new TermDraft("category") { Name = "旅行", Slug = "travel" }, Ct)).Term!;

        // 一个分类都没选（草稿也一样，同 WordPress 只有 auto-draft 例外）
        var draft = (await contents.SaveAsync(new ContentDraft("post") { Title = "草稿" }, Ct)).Content!;
        Assert.Equal([fallback.Id], draft.Terms["category"]);
        Assert.False(draft.Terms.ContainsKey("tag"));

        // 选了别的就不补；全取消又回到默认分类
        var published = (await contents.SaveAsync(draft.ToDraft() with { Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [travel.Id] } }, Ct)).Content!;
        Assert.Equal([travel.Id], published.Terms["category"]);
        Assert.Equal(0, (await terms.GetAsync(fallback.Id, Ct))!.Count);
        var cleared = (await contents.SaveAsync(published.ToDraft() with { Terms = new Dictionary<string, IReadOnlyList<long>>() }, Ct)).Content!;
        Assert.Equal([fallback.Id], cleared.Terms["category"]);
        Assert.Equal(1, (await terms.GetAsync(fallback.Id, Ct))!.Count);
        Assert.Equal(0, (await terms.GetAsync(travel.Id, Ct))!.Count);

        // 页面没挂分类目录：不补
        var page = (await contents.SaveAsync(new ContentDraft("page") { Title = "关于" }, Ct)).Content!;
        Assert.Empty(page.Terms);
    }

    [Fact]
    public async Task 默认分类不能删删别的分类时只挂着它的文章改挂默认分类()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var fallback = (await terms.DefaultAsync("category", Ct))!;
        var travel = (await terms.SaveAsync(new TermDraft("category") { Name = "旅行", Slug = "travel" }, Ct)).Term!;
        var food = (await terms.SaveAsync(new TermDraft("category") { Name = "美食", Slug = "food" }, Ct)).Term!;
        var tag = (await terms.SaveAsync(new TermDraft("tag") { Name = "露营", Slug = "camp" }, Ct)).Term!;

        var onlyTravel = (await contents.SaveAsync(new ContentDraft("post") { Title = "只在旅行", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [travel.Id], ["tag"] = [tag.Id] } }, Ct)).Content!;
        var both = (await contents.SaveAsync(new ContentDraft("post") { Title = "旅行与美食", Status = ContentStatus.Published, Terms = new Dictionary<string, IReadOnlyList<long>> { ["category"] = [travel.Id, food.Id] } }, Ct)).Content!;

        var refused = await Assert.ThrowsAsync<ContentException>(() => terms.DeleteAsync(fallback.Id, Ct));
        Assert.Contains("默认分类", refused.Message, StringComparison.Ordinal);
        Assert.NotNull(await terms.GetAsync(fallback.Id, Ct));

        Assert.True(await terms.DeleteAsync(travel.Id, Ct));
        var reloaded = (await contents.GetAsync(onlyTravel.Id, Ct))!;
        Assert.Equal([fallback.Id], reloaded.Terms["category"]);
        Assert.Equal([tag.Id], reloaded.Terms["tag"]);
        Assert.Equal([food.Id], (await contents.GetAsync(both.Id, Ct))!.Terms["category"]);
        Assert.Equal(1, (await terms.GetAsync(fallback.Id, Ct))!.Count);

        // 标签没有默认术语：删了就是解除关联
        Assert.True(await terms.DeleteAsync(tag.Id, Ct));
        Assert.False((await contents.GetAsync(onlyTravel.Id, Ct))!.Terms.ContainsKey("tag"));
    }

    [Fact]
    public async Task 换默认分类后原来那条可以删插件的分类法同样有默认术语()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(AlbumPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
        var original = (await terms.DefaultAsync("category", Ct))!;
        var news = (await terms.SaveAsync(new TermDraft("category") { Name = "新闻", Slug = "news" }, Ct)).Term!;
        var tag = (await terms.SaveAsync(new TermDraft("tag") { Name = "露营", Slug = "camp" }, Ct)).Term!;

        await terms.SetDefaultAsync("category", news.Id, Ct);
        Assert.Equal(news.Id, (await terms.DefaultAsync("category", Ct))!.Id);
        Assert.Equal([news.Id], (await contents.SaveAsync(new ContentDraft("post") { Title = "新的" }, Ct)).Content!.Terms["category"]);
        Assert.True(await terms.DeleteAsync(original.Id, Ct));
        Assert.Equal(news.Id, (await terms.DefaultAsync("category", Ct))!.Id);

        // 换成别的分类法的术语、不存在的术语、没有默认术语的分类法：都不行
        await Assert.ThrowsAsync<ContentException>(() => terms.SetDefaultAsync("category", tag.Id, Ct));
        await Assert.ThrowsAsync<ContentException>(() => terms.SetDefaultAsync("category", 9999, Ct));
        await Assert.ThrowsAsync<ContentException>(() => terms.SetDefaultAsync("tag", tag.Id, Ct));

        // 插件声明的默认术语：启动时建好，挂它的内容类型保存时补上
        var unfiled = (await terms.DefaultAsync("album", Ct))!;
        Assert.Equal("未归档", unfiled.Name);
        Assert.Equal("unfiled", unfiled.Slug);
        Assert.Equal([unfiled.Id], (await contents.SaveAsync(new ContentDraft("photo") { Title = "日落" }, Ct)).Content!.Terms["album"]);

        var stored = await scope.ServiceProvider.GetRequiredService<ISettingStore>().GetAsync(TermStore.DefaultTermsKey, Ct);
        Assert.Equal(JsonValueKind.Object, stored!.Value.ValueKind);
        Assert.Equal(news.Id, stored.Value.GetProperty("category").GetInt64());
        Assert.Equal(unfiled.Id, stored.Value.GetProperty("album").GetInt64());
    }

    [Fact]
    public async Task 术语按描述别名总数正倒序()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var terms = scope.ServiceProvider.GetRequiredService<ITermStore>();
        await terms.SaveAsync(new TermDraft("tag") { Name = "乙", Slug = "b", Description = "z" }, Ct);
        await terms.SaveAsync(new TermDraft("tag") { Name = "甲", Slug = "c", Description = "a" }, Ct);
        await terms.SaveAsync(new TermDraft("tag") { Name = "丙", Slug = "a" }, Ct);

        async Task<string[]> SlugsAsync(TermOrder order) => [.. (await terms.QueryAsync(TermQuery.For("tag") with { Order = order }, Ct)).Items.Select(static t => t.Slug)];
        Assert.Equal(["a", "b", "c"], await SlugsAsync(TermOrder.Slug));
        Assert.Equal(["c", "b", "a"], await SlugsAsync(TermOrder.SlugDescending));
        Assert.Equal(["a", "c", "b"], await SlugsAsync(TermOrder.Description));
        Assert.Equal(["b", "c", "a"], await SlugsAsync(TermOrder.DescriptionDescending));
        Assert.Equal((await SlugsAsync(TermOrder.Name)).Reverse(), await SlugsAsync(TermOrder.NameDescending));
        Assert.Equal(3, (await SlugsAsync(TermOrder.Count)).Length);
    }
}
