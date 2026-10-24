using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Modules.Posts;
using NetPress.Users;

namespace NetPress.Admin.Tests;

/// <summary>阶段 6 验收（30）：1 万条内容下内容列表页的 p95 &lt; 200 ms（SQLite、内存管线、静态渲染）。默认跳过：设 <c>NETPRESS_BENCHMARK=1</c> 才跑，插数据要十几秒。</summary>
public sealed class ListBenchmarkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 一万条内容下列表页p95低于200毫秒()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK") == "1", "设 NETPRESS_BENCHMARK=1 才跑：插 1 万条内容要十几秒");
        await using var site = await AdminSite.CreateAsync([typeof(PostsPlugin)], Ct);
        var author = site.Author.GetUserId()!.Value;
        await using (var scope = site.Site.CreateScope())
        {
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var insert = Stopwatch.StartNew();
            for (var i = 0; i < 10_000; i++)
            {
                var status = (i % 10) switch { 0 => ContentStatus.Draft, 1 => ContentStatus.Pending, _ => ContentStatus.Published };
                var result = await contents.SaveAsync(new ContentDraft("post") { Title = $"基准文章 {i}", Status = status, AuthorId = author, Slug = $"bench-{i}" }, Ct);
                Assert.False(result.Vetoed, string.Join("；", result.Messages));
            }

            TestContext.Current.TestOutputHelper?.WriteLine($"插入 10000 条：{insert.ElapsedMilliseconds} ms");
        }

        // 预热一次，再量 60 次：列表首页、带搜索、按标题排序、第 50 页
        _ = await site.GetAsync("/admin/content/post", site.Admin, Ct);
        var paths = new[] { "/admin/content/post", "/admin/content/post?q=基准文章 99", "/admin/content/post?order=title", "/admin/content/post?page=50", "/admin/content/post?status=draft" };
        var samples = new List<double>();
        for (var round = 0; round < 12; round++)
        {
            foreach (var path in paths)
            {
                var watch = Stopwatch.StartNew();
                var response = await site.GetAsync(path, site.Admin, Ct);
                watch.Stop();
                Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
                samples.Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        samples.Sort();
        var p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        var median = samples[samples.Count / 2];
        TestContext.Current.TestOutputHelper?.WriteLine($"列表页 {samples.Count} 次：中位 {median:F1} ms，p95 {p95:F1} ms，最大 {samples[^1]:F1} ms");
        Assert.True(p95 < 200, $"p95 = {p95:F1} ms，超过 200 ms");
    }
}
