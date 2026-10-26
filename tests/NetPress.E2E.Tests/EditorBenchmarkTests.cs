using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 阶段 7 第 10 周的两条验收（38 §七），登录一次连着走。
/// 验收三：「200 个区块的长文输入延迟 p95 &lt; 50 ms」——第 1 周在验证页上量过（<see cref="EditorSpikeTests"/>），
/// 这里在真正的内容编辑页（<c>/admin/content/post/{id}</c>，编辑器由 npui 以 JS 应用页模块挂上）再量一遍：
/// 真编辑器页没有验证页的 <c>window.spike</c>，量法自己注入——起点取画布上的 <c>beforeinput</c>（捕获阶段，
/// 物理按键、输入法与 Playwright 的 <c>insertText</c> 都会触发），终点取画布 DOM 改完之后的下一帧，
/// 与验证页的「事务后 rAF」是同一条线。200 块断言，1000 块只记录；两组数字写到 <c>artifacts/editor-bench/latency.json</c>。
/// 旧内容往返：「旧内容（第 3 周编辑器与命令行建的）打开、保存后前台输出不变」——命令行建的正文就是
/// <c>BlockTree.FromText</c> 的纯段落树（API 只给 <c>text</c> 走同一条路），原样保存一次、再让编辑器真往返一次
/// （打一个空格再退掉，文档回原样但隐藏字段换成编辑器自己序列化的树），两次都比前台正文的 HTML。
/// </summary>
/// <param name="host">夹具。</param>
public sealed class EditorBenchmarkTests(HostFixture host) : E2EFlow(host)
{
    /// <summary>两组延迟数字写到哪（<c>artifacts/</c> 在 .gitignore 里）。</summary>
    private static readonly string BenchDirectory = Path.Combine(RepoPaths.Root, "artifacts", "editor-bench");

    /// <summary>连续空白。</summary>
    private static readonly Regex Whitespace = new(@"\s+");

    /// <summary>与验证页用同一段文字（一遍 38 字），打三遍 → 样本远超 60 个。</summary>
    private const string Typed = "验证输入延迟的中文文字，一段接一段地打进去，看每一次按键到画面更新要多久。";

    /// <summary>命令行 / 纯文本建的旧正文：空行隔开的三段，第二段带尖括号与 &amp; 符号（<c>FromText</c> 会 HTML 编码）。</summary>
    private const string LegacyText = "第一段。\n\n第二段，带一个 <b>尖括号</b> 与 & 符号。\n\n第三段。";

    /// <summary>
    /// 注入量法：在画布上装 <c>window.__npBench</c>（reset / stats）。
    /// 起点 <c>beforeinput</c> 走捕获阶段，早于编辑器自己的处理；终点用 MutationObserver 等画布 DOM 真的改完，
    /// 再在下一帧记时间差（= 按键到画面更新）。百分位取法与验证页一致。
    /// </summary>
    private const string BenchScript = """
        () => {
          const doc = document.querySelector('.npe-doc');
          if (!doc) return false;
          const samples = [];
          let pending = null;
          doc.addEventListener('beforeinput', () => { if (pending === null) pending = performance.now(); }, true);
          const observer = new MutationObserver(() => {
            if (pending === null) return;
            const started = pending;
            pending = null;
            requestAnimationFrame(() => samples.push(performance.now() - started));
          });
          observer.observe(doc, { childList: true, characterData: true, subtree: true });
          const percentile = (values, p) => {
            if (values.length === 0) return 0;
            const sorted = [...values].sort((a, b) => a - b);
            return sorted[Math.min(sorted.length - 1, Math.floor((sorted.length - 1) * p))];
          };
          const round = (value) => Math.round(value * 10) / 10;
          window.__npBench = {
            reset() { samples.length = 0; pending = null; },
            stats() {
              return {
                count: samples.length,
                p50: round(percentile(samples, 0.5)),
                p95: round(percentile(samples, 0.95)),
                max: round(Math.max(0, ...samples)),
              };
            },
          };
          return true;
        }
        """;

    /// <summary>用页面里的 ctx（<c>script[data-np-ctx]</c>）或防伪 meta 调 REST 建内容：cookie 登录 + 防伪头。</summary>
    private const string CreateScript = """
        async (payload) => {
          const script = document.querySelector('script[data-np-ctx]');
          const ctx = script ? JSON.parse(script.textContent) : null;
          const meta = document.querySelector("meta[name='np-csrf']");
          const apiBase = ctx?.apiBase ?? '/api/v1';
          const header = ctx?.csrf?.header ?? meta?.dataset.header ?? 'X-CSRF-Token';
          const token = ctx?.csrf?.token ?? meta?.content ?? '';
          const response = await fetch(apiBase + '/content/post', {
            method: 'POST',
            credentials: 'same-origin',
            headers: { 'Content-Type': 'application/json', 'Accept': 'application/json', [header]: token },
            body: payload,
          });
          const text = await response.text();
          if (!response.ok) throw new Error('POST /content/post ' + response.status + ' ' + text.slice(0, 400));
          const json = JSON.parse(text);
          return { id: json.id, url: json.url };
        }
        """;

