using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;

namespace NetPress.Contents.Tests;

/// <summary>登记一个带缓存声明的区块：渲染器记自己被调用了几次，用来算区块缓存的命中率。</summary>
public sealed class CountingBlockPlugin : Plugin
{
    /// <summary>区块名。</summary>
    public const string Block = "acme/counter";

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Blocks.Add(Block, b => b
            .Title("计数卡片")
            .Attribute(BlockAttributeDefinition.RichText("text", "文字"))
            .Content(BlockContent.Inline("text"))
            .Cache(new BlockCache { Vary = ["attrs"] })
            .RenderWith<CountingBlockRenderer>());
    }
}

/// <summary>计数卡片的属性。</summary>
/// <param name="Text">文字。</param>
public sealed record CounterAttrs(string? Text);

/// <summary>每次真渲染（没命中缓存）加一。</summary>
public sealed class CountingBlockRenderer : BlockRenderer<CounterAttrs>
{
    private static int _calls;

    /// <summary>真渲染的次数。</summary>
    public static int Calls => Volatile.Read(ref _calls);

    /// <summary>归零。</summary>
    public static void Reset() => Interlocked.Exchange(ref _calls, 0);

    /// <inheritdoc />
    public override ValueTask<Html> RenderAsync(BlockRenderContext<CounterAttrs> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Interlocked.Increment(ref _calls);
        return ValueTask.FromResult(new Html($"<div{context.Wrapper("np-counter")}>{context.TypedAttrs?.Text}</div>\n"));
    }
}

/// <summary>
/// 区块渲染的基准（38 第 3 周的验收项）：200 个区块的混合树渲染 10 000 次，看每次渲染的耗时与区块缓存的命中率。
/// 默认跳过：设环境变量 <c>NETPRESS_BENCHMARK=1</c> 才跑。数字记在 32 进度文档里。
/// </summary>
public sealed class BlocksBenchmarkTests(ITestOutputHelper output)
{
    private const int Blocks = 200;
    private const int Iterations = 10_000;

    /// <summary>每轮里带缓存声明的区块个数（10 个一组的样式里 1 个，共 20 组）。</summary>
    private const int CachedPerRender = Blocks / 10;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 两百个区块的树渲染一万次()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("NETPRESS_BENCHMARK") == "1", "设 NETPRESS_BENCHMARK=1 才跑：渲染 200 万个区块要十几秒");
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(CountingBlockPlugin)], cancellationToken: Ct);
        var renderer = site.Shell.Services.GetRequiredService<IBlockRenderer>();
        var tree = BuildTree();
        Assert.Equal(Blocks, tree.Flatten().Count());

        CountingBlockRenderer.Reset();
        _ = await renderer.RenderAsync(tree, cancellationToken: Ct);   // 预热（JIT、属性反序列化缓存、区块缓存的第一次装填）
        var warmupCalls = CountingBlockRenderer.Calls;
        Assert.Equal(CachedPerRender, warmupCalls);

        var samples = new double[Iterations];
        var total = Stopwatch.StartNew();
        for (var i = 0; i < Iterations; i++)
        {
            var watch = Stopwatch.StartNew();
            _ = await renderer.RenderAsync(tree, cancellationToken: Ct);
            samples[i] = watch.Elapsed.TotalMicroseconds;
        }

        total.Stop();
        var hits = ((double)(Iterations * CachedPerRender) - (CountingBlockRenderer.Calls - warmupCalls)) / (Iterations * CachedPerRender);
        Array.Sort(samples);
        var median = samples[samples.Length / 2];
        var p95 = samples[(int)Math.Ceiling(samples.Length * 0.95) - 1];
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{Blocks} 个区块 × {Iterations} 次：合计 {total.Elapsed.TotalMilliseconds:F0} ms，每次中位 {median:F0} µs、p95 {p95:F0} µs、每区块 {median / Blocks:F2} µs"));
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"带缓存声明的区块：渲染 {Iterations * CachedPerRender} 次，真渲染 {CountingBlockRenderer.Calls - warmupCalls} 次，命中率 {hits * 100:F3}%"));

        // 缓存按属性变化，20 个键预热时就装满了，之后一次都不再真渲染
        Assert.Equal(warmupCalls, CountingBlockRenderer.Calls);

        // 实测（Release，本机）：中位 380–560 µs、每区块约 2 µs，p95 1.5–2.0 ms——p95 的尾巴全是 GC，
        // 所以门槛按中位数定（1 ms），p95 只留一个防回归的宽松上限（4 ms），不然这条基准会偶发失败
        Assert.True(median < 1000, string.Create(CultureInfo.InvariantCulture, $"每次渲染的中位 {median:F0} µs 超过 1 ms"));
        Assert.True(p95 < 4000, string.Create(CultureInfo.InvariantCulture, $"每次渲染的 p95 {p95:F0} µs 超过 4 ms"));
    }

    /// <summary>10 个区块一组（段落、标题、列表 + 两项、引用、代码、分隔线、嵌入、带缓存的卡片）× 20 组。</summary>
    private static BlockTree BuildTree()
    {
        var json = new StringBuilder(16 * 1024);
        json.Append("""{ "v": 1, "blocks": [""");
        for (var i = 0; i < Blocks / 10; i++)
        {
            var n = i.ToString(CultureInfo.InvariantCulture);
            json.Append(i == 0 ? "" : ",").Append(string.Create(CultureInfo.InvariantCulture, $$"""
                { "type": "core/paragraph", "attrs": { "text": "第 {{n}} 段 <em>强调</em>", "align": "center" } },
                { "type": "core/heading", "attrs": { "text": "标题 {{n}}", "level": 2, "anchor": "h{{n}}" } },
                {
                  "type": "core/list",
                  "attrs": { "ordered": true },
                  "children": [
                    { "type": "core/list-item", "attrs": { "text": "甲 {{n}}" } },
                    { "type": "core/list-item", "attrs": { "text": "乙 {{n}}" } }
                  ]
                },
                { "type": "core/quote", "attrs": { "text": "引文 {{n}}", "citation": "出处 {{n}}", "align": "wide" } },
                { "type": "core/code", "attrs": { "text": "var x = {{n}};", "language": "cs" } },
                { "type": "core/separator" },
                { "type": "core/embed", "attrs": { "url": "https://youtu.be/dQw4w9WgXc{{(char)('A' + (i % 26))}}" } },
                { "type": "acme/counter", "attrs": { "text": "卡片 {{n}}" } }
                """));
        }

        return BlockTree.Parse(json.Append("] }").ToString());
    }
}
