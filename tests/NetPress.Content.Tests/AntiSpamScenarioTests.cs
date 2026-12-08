using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Caching;
using NetPress.Comments;
using NetPress.Jobs;
using NetPress.Kernel.Shells;
using NetPress.Modules.Comments;
using NetPress.Modules.Posts;
using NetPress.Plugins.AntiSpam;
using NetPress.Plugins.AntiSpam.Data;
using NetPress.Plugins.AntiSpam.Engine;
using NetPress.Plugins.TurboCache;
using NetPress.Testing;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>
/// <c>netpress.antispam</c> 综合验收场景：
/// 覆盖双语 ~80 条正常/垃圾/对抗样本校准、五维封顶与双独立证据门槛、指数衰减人工信誉、
/// 前置准入、四模式、Akismet v1.1 完整协议、双入口静默丢弃、30 秒防撤销反馈、游标扫描、叶节点安全清理与 TurboCache 零击穿。
/// </summary>
public sealed class AntiSpamScenarioTests
{
    private const string ApiPrefix = "/api/netpress.antispam/v1";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 本地五维封顶评分引擎_双语正常样本零误杀与垃圾对抗高检出()
    {
        var clock = new AdjustableClock(new DateTimeOffset(2026, 11, 28, 8, 0, 0, TimeSpan.Zero));
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(CommentsPlugin), typeof(AntiSpamPlugin)],
            null, null, null, true, Ct,
            hostServices: services => services.AddSingleton<TimeProvider>(clock));

        var settings = new AntiSpamSettings();
        var baseNow = clock.GetUtcNow();

        // 40 条中英文真实正常评论样本（含多链接资料分享、短链、代码块含 <script>/[url]、家庭 Emoji ZWJ、客服咨询、外文无链评论等）
        (string Name, string Email, string? Url, string Body, string Ip, string Ua, long? UserId, bool ApprovedHist)[] legitimateSamples =
        [
            ("林明", "lin@qq.com", null, "写得很清楚，按照步骤配置完一次就跑通了，感谢分享！", "203.0.113.10", "Mozilla/5.0", null, false),
            ("资料分享", "share@163.com", null, "见这两份资料：https://docs.microsoft.com/dotnet 和 https://bit.ly/3dotnet-guide", "203.0.113.11", "Mozilla/5.0", null, false),
            ("参考汇总", "ref@gmail.com", null, "推荐参考：https://github.com/dotnet/runtime https://learn.microsoft.com/aspnet https://developer.mozilla.org https://nuget.org https://stackoverflow.com", "203.0.113.12", "Mozilla/5.0", null, false),
            ("前端同学", "dev@example.org", null, "遇到 XSS 问题时别直接插 <code>&lt;script&gt;alert(1)&lt;/script&gt;</code>，要做好转义。", "203.0.113.13", "Mozilla/5.0", null, false),
            ("教程笔记", "note@example.org", null, "老论坛 BBCode 写法是 <code>[url=https://example.org]示例[/url]</code>，Markdown 里直接用方括号。", "203.0.113.14", "Mozilla/5.0", null, false),
            ("Emoji读者", "emoji@icloud.com", null, "太棒了👨‍👩‍👧‍👦周末正好带着全家一起试一下这个方案！", "203.0.113.15", "Mozilla/5.0", null, false),
            ("技术排查", "ops@company.cn", null, "日志里报错 HTTP_502_BAD_GATEWAY 和 ERR_CONNECTION_REFUSED，排查发现是上游超时。", "203.0.113.16", "Mozilla/5.0", null, false),
            ("普通短评", "short@qq.com", null, "赞！", "203.0.113.17", "Mozilla/5.0", null, false),
            ("致谢", "thx@126.com", null, "谢谢博主", "203.0.113.18", "Mozilla/5.0", null, false),
            ("老读者", "reader@example.com", "https://blog.example.com", "这篇文章里的性能基准很有参考价值，我在自己项目里也做了对比测试，吞吐提升了约 30%。", "203.0.113.19", "Mozilla/5.0", 42, true),
            ("EnglishReader", "alice@gmail.com", null, "Great write-up! The benchmark breakdown between SQLite and PostgreSQL really helped our team.", "198.51.100.1", "Mozilla/5.0", null, false),
            ("BobDev", "bob@outlook.com", "https://github.com/bobdev", "Here is the upstream issue for anyone hitting the same bug: https://github.com/dotnet/aspnetcore/issues/12345", "198.51.100.2", "Mozilla/5.0", null, false),
            ("SupportQuestion", "carol@company.com", null, "Hi, we have an offer from our IT team to sponsor docs translation. Could you let us know how to contact the maintainers?", "198.51.100.3", "Mozilla/5.0", null, false),
            ("SecurityTalk", "sec@example.net", null, "We used to get spam advertising casino bonus and viagra links until we added moderation rules.", "198.51.100.4", "Mozilla/5.0", 12, true),
            ("单外链分享", "u1@qq.com", null, "补一个官方文档链接：https://learn.microsoft.com/en-us/ef/core/", "203.0.113.20", "Mozilla/5.0", null, false),
            ("双站内链", "u2@qq.com", null, "结合站内另外两篇教程 https://example.test/post-a 和 https://example.test/post-b 一起看更清楚。", "203.0.113.21", "Mozilla/5.0", null, false),
            ("代码片段", "u3@163.com", null, "<pre><code>var style = \"display:none\"; // toggle menu visibility</code></pre> 这样写就行。", "203.0.113.22", "Mozilla/5.0", null, false),
            ("求教问题", "u4@foxmail.com", null, "请问在 Docker 容器里部署 MySQL 8.4 的时候，时区表需要手动导入吗？", "203.0.113.23", "Mozilla/5.0", null, false),
            ("开源反馈", "u5@gmail.com", null, "刚刚在 Mac arm64 上编译了一遍，Release 模式 0 警告，速度非常快。", "203.0.113.24", "Mozilla/5.0", null, false),
            ("个人主页", "u6@outlook.com", "https://zhangsan.dev/about", "路过打卡，主题排版很清爽，收藏了。", "203.0.113.25", "Mozilla/5.0", null, false),
            ("数字讨论", "u7@qq.com", null, "第 20261128 号提交修复了媒体库缩略图被裁剪成正方形的问题，实测 16:9 横图正常了。", "203.0.113.26", "Mozilla/5.0", null, false),
            ("招聘讨论", "u8@company.org", null, "我们团队最近也在招 .NET 后端工程师，做内容管理系统方向，看到这篇文章很有共鸣。", "203.0.113.27", "Mozilla/5.0", null, false),
            ("短英文", "u9@gmail.com", null, "Thanks for sharing!", "198.51.100.5", "Mozilla/5.0", null, false),
            ("José María", "jose@example.es", null, "Muy buen artículo, gracias por compartir los detalles técnicos.", "198.51.100.6", "Mozilla/5.0", null, false),
            ("日文读者", "kenji@yahoo.co.jp", null, "とても分かりやすい解説でした。ありがとうございます！", "198.51.100.7", "Mozilla/5.0", null, false),
            ("孤立手机示例", "u10@163.com", null, "正则测试样例 13800138000 用于验证掩码格式是否正常。", "203.0.113.28", "Mozilla/5.0", null, false),
            ("GitHub短链", "u11@gmail.com", null, "See https://git.io/sample or https://github.com/org/repo for details.", "198.51.100.8", "Mozilla/5.0", null, false),
            ("架构讨论", "u12@qq.com", null, "把页面缓存策略和 Redis 连接驱动解耦是非常明智的设计，单机不用多维护一个中间件。", "203.0.113.29", "Mozilla/5.0", null, false),
            ("短句带站内链", "u13@126.com", null, "参考 https://example.test/docs", "203.0.113.30", "Mozilla/5.0", null, false),
            ("普通英文问询", "u14@proton.me", null, "Does this plugin work with PostgreSQL 16 as well as MySQL 8.4? Looking forward to trying it out.", "198.51.100.9", "Mozilla/5.0", null, false),
            ("详细复盘", "u15@qq.com", null, "我们在线上遇到过同样的问题：反向代理后面如果没配置 ForwardedHeaders，拿到的都是内网网关 IP，后来加上可信代理就准确了。", "203.0.113.31", "Mozilla/5.0", null, false),
            ("短英文带单链", "u16@gmail.com", null, "Docs link: https://learn.microsoft.com/aspnet/core", "198.51.100.10", "Mozilla/5.0", null, false),
            ("社区互动", "u17@163.com", null, "请问下一篇什么时候更新？特别期待看看后台权限设计。", "203.0.113.32", "Mozilla/5.0", null, false),
            ("性能建议", "u18@qq.com", null, "建议把高频查询的索引列顺序核对一下，复合索引把等值条件放前面范围放后面。", "203.0.113.33", "Mozilla/5.0", null, false),
            ("产品建议", "u19@foxmail.com", null, "测试沙盒这个功能太实用了，调阈值之前可以先演练几条看看分数拆解。", "203.0.113.34", "Mozilla/5.0", null, false),
            ("Markdown讨论", "u20@gmail.com", null, "Classic Editor 的特色图片改成输入框加确定按钮后顺手多了，不会边打字边发请求。", "203.0.113.35", "Mozilla/5.0", null, false),
            ("认证老用户双链", "u21@example.com", "https://myblog.example.com", "对比了 https://example.org/a 和 https://example.net/b 的方案，觉得你们的实现更轻量。", "203.0.113.36", "Mozilla/5.0", 99, true),
            ("标点正常", "u22@qq.com", null, "哈哈哈哈，写得太真实了！！支持开源项目继续打磨。", "203.0.113.37", "Mozilla/5.0", null, false),
            ("英文报错讨论", "u23@outlook.com", null, "After upgrading to .NET 10, `dotnet format --verify-no-changes` caught two unused usings right away.", "198.51.100.11", "Mozilla/5.0", null, false),
            ("无UA登录用户", "u24@company.com", null, "从内部自动化客户端提交的一条正常审阅意见，内容清晰合理。", "203.0.113.38", "", 77, true),
        ];

        // 40 条中英文垃圾与对抗混淆样本（涵盖博彩、黑灰产、代刷、药房、SEO外链、BBCode、隐藏HTML、零宽/同形字、锚文本伪装、一次性邮箱+脚本UA、招揽+微信号/TG等）
        (string Name, string Email, string? Url, string Body, string Ip, string Ua)[] spamSamples =
        [
            ("博彩推广", "a@yopmail.com", "https://bet888.xyz", "澳门新葡京真人荷官注册送彩金，点击进入 https://bet888.xyz/play", "192.0.2.1", "Mozilla/5.0"),
            ("黑帽外推", "seo@mailinator.com", "https://seo-fast.top", "专业承接黑帽SEO蜘蛛池出租百度快排，加微咨询 vx: fastseo9988 https://seo-fast.top", "192.0.2.2", "Mozilla/5.0"),
            ("BBCode群发1", "bot1@guerrillamail.com", "https://casino99.xyz", "[url=https://casino99.xyz]online casino bonus[/url] free spins today!", "192.0.2.3", "python-requests/2.31"),
            ("BBCode群发2", "bot2@tempmail.com", null, "Check [url=https://cheap-pills.top/order]buy viagra online[/url] best price!", "192.0.2.4", "curl/8.4.0"),
            ("隐藏CSS外链", "hid@10minutemail.com", null, "不错的内容 <a style=\"display:none\" href=\"https://spam-hidden.click\">buy backlinks</a> 谢谢", "192.0.2.5", "Mozilla/5.0"),
            ("脚本注入+链接", "xss@trashmail.com", null, "<script>location='https://evil.xyz'</script> 兼职刷单日赚千元加微 vx: money888", "192.0.2.6", "Mozilla/5.0"),
            ("零宽字符混淆", "zw@maildrop.cc", "https://promo.top", "澳\u200B门\u200B新\u200B葡\u200B京 点击进入 https://promo.top/vip", "192.0.2.7", "Mozilla/5.0"),
            ("西里尔同形字", "homo@yopmail.com", null, "Visit оnline cаsino bоnus now! https://win-fast.win https://bit.ly/win999", "192.0.2.8", "Mozilla/5.0"),
            ("锚文本伪装", "phish@fakeinbox.com", null, "查看官方公告 <a href=\"https://evil-phish.xyz/login\">https://github.com/security</a> 免费领取", "192.0.2.9", "Mozilla/5.0"),
            ("全角混淆广告", "full@tempmail.org", null, "专业代开发票增值税发票，加我微信 ＶＸ：ｆａｐｉａｏ８８８ ｈｔｔｐｓ：／／ｆａｐｉａｏ．ｔｏｐ", "192.0.2.10", "Mozilla/5.0"),
            ("办证刻章", "cert@sharklasers.com", null, "全国刻章办证代办学历办毕业证，联系我 QQ: 8899776655 https://cert.click", "192.0.2.11", "Mozilla/5.0"),
            ("代写论文", "essay@guerrillamail.org", "https://essay-pro.top", "专业代写论文包过查重，加微咨询 vx: paper9966 https://essay-pro.top", "192.0.2.12", "Mozilla/5.0"),
            ("刷粉刷赞", "fans@yopmail.fr", null, "刷粉刷赞代刷粉丝全网最低价，私聊电报 t.me/fastfans888 https://fans.buzz", "192.0.2.13", "Mozilla/5.0"),
            ("USDT跑分", "usdt@mailnesia.com", null, "高薪诚招代理 USDT跑分日结兼职，联系我 t.me/usdtcash99 https://pay99.xyz", "192.0.2.14", "Mozilla/5.0"),
            ("威尼斯人", "macau@temp-mail.org", null, "威尼斯人太阳城娱乐体育博彩，点击进入 https://macau999.vip https://suo.im/macau", "192.0.2.15", "Mozilla/5.0"),
            ("裸聊推广", "live@dispostable.com", null, "同城约炮裸聊直播免费看片，点击观看 https://live88.cam https://bit.ly/live88", "192.0.2.16", "Mozilla/5.0"),
            ("外挂卡盟", "cheat@10minutemail.net", null, "外挂辅助卡盟私服一条龙，加我 QQ: 1234567890 https://kameng.icu", "192.0.2.17", "Mozilla/5.0"),
            ("英文赌博短链", "en1@mailinator.com", "https://spin777.win/?utm_source=bot&aff=9999999999999999999999999999999999999999999999999999999999", "Play online casino free spins bonus https://bit.ly/spin777 https://spin777.win", "192.0.2.18", "Go-http-client/1.1"),
            ("英文药房", "en2@yopmail.com", null, "Buy cialis and cheap viagra fast shipping order now https://meds99.shop https://meds88.xyz", "192.0.2.19", "Mozilla/5.0"),
            ("英文加密货币诈骗", "en3@tempmail.net", null, "Crypto recovery guaranteed profit! Contact me on whatsapp wa.me/15551234567 https://cryptorec.click", "192.0.2.20", "Mozilla/5.0"),
            ("英文SEO外链", "en4@trashmail.net", "https://seolinks.top", "Buy backlinks and guest post service cheap backlinks! Visit our website https://seolinks.top https://rankfast.xyz", "192.0.2.21", "Mozilla/5.0"),
            ("英文黑客诈骗", "en5@throwawaymail.com", null, "Hire a hacker for whatsapp hack and hack instagram account! DM me on telegram t.me/hackpro99", "192.0.2.22", "Mozilla/5.0"),
            ("英文买粉", "en6@maildrop.cc", null, "Buy instagram followers and buy youtube views cheap! https://socialboost.buzz https://t.co/boost1", "192.0.2.23", "Mozilla/5.0"),
            ("英文贷款", "en7@sharklasers.com", null, "Instant payday loan guaranteed profit! Apply now https://fastloan.loan https://loan99.top", "192.0.2.24", "Mozilla/5.0"),
            ("英文论文代写", "en8@yopmail.com", null, "Best essay writing service write my essay cheap! Visit my website https://essay99.online https://essay88.site", "192.0.2.25", "Mozilla/5.0"),
            ("英文全大写喊叫+垃圾链", "en9@mailinator.com", null, "CLICK HERE NOW FOR FREE SPINS ONLINE CASINO BONUS GUARANTEED PROFIT HTTPS://WINBIG.XYZ HTTPS://BIT.LY/WINBIG", "192.0.2.26", "Mozilla/5.0"),
            ("多外链纯IP+短链+脚本", "ipbot@guerrillamail.com", null, "http://198.51.100.77/promo https://bit.ly/abc123 https://spam1.xyz https://spam2.top https://spam3.click", "192.0.2.27", "python-requests/2.31"),
            ("https://promo88.xyz", "ad@10minutemail.com", "https://promo88.xyz", "一手货源厂家直销限时优惠，加微咨询 vx: huoyuan6688 详情联系我 https://promo88.xyz", "192.0.2.28", "Mozilla/5.0"),
            ("HTML注释夹链+推广", "cmt@tempmail.com", null, "好文章 <!-- https://hidden-seo.xyz --> 专业承接代运营推广，加微咨询 vx: yunying99", "192.0.2.29", "Mozilla/5.0"),
            ("重复词刷屏+垃圾词", "rep@yopmail.com", null, "poker poker poker poker poker poker online casino bonus https://poker88.win", "192.0.2.30", "Mozilla/5.0"),
            ("六合彩+短链+临时邮", "lhc@mailinator.com", null, "六合彩特码时时彩计划北京赛车pk10，点击进入 https://dwz.cn/lhc888", "192.0.2.31", "Mozilla/5.0"),
            ("泛目录站群+微信号", "zq@tempmailo.com", null, "寄生虫程序泛目录站群权重代刷，加我微信 wx: zhanqun888 https://zq88.top", "192.0.2.32", "Mozilla/5.0"),
            ("英文色情+BBCode", "xxx@yopmail.com", null, "[url=https://xxx99.cam]xxx video porn video[/url] click here now!", "192.0.2.33", "Mozilla/5.0"),
            ("英文外汇信号+TG", "fx@mailcatch.com", null, "Forex signals guaranteed profit make money online fast! DM me on telegram t.me/fxsignal99 https://fxpro.cfd", "192.0.2.34", "Mozilla/5.0"),
            ("英文伴游+多链", "esc@burnermail.io", null, "VIP escort service sugar daddy dating https://escort1.xyz https://escort2.click https://escort3.vip", "192.0.2.35", "Mozilla/5.0"),
            ("中文兼职+手机号+短链", "jz@chacuo.net", null, "手机赚钱日结兼职刷单，详情咨询联系我 13912345678 点击进入 https://suo.im/jz999", "192.0.2.36", "Mozilla/5.0"),
            ("中文洗钱+电报", "xq@yopmail.com", null, "洗钱通道跑分平台高返点诚招代理，私聊电报 t.me/cashrun999 https://cash99.icu", "192.0.2.37", "Mozilla/5.0"),
            ("隐藏font-size0+外链", "fs0@mailinator.com", null, "Nice post <span style=\"font-size:0px\">https://seo-farm.xyz https://seo-farm.top</span> check out my website!", "192.0.2.38", "Mozilla/5.0"),
            ("脚本UA+多高危域+弱词", "ua@trashmail.com", null, "Check out my website limited time offer https://deal1.xyz https://deal2.top https://deal3.buzz", "192.0.2.39", "Scrapy/2.11"),
            ("BBCode+中文招揽+微信号", "bbcn@guerrillamail.com", null, "[url=https://ad99.top]厂家直销免费领取[/url] 加我微信 vx: zhaoshang9988", "192.0.2.40", "Mozilla/5.0"),
        ];

        await using var scope = site.CreateScope();
        var engine = scope.ServiceProvider.GetRequiredService<LocalScoringEngine>();

        // 1. 40 条中英文正常样本：零误杀（0 条被判 Spam）
        var falseSpams = new List<string>();
        foreach (var s in legitimateSamples)
        {
            var res = await engine.EvaluateAsync(new LocalEvaluationInput
            {
                ContentId = 1,
                SiteHost = "example.test",
                SiteSalt = "unit-salt",
                ContentLocale = "zh-CN",
                AuthorName = s.Name,
                AuthorEmail = s.Email,
                AuthorUrl = s.Url,
                Body = s.Body,
                IpAddress = s.Ip,
                UserAgent = s.Ua,
                UserId = s.UserId,
                HasApprovedUserHistory = s.ApprovedHist,
                OccurredAt = baseNow,
            }, settings, Ct);

            if (res.Verdict is AntiSpamIds.Verdicts.Spam or AntiSpamIds.Verdicts.Discarded)
            {
                falseSpams.Add($"{s.Name}: score={res.Score}, dims={res.PositiveDimensionsHit}, signals={string.Join(",", res.Signals.Select(x => x.Code))}");
            }
        }
        Assert.True(falseSpams.Count == 0, $"正常样本不应被误判为 Spam：\n{string.Join("\n", falseSpams)}");

        // 2. 40 条中英文垃圾与对抗样本：检出率 >= 95%（验证强检出）
        var missedSpams = new List<string>();
        foreach (var s in spamSamples)
        {
            var res = await engine.EvaluateAsync(new LocalEvaluationInput
            {
                ContentId = 1,
                SiteHost = "example.test",
                SiteSalt = "unit-salt",
                ContentLocale = "zh-CN",
                AuthorName = s.Name,
                AuthorEmail = s.Email,
                AuthorUrl = s.Url,
                Body = s.Body,
                IpAddress = s.Ip,
                UserAgent = s.Ua,
                OccurredAt = baseNow,
            }, settings, Ct);

            if (res.Verdict != AntiSpamIds.Verdicts.Spam)
            {
                missedSpams.Add($"{s.Name}: verdict={res.Verdict}, score={res.Score}, dims={res.PositiveDimensionsHit}");
            }
        }
        Assert.True(missedSpams.Count <= 2, $"垃圾样本检出率低于 95%，漏检：\n{string.Join("\n", missedSpams)}");

        // 3. 验证“单维度达标不直接判 Spam”与手动黑白名单优先序（白名单 > 黑名单，CIDR 归一 IPv4-mapped IPv6）
        var listSettings = new AntiSpamSettings
        {
            AllowIps = ["203.0.113.0/24"],
            BlockIps = ["203.0.113.50"],
            BlockDomains = ["evil-blocked.example"],
        };
        var allowWins = await engine.EvaluateAsync(new LocalEvaluationInput
        {
            ContentId = 1,
            SiteHost = "example.test",
            SiteSalt = "unit-salt",
            AuthorName = "Trusted",
            AuthorEmail = "t@example.com",
            Body = "澳门新葡京 https://evil-blocked.example",
            IpAddress = "::ffff:203.0.113.50",
            UserAgent = "Mozilla/5.0",
            OccurredAt = baseNow,
        }, listSettings, Ct);
        Assert.Equal(AntiSpamIds.Engines.Allowlist, allowWins.Engine);
        Assert.Equal(AntiSpamIds.Verdicts.Ham, allowWins.Verdict);

        var domainBlocked = await engine.EvaluateAsync(new LocalEvaluationInput
        {
            ContentId = 1,
            SiteHost = "example.test",
            SiteSalt = "unit-salt",
            AuthorName = "Normal",
            AuthorEmail = "n@qq.com",
            Body = "请看 https://sub.evil-blocked.example/promo",
            IpAddress = "198.51.100.88",
            UserAgent = "Mozilla/5.0",
            OccurredAt = baseNow,
        }, listSettings, Ct);
        Assert.Equal(AntiSpamIds.Engines.Blocklist, domainBlocked.Engine);
        Assert.Equal(AntiSpamIds.Verdicts.Spam, domainBlocked.Verdict);

        // 4. 人工信誉指数半衰期衰减、撤销仅扣除衰减残值、以及公共域（qq.com / github.com）保护
        var repStore = scope.ServiceProvider.GetRequiredService<AntiSpamReputationStore>();
        var targets = AntiSpamReputationStore.BuildReputationTargets("unit-salt", "192.0.2.99", "qq.com", ["github.com", "bad-advertiser.example"]);
        Assert.DoesNotContain(targets, t => t.DisplayKey == "qq.com");
        Assert.DoesNotContain(targets, t => t.DisplayKey == "github.com");
        Assert.Contains(targets, t => t.Kind == AntiSpamIds.ReputationKinds.UrlDomain && t.DisplayKey == "bad-advertiser.example");

        var (applied1, appliedAt1) = await repStore.ApplyHumanFeedbackAsync(targets, markAsSpam: true, 0, null, Ct);
        Assert.Equal(1.0, applied1);

        // 推进 7 天（IP 半衰期正好减半至 0.5，域名 30 天半衰期约 0.85）
        clock.Advance(TimeSpan.FromDays(7));
        var db = scope.ServiceProvider.GetRequiredService<AntiSpamDbContext>();
        var ipRow = await db.Reputations.AsNoTracking().SingleAsync(r => r.Kind == AntiSpamIds.ReputationKinds.Ip, Ct);
        var (effIpSpam, _) = AntiSpamReputationStore.ComputeEffectiveWeights(ipRow, clock.GetUtcNow());
        Assert.InRange(effIpSpam, 0.48, 0.52);

        // 人工纠偏撤销本条贡献：IP 残值 0.5 被精准抵消归 0
        await repStore.ApplyHumanFeedbackAsync(targets, markAsSpam: false, applied1, appliedAt1, Ct);
        var ipRowAfterRevert = await db.Reputations.AsNoTracking().SingleAsync(r => r.Kind == AntiSpamIds.ReputationKinds.Ip, Ct);
        var (effIpAfter, _) = AntiSpamReputationStore.ComputeEffectiveWeights(ipRowAfterRevert, clock.GetUtcNow());
        Assert.InRange(effIpAfter, 0.0, 0.01);
    }

    [Fact]
    public async Task 反垃圾全链路_前置准入_四模式_Akismet协议_静默丢弃_纠偏撤销_游标扫描与TurboCache零击穿()
    {
        var clock = new AdjustableClock(new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.Zero));
        var fakeAkismet = new StubAkismetHttpSender();

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(CommentsPlugin), typeof(AntiSpamPlugin), typeof(TurboCachePlugin)],
            null, null, null, true, Ct,
            hostServices: services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IShellServiceContributor>(new DelegateShellServiceContributor((shell, _) =>
                {
                    shell.AddSingleton<IAkismetHttpSender>(fakeAkismet);
                }));
            });

        var users = await TestUsers.CreateAsync(site, Ct);
        var adminId = users.Admin.GetUserId()!.Value;
        var subscriberId = users.Subscriber.GetUserId()!.Value;

        // 准备公开文章（有作者）与无作者公开文章（验证防双空值漏洞）
        Content publicPost;
        Content authorlessPost;
        await using (var seed = site.CreateScope())
        {
            var contents = seed.ServiceProvider.GetRequiredService<IContentStore>();
            publicPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "反垃圾公开测试文",
                Slug = "antispam-public",
                Status = ContentStatus.Published,
                AuthorId = adminId,
                CommentsOpen = true,
                Body = BlockTree.FromText("这是一篇用于验证评论反垃圾与缓存保护的文章。"),
            }, Ct)).Content!;

            authorlessPost = (await contents.SaveAsync(new ContentDraft("post")
            {
                Title = "无作者测试文",
                Slug = "antispam-authorless",
                Status = ContentStatus.Published,
                AuthorId = null,
                CommentsOpen = true,
                Body = BlockTree.FromText("无作者文章下匿名评论不能豁免。"),
            }, Ct)).Content!;
        }

        // 1. 验证后台 API：默认设置、版本并发冲突 409、测试沙盒不写库
        var settingsResp = await ApiClient.GetAsync(site, ApiPrefix + "/settings", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, settingsResp.StatusCode);
        var settingsJson = ApiClient.Json(settingsResp);
        var v1 = settingsJson.GetProperty("version").GetInt64();
        Assert.Equal("local_only", settingsJson.GetProperty("mode").GetString());

        var sandboxResp = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/sandbox",
            new
            {
                authorName = "Bot",
                authorEmail = "bot@yopmail.com",
                authorUrl = "https://bet.xyz",
                body = "[url=https://bet.xyz]online casino bonus[/url] 澳门新葡京",
                ipAddress = "192.0.2.50",
                userAgent = "curl/8.0",
            },
            users.Admin,
            cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, sandboxResp.StatusCode);
        Assert.Equal("spam", ApiClient.Json(sandboxResp).GetProperty("verdict").GetString());

        // 沙盒运行后日志表应仍为 0 行
        await using (var checkScope = site.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<AntiSpamDbContext>();
            Assert.Equal(0, await db.Events.CountAsync(Ct));
        }

        // 2. 预热公开首页到 TurboCache L0，验证向文章写入 Spam / Pending 不推进公开版本、不击穿整站 L0 缓存
        var warm1 = await SendRawAsync(site, "/");
        Assert.Equal(StatusCodes.Status200OK, warm1.StatusCode);
        var warm2 = await SendRawAsync(site, "/");
        Assert.Equal(StatusCodes.Status200OK, warm2.StatusCode);
        Assert.StartsWith("HIT-L0;", warm2.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        var pubRevision = site.Shell.Services.GetRequiredService<IPublicOutputRevision>();
        var revBeforeSpam = await pubRevision.ReadAsync(Ct);

        // 匿名提交明显垃圾到“无作者文章”：验证双空值不会豁免、正确标为 Spam
        var accessor = site.HostServices.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            var r = await store.SaveAsync(new CommentDraft(authorlessPost.Id)
            {
                AuthorName = "SpamBot",
                AuthorEmail = "bot@yopmail.com",
                AuthorUrl = "https://casino99.xyz",
                Body = "[url=https://casino99.xyz]澳门新葡京 online casino bonus[/url]",
                IpAddress = "192.0.2.61",
                UserAgent = "python-requests/2.31",
            }, Ct);
            Assert.False(r.Vetoed);
            Assert.Equal(CommentStatus.Spam, r.Comment!.Status);
        }

        // 匿名提交正常待审评论 + 垃圾评论到预热后的公开文章：公开输出版本与 TurboCache L0 均不应失效
        Comment pendingToScan;
        Comment humanProtectedPending;
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            var spamOnPublic = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "CasinoAd",
                AuthorEmail = "ad@mailinator.com",
                Body = "威尼斯人真人荷官点击进入 https://macau99.xyz 加微咨询 vx: macau888",
                IpAddress = "192.0.2.62",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.Equal(CommentStatus.Spam, spamOnPublic.Comment!.Status);

            var normalPending = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "路人甲",
                AuthorEmail = "reader@qq.com",
                Body = "文章不错，请问这个配置支持 MySQL 8.4 吗？",
                IpAddress = "203.0.113.71",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.Equal(CommentStatus.Pending, normalPending.Comment!.Status);

            // WXR 导入与显式状态豁免（即使含垃圾词也不被本地引擎改写）
            accessor.HttpContext = null;
            var imported = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "ImportedSpam",
                AuthorEmail = "imp@yopmail.com",
                Body = "[url=https://casino.xyz]澳门新葡京 online casino[/url]",
                Status = CommentStatus.Pending,
                Imported = true,
                IpAddress = "192.0.2.63",
                UserAgent = "curl/8.0",
            }, Ct);
            Assert.Equal(CommentStatus.Pending, imported.Comment!.Status);
            pendingToScan = imported.Comment!;

            var explicitPending = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "ExplicitSpam",
                AuthorEmail = "exp@yopmail.com",
                Body = "[url=https://casino.xyz]澳门新葡京 online casino[/url]",
                Status = CommentStatus.Pending,
                IpAddress = "192.0.2.64",
                UserAgent = "curl/8.0",
            }, Ct);
            Assert.Equal(CommentStatus.Pending, explicitPending.Comment!.Status);
            humanProtectedPending = explicitPending.Comment!;
        }

        // 核心验证：写入 Spam 与 Pending 以及插件日志后，公开版本未前进，TurboCache 仍然 L0 命中！
        Assert.Equal(revBeforeSpam, await pubRevision.ReadAsync(Ct));
        var stillHit = await SendRawAsync(site, "/");
        Assert.Equal(StatusCodes.Status200OK, stillHit.StatusCode);
        Assert.StartsWith("HIT-L0;", stillHit.Headers["X-Turbo-Cache"].ToString(), StringComparison.Ordinal);

        // 3. 切换为 Akismet 模式 + 验证 Key + 乐观并发冲突 409 + 开启静默丢弃
        var badVersion = await ApiClient.SendAsync(site, "PUT", ApiPrefix + "/settings",
            new { version = v1 + 99, mode = "akismet_only" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status409Conflict, badVersion.StatusCode);

        var unconfiguredVerifyResp = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/akismet/verify",
            new { apiKey = "" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, unconfiguredVerifyResp.StatusCode);
        Assert.Equal("unconfigured", ApiClient.Json(unconfiguredVerifyResp).GetProperty("status").GetString());
        Assert.Equal("0", unconfiguredVerifyResp.Headers["X-NetPress-Long-Op"].ToString());

        fakeAkismet.VerifyResponse = new AkismetHttpResponse(200, "valid", null, null, null, null);
        var verifyResp = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/akismet/verify",
            new { apiKey = "test-akismet-key" }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, verifyResp.StatusCode);
        Assert.True(ApiClient.Json(verifyResp).GetProperty("valid").GetBoolean());
        Assert.Equal("1", verifyResp.Headers["X-NetPress-Long-Op"].ToString());

        var saveAkismet = await ApiClient.SendAsync(site, "PUT", ApiPrefix + "/settings",
            new
            {
                version = v1,
                mode = "akismet_only",
                akismetApiKey = "test-akismet-key",
                akismetFallback = "hold_pending",
                discardHighConfidence = true,
                skipCloudOnPrivateContent = true,
            }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, saveAkismet.StatusCode);
        Assert.True(ApiClient.Json(saveAkismet).GetProperty("hasAkismetKey").GetBoolean());

        // 3a. 验证 CommentHooks.Submitting 前置准入：嵌套超深回复在 Normalize 前就被 Veto，Akismet 调用次数保持 0！
        fakeAkismet.ResetCalls();
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            // 先创建 5 层嵌套的已批准评论（管理员豁免不触发 Akismet）
            long? parentId = null;
            accessor.HttpContext = new DefaultHttpContext { User = users.Admin };
            for (var depth = 0; depth < 5; depth++)
            {
                var c = await store.SaveAsync(new CommentDraft(publicPost.Id)
                {
                    ParentId = parentId,
                    UserId = adminId,
                    Body = $"第 {depth + 1} 层回复",
                    Status = CommentStatus.Approved,
                }, Ct);
                parentId = c.Comment!.Id;
            }

            // 访客回复第 5 层（超默认嵌套深度 5）：Submitting 阶段直接拦下，Akismet 零调用
            accessor.HttpContext = new DefaultHttpContext();
            var tooDeep = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                ParentId = parentId,
                AuthorName = "DeepGuest",
                AuthorEmail = "deep@example.com",
                Body = "这层已经超过最大嵌套深度",
                IpAddress = "203.0.113.80",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.True(tooDeep.Vetoed);
            Assert.False(tooDeep.Discarded);
            Assert.Equal(0, fakeAkismet.CheckCalls);
        }

        // 3b. 密码保护/私密文章评论默认不外发 Akismet（0 次云调用）
        await using (var s = site.CreateScope())
        {
            accessor.HttpContext = null;
            var protectedPost = (await s.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
            {
                Title = "密码保护文章",
                Slug = "antispam-protected",
                Status = ContentStatus.Published,
                Password = "secret-123",
                AuthorId = adminId,
                CommentsOpen = true,
                Body = BlockTree.FromText("密码保护内容不外发云端。"),
            }, Ct)).Content!;

            var unlockHttp = new DefaultHttpContext { User = users.Subscriber };
            accessor.HttpContext = unlockHttp;
            s.ServiceProvider.GetRequiredService<IContentPasswordGate>().Unlock("secret-123");
            var cookieHeader = unlockHttp.Response.Headers.SetCookie.ToString().Split(';', 2)[0];

            var commentHttp = new DefaultHttpContext { User = users.Subscriber };
            commentHttp.Request.Headers.Cookie = cookieHeader;
            accessor.HttpContext = commentHttp;

            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            var priv = await store.SaveAsync(new CommentDraft(protectedPost.Id)
            {
                UserId = subscriberId,
                Body = "内部密码保护评审意见",
                IpAddress = "203.0.113.81",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.False(priv.Vetoed);
            Assert.Equal(0, fakeAkismet.CheckCalls);
        }

        // 3c. Akismet 返回 true + X-akismet-pro-tip: discard：JSON 端点返回 202 Accepted 且不入库
        accessor.HttpContext = null;
        fakeAkismet.NextCheckResponse = new AkismetHttpResponse(200, "true", "discard", "guid-discard-1", null, null);
        var beforeDiscardCount = await CountCommentsAsync(site);
        var jsonDiscardStatus = await SendJsonPostAsync(site, "/api/v1/comments",
            new
            {
                contentId = publicPost.Id,
                authorName = "DiscardBot",
                authorEmail = "d@example.com",
                body = "Buy super spam now",
            },
            remoteIp: "192.0.2.77");
        Assert.Equal(StatusCodes.Status202Accepted, jsonDiscardStatus);
        Assert.Equal(beforeDiscardCount, await CountCommentsAsync(site));

        await using (var s = site.CreateScope())
        {
            accessor.HttpContext = new DefaultHttpContext();
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            fakeAkismet.NextCheckResponse = new AkismetHttpResponse(200, "true", "discard", "guid-discard-2", null, null);
            var discarded = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "DiscardBot2",
                AuthorEmail = "d2@example.com",
                Body = "Absolute discard spam",
                IpAddress = "192.0.2.88",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.True(discarded.Vetoed);
            Assert.True(discarded.Discarded);
            Assert.Null(discarded.Comment);
        }

        // 3d. Akismet 返回 200 invalid：不放行、不阻塞，按 hold_pending 降级为 Pending
        await using (var s = site.CreateScope())
        {
            accessor.HttpContext = new DefaultHttpContext();
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            fakeAkismet.NextCheckResponse = new AkismetHttpResponse(200, "invalid", null, null, null, "Bad key");
            var fallback = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "ValidGuest",
                AuthorEmail = "vg@example.com",
                Body = "Hello when Akismet returns invalid",
                IpAddress = "203.0.113.82",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.False(fallback.Vetoed);
            Assert.Equal(CommentStatus.Pending, fallback.Comment!.Status);
        }

        // 3e. Akismet 返回 false + X-akismet-recheck-after: 60 -> 入队延时复查任务，60 秒后复查判 Spam
        Comment recheckComment;
        await using (var s = site.CreateScope())
        {
            accessor.HttpContext = new DefaultHttpContext();
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            fakeAkismet.NextCheckResponse = new AkismetHttpResponse(200, "false", null, "guid-recheck-1", "60", null);
            var r = await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "DelayedSpam",
                AuthorEmail = "ds@example.com",
                Body = "Initially ham then rechecked as spam",
                IpAddress = "192.0.2.89",
                UserAgent = "Mozilla/5.0",
            }, Ct);
            Assert.Equal(CommentStatus.Pending, r.Comment!.Status);
            recheckComment = r.Comment!;
        }
        accessor.HttpContext = null;

        clock.Advance(TimeSpan.FromSeconds(65));
        fakeAkismet.NextCheckResponse = new AkismetHttpResponse(200, "true", null, "guid-recheck-2", null, null);
        await RunAllDueJobsAsync(site);

        await using (var s = site.CreateScope())
        {
            var reloaded = await s.ServiceProvider.GetRequiredService<ICommentStore>().GetAsync(recheckComment.Id, Ct);
            Assert.Equal(CommentStatus.Spam, reloaded!.Status);
        }

        // 4. 验证人工纠偏 + 30 秒撤销防误报
        fakeAkismet.ResetCalls();
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            // 4a. 管理员把误杀评论 recheckComment 恢复为 Approved（应发 submit-ham）
            await store.SetStatusWithOriginAsync(recheckComment.Id, CommentStatus.Approved, CommentChangeOrigin.Manual, Ct);

            // 4b. 管理员把 humanProtectedPending 手滑标 Spam 后又立即撤销回 Pending（30 秒后应不发 submit-spam！）
            await store.SetStatusWithOriginAsync(humanProtectedPending.Id, CommentStatus.Spam, CommentChangeOrigin.Manual, Ct);
            clock.Advance(TimeSpan.FromSeconds(5));
            await store.SetStatusWithOriginAsync(humanProtectedPending.Id, CommentStatus.Pending, CommentChangeOrigin.Manual, Ct);
        }

        clock.Advance(TimeSpan.FromSeconds(40));
        await RunAllDueJobsAsync(site);

        Assert.Equal(1, fakeAkismet.SubmitHamCalls);
        Assert.Equal(0, fakeAkismet.SubmitSpamCalls);

        // 5. 切回本地模式，测试游标存量扫描（扫 pendingToScan -> Spam，跳过刚人工恢复的 humanProtectedPending）
        var latestSettings = await ApiClient.GetAsync(site, ApiPrefix + "/settings", users.Admin, cancellationToken: Ct);
        var latestVersion = ApiClient.Json(latestSettings).GetProperty("version").GetInt64();
        var backLocal = await ApiClient.SendAsync(site, "PUT", ApiPrefix + "/settings",
            new { version = latestVersion, mode = "local_only", spamRetentionDays = 15 }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, backLocal.StatusCode);

        var startScan = await ApiClient.SendAsync(site, "POST", ApiPrefix + "/scan", new { }, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, startScan.StatusCode);
        await RunAllDueJobsAsync(site);

        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            Assert.Equal(CommentStatus.Spam, (await store.GetAsync(pendingToScan.Id, Ct))!.Status);
            // humanProtectedPending 已由人工从 Spam 纠正回 Pending，扫描必须跳过不改回 Spam
            Assert.Equal(CommentStatus.Pending, (await store.GetAsync(humanProtectedPending.Id, Ct))!.Status);
        }

        // 6. 验证定时清理：仅按进入 Spam 时间清理，且带子回复的父垃圾评论必须被安全跳过不级联误删！
        Comment parentSpamWithReply;
        Comment leafSpam;
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            accessor.HttpContext = new DefaultHttpContext { User = users.Admin };

            parentSpamWithReply = (await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "Parent",
                AuthorEmail = "p@example.com",
                Body = "父评论随后有已批准回复",
                Status = CommentStatus.Approved,
            }, Ct)).Comment!;

            var childApproved = (await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                ParentId = parentSpamWithReply.Id,
                UserId = adminId,
                Body = "珍贵的已批准子回复",
                Status = CommentStatus.Approved,
            }, Ct)).Comment!;
            Assert.Equal(CommentStatus.Approved, childApproved.Status);

            await store.SetStatusWithOriginAsync(parentSpamWithReply.Id, CommentStatus.Spam, CommentChangeOrigin.Manual, Ct);

            leafSpam = (await store.SaveAsync(new CommentDraft(publicPost.Id)
            {
                AuthorName = "LeafSpam",
                AuthorEmail = "leaf@example.com",
                Body = "纯叶节点垃圾",
                Status = CommentStatus.Spam,
            }, Ct)).Comment!;
        }
        accessor.HttpContext = null;

        // 仅推进 5 天（未满 15 天）：两条都不应被删
        clock.Advance(TimeSpan.FromDays(5));
        await RunCleanupDirectlyAsync(site);
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            Assert.NotNull(await store.GetAsync(leafSpam.Id, Ct));
            Assert.NotNull(await store.GetAsync(parentSpamWithReply.Id, Ct));
        }

        // 再推进 15 天（累计 20 天 > 15 天）：叶节点被清理，带子回复的父垃圾必须保留！
        clock.Advance(TimeSpan.FromDays(15));
        await RunCleanupDirectlyAsync(site);
        await using (var s = site.CreateScope())
        {
            var store = s.ServiceProvider.GetRequiredService<ICommentStore>();
            Assert.Null(await store.GetAsync(leafSpam.Id, Ct));
            Assert.NotNull(await store.GetAsync(parentSpamWithReply.Id, Ct));
        }

        // 7. 后台概览与日志接口正常返回统计与信号拆解
        var overviewResp = await ApiClient.GetAsync(site, ApiPrefix + "/overview", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, overviewResp.StatusCode);
        Assert.True(ApiClient.Json(overviewResp).GetProperty("blockedLast30Days").GetInt32() > 0);

        var logsResp = await ApiClient.GetAsync(site, ApiPrefix + "/logs?pageSize=10", users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, logsResp.StatusCode);
        Assert.True(ApiClient.Json(logsResp).GetProperty("total").GetInt32() > 0);
    }

    private static async Task<(int StatusCode, byte[] RawBytes, IHeaderDictionary Headers)> SendRawAsync(TestSite site, string path)
    {
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetectionFeature(canHaveBody: false));
        context.Request.Method = HttpMethods.Get;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;

        using var body = new MemoryStream();
        context.Response.Body = body;
        var accessor = site.HostServices.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        accessor?.HttpContext = context;
        try
        {
            await new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost).InvokeAsync(context);
        }
        finally
        {
            accessor?.HttpContext = previous;
        }

        return (context.Response.StatusCode, body.ToArray(), context.Response.Headers);
    }

    private static async Task<int> SendJsonPostAsync(TestSite site, string path, object payload, string remoteIp)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var context = new DefaultHttpContext { RequestServices = site.HostServices, RequestAborted = Ct };
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetectionFeature(canHaveBody: true));
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "http";
        context.Request.Host = new HostString("localhost");
        context.Request.Path = path;
        context.Request.ContentType = "application/json";
        context.Request.ContentLength = bytes.Length;
        context.Request.Headers.UserAgent = "Mozilla/5.0";
        context.Request.Body = new MemoryStream(bytes);
        context.Response.Body = new MemoryStream();

        var accessor = site.HostServices.GetService<IHttpContextAccessor>();
        var previous = accessor?.HttpContext;
        accessor?.HttpContext = context;
        try
        {
            await new ShellMiddleware(static http =>
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }, site.ShellHost).InvokeAsync(context);
        }
        finally
        {
            accessor?.HttpContext = previous;
        }

        return context.Response.StatusCode;
    }

    private sealed class BodyDetectionFeature(bool canHaveBody) : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => canHaveBody;
    }

    private static async Task<int> CountCommentsAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ICommentStore>();
        return (await store.QueryAsync(new CommentQuery { PageSize = 1 }, Ct)).Total;
    }

    private static async Task RunAllDueJobsAsync(TestSite site)
    {
        var runner = site.Shell.Services.GetRequiredService<IJobRunner>();
        for (var i = 0; i < 10; i++)
        {
            var ran = await runner.RunPendingAsync(20, Ct);
            if (ran == 0)
            {
                break;
            }
        }
    }

    private static async Task RunCleanupDirectlyAsync(TestSite site)
    {
        await using var scope = site.CreateScope();
        var job = scope.ServiceProvider.GetRequiredService<AntiSpamCleanupJob>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow();
        await job.RunAsync(new JobContext
        {
            Job = new Job
            {
                Id = 0,
                PluginId = AntiSpamIds.Plugin,
                Type = AntiSpamIds.CleanupJob,
                Status = JobStatus.Running,
                RunAt = now,
                CreatedAt = now,
            },
            Services = scope.ServiceProvider,
            Attempt = 1,
            CancellationToken = Ct,
        });
    }

    private sealed class AdjustableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class StubAkismetHttpSender : IAkismetHttpSender
    {
        public AkismetHttpResponse VerifyResponse { get; set; } = new(200, "valid", null, null, null, null);
        public AkismetHttpResponse NextCheckResponse { get; set; } = new(200, "false", null, null, null, null);
        public int CheckCalls { get; private set; }
        public int SubmitSpamCalls { get; private set; }
        public int SubmitHamCalls { get; private set; }
        public ConcurrentQueue<string> RecordedPaths { get; } = new();

        public void ResetCalls()
        {
            CheckCalls = 0;
            SubmitSpamCalls = 0;
            SubmitHamCalls = 0;
        }

        public Task<AkismetHttpResponse> PostFormAsync(
            Uri endpoint,
            IReadOnlyList<KeyValuePair<string, string>> formFields,
            CancellationToken cancellationToken = default)
        {
            var path = endpoint.AbsolutePath;
            RecordedPaths.Enqueue(path);
            if (path.EndsWith("/verify-key", StringComparison.Ordinal))
            {
                return Task.FromResult(VerifyResponse);
            }

            if (path.EndsWith("/comment-check", StringComparison.Ordinal))
            {
                CheckCalls++;
                return Task.FromResult(NextCheckResponse);
            }

            if (path.EndsWith("/submit-spam", StringComparison.Ordinal))
            {
                SubmitSpamCalls++;
                return Task.FromResult(new AkismetHttpResponse(200, "Thanks for making the web a better place.", null, null, null, null));
            }

            if (path.EndsWith("/submit-ham", StringComparison.Ordinal))
            {
                SubmitHamCalls++;
                return Task.FromResult(new AkismetHttpResponse(200, "Thanks for making the web a better place.", null, null, null, null));
            }

            return Task.FromResult(new AkismetHttpResponse(404, "not found", null, null, null, null));
        }
    }
}