    [Fact]
    public async Task 真编辑器二百个区块的输入延迟p95低于50毫秒_旧内容打开保存后前台不变()
    {
        Ready();
        await using var session = await SignInAsync();
        var page = session.Page;
        page.SetDefaultTimeout(Timeout);
        // 量完延迟后画布上还有没保存的字：换页时放行离开确认
        page.Dialog += static (_, dialog) => _ = dialog.AcceptAsync();

        // —— 步骤：真编辑器 200 个区块的输入延迟 p95 < 50 ms ——
        var text = Typed + Typed + Typed;

        var stats = await MeasureAsync(page, 200, text);
        Console.WriteLine($"[bench] 真编辑器 200 个区块：{stats}");
        Assert.True(stats.Count >= 60, $"样本太少：只有 {stats.Count.ToString(CultureInfo.InvariantCulture)} 个。");
        Assert.True(stats.P95 < 50, $"p95 = {stats.P95.ToString("F1", CultureInfo.InvariantCulture)} ms，验收三要求低于 50 ms。");

        // —— 步骤：参照：1000 个区块只记录不断言；两组数字写到 latency.json ——
        var huge = await MeasureAsync(page, 1000, text);
        Console.WriteLine($"[bench] 真编辑器 1000 个区块：{huge}");

        Directory.CreateDirectory(BenchDirectory);
        var file = Path.Combine(BenchDirectory, "latency.json");
        var json = $"{{\"blocks200\":{stats.ToJson()},\"blocks1000\":{huge.ToJson()}}}";
        await File.WriteAllTextAsync(file, json, TestContext.Current.CancellationToken);
        Console.WriteLine($"[bench] 写到 {file}：{json}");

        // —— 步骤：建一篇已发布的「旧内容」：只给 text，服务端走 BlockTree.FromText（命令行建的也是这一条路） ——
        var canvas = page.Locator(".npe-doc[contenteditable=true]");
        var paragraphs = page.Locator(".npe-doc > p");
        var created = await CreateAsync(page, Request($"旧内容往返 {Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..6]}", "published", LegacyText));
        var id = created.GetProperty("id").GetInt64();
        var url = created.GetProperty("url").GetString();
        Assert.False(string.IsNullOrEmpty(url), "新建的内容没有固定链接。");

        // —— 步骤：访客取一次前台正文 ——
        await using var guest = await VisitAsync();
        var before = await FrontHtmlAsync(guest.Page, url!);
        Console.WriteLine($"[bench] 前台正文（保存前，{before.Length.ToString(CultureInfo.InvariantCulture)} 字符）：{Collapse(before)}");

        // —— 步骤：管理员打开编辑页，什么都不改，点「保存」；前台再取一次：一字不差 ——
        await page.GotoAsync($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}");
        await ExpectVisibleAsync(canvas);
        await ExpectCountAsync(paragraphs, 3);
        var served = await page.Locator("#np-edit-body").InputValueAsync();
        AssertThreeParagraphs(served, "服务端写进隐藏字段的树");
        await SaveAsync(page);

        var after = await FrontHtmlAsync(guest.Page, url!);
        AssertSameHtml(before, after, "原样保存");

        // —— 步骤：再来一遍，这次让编辑器真往返：打一个空格再退掉——文档回到原样，
        //    但 onChange 已经把编辑器自己序列化的区块树写进隐藏字段，这一次保存存的是「编辑器出来的那棵树」 ——
        await ExpectVisibleAsync(canvas);
        await ExpectCountAsync(paragraphs, 3);
        await paragraphs.Last.ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.PressAsync("Space");
        await page.Keyboard.PressAsync("Backspace");
        await Assertions.Expect(page.Locator("#np-edit")).ToHaveAttributeAsync(
            "data-np-dirty", "", new LocatorAssertionsToHaveAttributeOptions { Timeout = Timeout });
        var roundTripped = await page.Locator("#np-edit-body").InputValueAsync();
        AssertThreeParagraphs(roundTripped, "编辑器序列化出来的树");
        Console.WriteLine(string.Equals(served, roundTripped, StringComparison.Ordinal)
            ? "[bench] 编辑器序列化出来的区块树与服务端写进来的一字不差。"
            : $"[bench] 编辑器序列化出来的区块树与服务端写进来的不同。\n服务端：{served}\n编辑器：{roundTripped}");
        await SaveAsync(page);

        var reSaved = await FrontHtmlAsync(guest.Page, url!);
        AssertSameHtml(before, reSaved, "编辑器往返后保存");
    }

    /// <summary>一组延迟样本的统计（毫秒）。</summary>
    /// <param name="Count">样本数。</param>
    /// <param name="P50">中位数。</param>
    /// <param name="P95">95 分位。</param>
    /// <param name="Max">最大值。</param>
    private sealed record Latency(int Count, double P50, double P95, double Max)
    {
        /// <summary>写成 <c>latency.json</c> 里的一个对象。</summary>
        /// <returns>JSON。</returns>
        public string ToJson() => string.Create(CultureInfo.InvariantCulture, $"{{\"count\":{Count},\"p50\":{P50},\"p95\":{P95},\"max\":{Max}}}");

        /// <inheritdoc />
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"n={Count} p50={P50:F1}ms p95={P95:F1}ms max={Max:F1}ms");
    }

    /// <summary>建一篇 <paramref name="blocks"/> 个区块的草稿、打开编辑页、注入量法、打一段字，回统计。</summary>
    private static async Task<Latency> MeasureAsync(IPage page, int blocks, string text)
    {
        var label = blocks.ToString(CultureInfo.InvariantCulture);
        var created = await CreateAsync(page, Request($"输入延迟 {label} 块", "draft", blocks));
        var id = created.GetProperty("id").GetInt64();

        // 换页前把表单的脏标记摘掉：不然 leave.ts 的 beforeunload 会拦住导航
        await LeaveAsync(page);
        await page.GotoAsync($"/admin/content/post/{id.ToString(CultureInfo.InvariantCulture)}");
        await ExpectVisibleAsync(page.Locator(".npe-doc[contenteditable=true]"));
        await page.WaitForFunctionAsync(
            $"() => (document.querySelector('.npe-doc')?.children.length ?? 0) >= {label}",
            null,
            new PageWaitForFunctionOptions { Timeout = Timeout });

        Assert.True(await page.EvaluateAsync<bool>(BenchScript), "画布上没装上量法。");

        // 打字位置：最后一个段落的末尾（与验证页的 focusEnd 一致）
        await page.Locator(".npe-doc > p").Last.ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.EvaluateAsync("() => window.__npBench.reset()");
        await page.Keyboard.TypeAsync(text, new KeyboardTypeOptions { Delay = 25 });
        // 最后一次按键的那一帧还没落下来：等一小会儿再读
        await page.WaitForTimeoutAsync(200);
        var stats = await page.EvaluateAsync<JsonElement>("() => window.__npBench.stats()");
        return new Latency(
            stats.GetProperty("count").GetInt32(),
            stats.GetProperty("p50").GetDouble(),
            stats.GetProperty("p95").GetDouble(),
            stats.GetProperty("max").GetDouble());
    }

    /// <summary>从当前页面调 <c>POST /api/v1/content/post</c>，回 <c>{ id, url }</c>。</summary>
    private static async Task<JsonElement> CreateAsync(IPage page, string payload) =>
        await page.EvaluateAsync<JsonElement>(CreateScript, payload);

    /// <summary>纯文本正文的请求体（<c>text</c> 与 <c>body</c> 不同时给，服务端以 <c>body</c> 为准）。</summary>
    private static string Request(string title, string status, string text) =>
        new JsonObject { ["title"] = title, ["status"] = status, ["text"] = text }.ToJsonString();

    /// <summary>区块树正文的请求体：大部分是 60 字左右的中文段落，每 10 个夹一个标题 / 列表 / 引用。</summary>
    private static string Request(string title, string status, int blocks)
    {
        var array = new JsonArray();
        for (var i = 0; i < blocks; i++)
        {
            array.Add(BlockAt(i));
        }

        return new JsonObject
        {
            ["title"] = title,
            ["status"] = status,
            ["body"] = new JsonObject { ["v"] = 1, ["blocks"] = array },
        }.ToJsonString();
    }

    /// <summary>第 <paramref name="index"/> 个区块。</summary>
    private static JsonObject BlockAt(int index)
    {
        var key = index.ToString(CultureInfo.InvariantCulture);
        return (index % 10) switch
        {
            0 => new JsonObject
            {
                ["id"] = "h" + key,
                ["type"] = "core/heading",
                ["attrs"] = new JsonObject { ["text"] = $"第 {((index / 10) + 1).ToString(CultureInfo.InvariantCulture)} 节", ["level"] = 2 },
            },
            4 => new JsonObject
            {
                ["id"] = "l" + key,
                ["type"] = "core/list",
                ["attrs"] = new JsonObject { ["ordered"] = false },
                ["children"] = new JsonArray
                {
                    new JsonObject { ["id"] = "l" + key + "a", ["type"] = "core/list-item", ["attrs"] = new JsonObject { ["text"] = "列表的第一点，写满一行看看列表项的开销。" } },
                    new JsonObject { ["id"] = "l" + key + "b", ["type"] = "core/list-item", ["attrs"] = new JsonObject { ["text"] = "列表的第二点，带一点<strong>加粗</strong>。" } },
                },
            },
            8 => new JsonObject
            {
                ["id"] = "q" + key,
                ["type"] = "core/quote",
                ["attrs"] = new JsonObject { ["text"] = "引用一句话，看看引用区块在长文里渲染得快不快。", ["citation"] = "出处" },
            },
            _ => new JsonObject
            {
                ["id"] = "p" + key,
                ["type"] = "core/paragraph",
                ["attrs"] = new JsonObject
                {
                    ["text"] = $"第 {key} 段。这是一段用来量输入延迟的中文正文，长度和普通文章里的段落差不多，句子里还有<em>行内格式</em>与<a href=\"/x\">链接</a>，让编辑器真的要解析富文本。",
                },
            },
        };
    }

    /// <summary>打开前台页面，取正文容器（Aurora 的 <c>article.entry</c>；没有 <c>article</c> 就用 <c>main</c>）的 HTML。</summary>
    private static async Task<string> FrontHtmlAsync(IPage page, string url)
    {
        await page.GotoAsync(url);
        var article = page.Locator("article").First;
        var container = await page.Locator("article").CountAsync() > 0 ? article : page.Locator("main").First;
        await ExpectVisibleAsync(container);
        return await container.InnerHTMLAsync();
    }

    /// <summary>比两次前台 HTML（连续空白压成一个空格再比）；不同就把第一处差异原样写进失败信息。</summary>
    private static void AssertSameHtml(string before, string after, string what)
    {
        var a = Collapse(before);
        var b = Collapse(after);
        if (string.Equals(a, b, StringComparison.Ordinal))
        {
            return;
        }

        var at = 0;
        while (at < a.Length && at < b.Length && a[at] == b[at])
        {
            at++;
        }

        var from = Math.Max(0, at - 60);
        Assert.Fail($"""
            {what}后前台输出变了（第 {at.ToString(CultureInfo.InvariantCulture)} 个字符起不同）。
            保存前：…{a[from..Math.Min(a.Length, at + 120)]}…
            保存后：…{b[from..Math.Min(b.Length, at + 120)]}…
            保存前全文：{a}
            保存后全文：{b}
            """);
    }

    /// <summary>隐藏字段里的区块树：三个段落，类型都是 <c>core/paragraph</c>。</summary>
    private static void AssertThreeParagraphs(string bodyJson, string what)
    {
        using var document = JsonDocument.Parse(bodyJson);
        var blocks = document.RootElement.GetProperty("blocks");
        Assert.Equal(3, blocks.GetArrayLength());
        Assert.All(blocks.EnumerateArray(), block => Assert.Equal("core/paragraph", block.GetProperty("type").GetString()));
        Assert.Contains("第一段。", blocks[0].GetProperty("attrs").GetProperty("text").GetString() ?? "", StringComparison.Ordinal);
        Console.WriteLine($"[bench] {what}：{bodyJson}");
    }

    /// <summary>点「保存」并等保存成功的吐司。</summary>
    private static async Task SaveAsync(IPage page)
    {
        await page.ClickAsync("button[name=action][value=save]");
        await Assertions.Expect(page.Locator(".np-toast")).ToContainTextAsync(
            "已保存", new LocatorAssertionsToContainTextOptions { Timeout = Timeout });
    }

    /// <summary>摘掉编辑表单的脏标记：换页时不要弹离开确认。</summary>
    private static async Task LeaveAsync(IPage page) =>
        await page.EvaluateAsync("() => { document.querySelector('form[data-np-editor]')?.removeAttribute('data-np-dirty'); }");

    /// <summary>连续空白压成一个空格。</summary>
    private static string Collapse(string html) => Whitespace.Replace(html, " ").Trim();

    private static Task ExpectVisibleAsync(ILocator locator) =>
        Assertions.Expect(locator).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

    private static Task ExpectCountAsync(ILocator locator, int count) =>
        Assertions.Expect(locator).ToHaveCountAsync(count, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
}
