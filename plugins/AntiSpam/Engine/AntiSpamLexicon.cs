using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NetPress.Plugins.AntiSpam.Engine;

/// <summary>反垃圾内置词库、公共域保护表、一次性邮箱、短链、高危 TLD、CIDR 与招揽模式集合。</summary>
internal static partial class AntiSpamLexicon
{
    private static readonly IdnMapping Idn = new();

    /// <summary>公共邮箱域：绝不写入长期全域信誉黑罚，避免误伤正常用户。</summary>
    public static readonly HashSet<string> PublicEmailDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "qq.com", "foxmail.com", "163.com", "126.com", "yeah.net", "sina.com", "sina.cn",
        "sohu.com", "aliyun.com", "139.com", "189.cn", "wo.cn", "vip.qq.com", "vip.163.com",
        "gmail.com", "googlemail.com", "outlook.com", "hotmail.com", "live.com", "msn.com",
        "icloud.com", "me.com", "mac.com", "yahoo.com", "yahoo.co.jp", "yahoo.co.uk",
        "proton.me", "protonmail.com", "pm.me", "aol.com", "gmx.com", "gmx.de", "web.de",
        "yandex.ru", "yandex.com", "mail.ru", "zoho.com", "fastmail.com", "tutanota.com",
    };

    /// <summary>常见内容、代码与托管平台域：不对其积累全域信誉重罚。</summary>
    public static readonly HashSet<string> SharedPlatformDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com", "gist.github.com", "raw.githubusercontent.com", "gitlab.com", "bitbucket.org",
        "stackoverflow.com", "stackexchange.com", "serverfault.com", "superuser.com",
        "microsoft.com", "learn.microsoft.com", "docs.microsoft.com", "developer.mozilla.org",
        "w3.org", "ietf.org", "wikipedia.org", "wikimedia.org", "wordpress.org", "nuget.org",
        "npmjs.com", "pypi.org", "crates.io", "hub.docker.com", "docker.com", "cloudflare.com",
        "google.com", "youtube.com", "youtu.be", "x.com", "twitter.com", "reddit.com",
        "medium.com", "dev.to", "substack.com", "linkedin.com", "facebook.com", "instagram.com",
        "zhihu.com", "bilibili.com", "juejin.cn", "cnblogs.com", "csdn.net", "v2ex.com",
        "douban.com", "jianshu.com", "segmentfault.com", "oschina.net", "gitee.com",
        "mp.weixin.qq.com", "weixin.qq.com", "weibo.com", "xiaohongshu.com", "baidu.com",
    };

    /// <summary>常见短链与跳转服务域名。</summary>
    public static readonly HashSet<string> UrlShortenerDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "bit.ly", "tinyurl.com", "t.co", "goo.gl", "ow.ly", "is.gd", "v.gd", "buff.ly",
        "rebrand.ly", "cutt.ly", "rb.gy", "shorturl.at", "tiny.cc", "lnkd.in", "s.id",
        "t.cn", "dwz.cn", "suo.im", "url.cn", "mrw.so", "u.nu", "clck.ru", "adf.ly",
    };

    /// <summary>高垃圾率顶级后缀（仅作低权重组合证据）。</summary>
    public static readonly HashSet<string> HighRiskTlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "xyz", "top", "click", "loan", "win", "gq", "tk", "cf", "ml", "ga",
        "work", "buzz", "icu", "cyou", "cfd", "sbs", "quest", "rest", "mom", "monster",
        "cam", "bar", "bid", "date", "faith", "men", "party", "racing", "review", "stream",
        "trade", "webcam", "vip", "club", "shop", "online", "site", "fun",
    };

    /// <summary>高频一次性临时邮箱域名表。</summary>
    public static readonly HashSet<string> DisposableEmailDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "mailinator.com", "guerrillamail.com", "guerrillamail.net", "guerrillamail.org", "guerrillamail.de",
        "guerrillamail.biz", "sharklasers.com", "grr.la", "pokemail.net", "spam4.me",
        "10minutemail.com", "10minutemail.net", "10minutemail.co.uk", "10minemail.com", "minutemail.com",
        "tempmail.com", "temp-mail.org", "temp-mail.io", "tempmail.net", "tempmailo.com",
        "tmpmail.org", "tmpmail.net", "throwawaymail.com", "throwaway.email", "trashmail.com",
        "trashmail.net", "trashmail.org", "trashmail.de", "trashmail.me", "yopmail.com",
        "yopmail.fr", "yopmail.net", "cool.fr.nf", "jetable.fr.nf", "courriel.fr.nf",
        "dispostable.com", "maildrop.cc", "mailnesia.com", "mailcatch.com", "mintemail.com",
        "getnada.com", "nada.email", "mohmal.com", "fakeinbox.com", "fakemail.net",
        "emailondeck.com", "burnermail.io", "discard.email", "discardmail.com", "spamgourmet.com",
        "mytemp.email", "mailtemp.info", "incognitomail.org", "mailnull.com", "spambox.us",
        "spamex.com", "spamfree24.org", "spammotel.com", "tempinbox.com", "tempemail.net",
        "tempemail.co.za", "temporaryemail.net", "temporaryinbox.com", "mailinator2.com", "mailinator.net",
        "binkmail.com", "bobmail.info", "chammy.info", "devnullmail.com", "dodgeit.com",
        "e4ward.com", "gishpuppy.com", "haltospam.com", "klzlk.com", "koszmail.pl",
        "kurzepost.de", "meltmail.com", "moakt.com", "nospam.ze.tc", "nowmymail.com",
        "objectmail.com", "pookmail.com", "quickinbox.com", "rcpt.at", "safersignup.de",
        "selfdestructingmail.com", "sneakemail.com", "soodonims.com", "suremail.info", "teleworm.us",
        "dayrep.com", "armyspy.com", "cuvox.de", "einrot.com", "fleckens.hu", "gustr.com",
        "jourrapide.com", "rhyta.com", "superrito.com", "linshi-email.com", "bccto.me",
        "chacuo.net", "027168.com", "24mail.chacuo.net",
    };

    /// <summary>已知自动化脚本客户端 UA 特征。</summary>
    public static readonly string[] BotUserAgentTokens =
    [
        "curl/", "wget/", "python-requests", "python-urllib", "aiohttp/", "httpx/",
        "go-http-client", "scrapy", "headlesschrome", "phantomjs", "playwright",
        "puppeteer", "selenium", "okhttp/", "libwww-perl", "apache-httpclient",
        "java/", "node-fetch", "undici", "axios/", "httpie", "postmanruntime",
    ];

    /// <summary>高置信中文黑灰产/博彩/代刷/违禁引流短语（强证据）。</summary>
    public static readonly string[] StrongChinesePhrases =
    [
        "威尼斯人", "太阳城娱乐", "澳门新葡京", "皇冠现金网", "真人荷官", "棋牌代理",
        "时时彩计划", "北京赛车pk10", "六合彩特码", "足球滚球", "体育博彩", "菠菜推广",
        "代开发票", "增值税发票", "刻章办证", "办毕业证", "代办学历", "代写论文",
        "黑帽seo", "寄生虫程序", "泛目录站群", "蜘蛛池出租", "百度快排", "权重代刷",
        "刷粉刷赞", "代刷粉丝", "兼职刷单", "日赚千元", "日结兼职", "手机赚钱日结",
        "成人视频在线", "免费看片", "约炮神器", "同城约炮", "裸聊直播", "博彩源码",
        "USDT跑分", "usdt跑分", "跑分平台", "洗钱通道", "私服一条龙", "外挂辅助卡盟",
    ];

    /// <summary>弱中文推广短语（须配合外链/联系方式/其他维度）。</summary>
    public static readonly string[] WeakChinesePhrases =
    [
        "专业承接", "一手货源", "厂家直销", "免费领取", "限时优惠", "点击进入",
        "点击链接", "点击观看", "免费试看", "加微咨询", "加我微信", "详情咨询",
        "诚招代理", "招收代理", "长期回收", "高价回收", "代运营推广", "全网最低价",
    ];

    /// <summary>高置信英文垃圾短语（按词界匹配，强证据）。</summary>
    public static readonly string[] StrongEnglishPhrases =
    [
        "online casino", "casino bonus", "free spins", "poker online", "sports betting",
        "buy viagra", "buy cialis", "cheap viagra", "cheap cialis", "generic viagra",
        "payday loan", "instant payday", "crypto recovery", "bitcoin investment", "forex signals",
        "guaranteed profit", "earn money fast", "work from home earn", "make money online fast",
        "buy backlinks", "cheap backlinks", "seo backlink", "guest post service", "link building service",
        "buy instagram followers", "buy youtube views", "buy tiktok followers",
        "essay writing service", "write my essay", "porn video", "xxx video", "escort service",
        "sugar daddy", "whatsapp hack", "hack instagram account", "hire a hacker",
    ];

    /// <summary>弱英文推广短语（按词界匹配，须配合其他证据）。</summary>
    public static readonly string[] WeakEnglishPhrases =
    [
        "check out my website", "visit my website", "visit our website", "click here now",
        "limited time offer", "special discount", "best price online", "promo code",
        "free trial", "order now", "whatsapp me", "dm me on telegram", "contact us on whatsapp",
    ];

    /// <summary>招揽意图关键词（中文/英文），仅在与联系方式邻近出现时组成高分信号。</summary>
    private static readonly string[] SolicitationTokens =
    [
        "加微", "加v", "加vx", "加我", "联系我", "咨询", "私聊", "私信", "扫码", "进群",
        "代理", "代办", "兼职", "接单", "推广", "优惠", "领取", "合作", "客服", "下单",
        "contact me", "reach me", "dm me", "message me", "whatsapp", "telegram", "add me",
    ];

    /// <summary>规范化 IP（去空白并将 IPv4-mapped IPv6 映射为标准 IPv4）。</summary>
    public static string NormalizeIp(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        var trimmed = raw.Trim();
        if (!IPAddress.TryParse(trimmed, out var ip))
        {
            return trimmed;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        return ip.ToString();
    }

    /// <summary>判断 IP 是否命中单 IP 或 CIDR 列表。</summary>
    public static bool MatchesIpList(string normalizedIp, IReadOnlyList<string> rules)
    {
        if (normalizedIp.Length == 0 || rules.Count == 0 || !IPAddress.TryParse(normalizedIp, out var target))
        {
            return false;
        }

        if (target.IsIPv4MappedToIPv6)
        {
            target = target.MapToIPv4();
        }

        var targetBytes = target.GetAddressBytes();
        foreach (var rawRule in rules)
        {
            if (string.IsNullOrWhiteSpace(rawRule))
            {
                continue;
            }

            var rule = rawRule.Trim();
            var slash = rule.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                if (IPAddress.TryParse(rule, out var single))
                {
                    if (single.IsIPv4MappedToIPv6)
                    {
                        single = single.MapToIPv4();
                    }

                    if (single.Equals(target))
                    {
                        return true;
                    }
                }

                continue;
            }

            if (!IPAddress.TryParse(rule[..slash], out var network)
                || !int.TryParse(rule[(slash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var prefix))
            {
                continue;
            }

            if (network.IsIPv4MappedToIPv6)
            {
                network = network.MapToIPv4();
            }

            if (network.AddressFamily != target.AddressFamily)
            {
                continue;
            }

            var maxBits = target.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            if (prefix < 0 || prefix > maxBits)
            {
                continue;
            }

            var netBytes = network.GetAddressBytes();
            if (MatchesPrefix(targetBytes, netBytes, prefix))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判断邮箱是否命中邮箱或邮箱域列表（支持 `user@domain` 与 `@domain`/`domain`）。</summary>
    public static bool MatchesEmailList(string? email, IReadOnlyList<string> rules)
    {
        if (string.IsNullOrWhiteSpace(email) || rules.Count == 0)
        {
            return false;
        }

        var normalized = email.Trim().ToLowerInvariant();
        var domain = ExtractEmailDomain(normalized);
        foreach (var rawRule in rules)
        {
            var rule = rawRule.Trim().ToLowerInvariant();
            if (rule.Length == 0)
            {
                continue;
            }

            if (rule.Contains('@', StringComparison.Ordinal))
            {
                if (rule.StartsWith('@'))
                {
                    if (domain.Length > 0 && DomainMatches(domain, rule[1..]))
                    {
                        return true;
                    }
                }
                else if (string.Equals(normalized, rule, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (domain.Length > 0 && DomainMatches(domain, rule))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>判断域名集合中任意一项是否命中域名规则列表（含子域匹配）。</summary>
    public static bool MatchesDomainList(IEnumerable<string> domains, IReadOnlyList<string> rules)
    {
        if (rules.Count == 0)
        {
            return false;
        }

        foreach (var domain in domains)
        {
            if (string.IsNullOrEmpty(domain))
            {
                continue;
            }

            foreach (var rule in rules)
            {
                if (DomainMatches(domain, rule))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>规范化主机名（去端口、去前导 www.、ASCII/IDN 小写）。</summary>
    public static string NormalizeHost(string? rawHost)
    {
        if (string.IsNullOrWhiteSpace(rawHost))
        {
            return "";
        }

        var host = rawHost.Trim().TrimEnd('.').ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal) && host.Length > 4)
        {
            host = host[4..];
        }

        if (host.Any(static c => c > 127))
        {
            try
            {
                host = Idn.GetAscii(host).ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                // 非法 IDN 保留小写原文以便后续规则识别
            }
        }

        return host;
    }

    /// <summary>提取邮箱域名。</summary>
    public static string ExtractEmailDomain(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return "";
        }

        var at = email.LastIndexOf('@');
        if (at < 0 || at >= email.Length - 1)
        {
            return "";
        }

        return NormalizeHost(email[(at + 1)..]);
    }

    /// <summary>提取主机名后缀（TLD）。</summary>
    public static string ExtractTld(string normalizedHost)
    {
        var dot = normalizedHost.LastIndexOf('.');
        return dot >= 0 && dot < normalizedHost.Length - 1 ? normalizedHost[(dot + 1)..] : "";
    }

    /// <summary>判断域名是否属于公共邮箱或主流内容/代码平台（不积累全域重罚）。</summary>
    public static bool IsProtectedSharedDomain(string domain, bool isEmail)
    {
        if (string.IsNullOrEmpty(domain))
        {
            return true;
        }

        if (isEmail && PublicEmailDomains.Any(pub => DomainMatches(domain, pub)))
        {
            return true;
        }

        return SharedPlatformDomains.Any(pub => DomainMatches(domain, pub));
    }

    /// <summary>判断某域名是否精确匹配或为规则的子域。</summary>
    public static bool DomainMatches(string host, string rule)
    {
        var h = NormalizeHost(host);
        var r = NormalizeHost(rule);
        if (h.Length == 0 || r.Length == 0)
        {
            return false;
        }

        return string.Equals(h, r, StringComparison.Ordinal)
            || (h.Length > r.Length && h.EndsWith("." + r, StringComparison.Ordinal));
    }

    /// <summary>按英文词界检查短语是否命中。</summary>
    public static bool ContainsEnglishPhrase(string lowerText, string phrase)
    {
        var idx = 0;
        while ((idx = lowerText.IndexOf(phrase, idx, StringComparison.Ordinal)) >= 0)
        {
            var beforeOk = idx == 0 || !char.IsAsciiLetterOrDigit(lowerText[idx - 1]);
            var afterIndex = idx + phrase.Length;
            var afterOk = afterIndex >= lowerText.Length || !char.IsAsciiLetterOrDigit(lowerText[afterIndex]);
            if (beforeOk && afterOk)
            {
                return true;
            }

            idx += phrase.Length;
        }

        return false;
    }

    /// <summary>检测联系方式与招揽意图的组合信号：返回 (hasContact, hasSolicitationPair)。</summary>
    public static (bool HasContact, bool HasSolicitationPair) AnalyzeContactSolicitation(string normalizedLower)
    {
        var matches = ContactHandleRegex().Matches(normalizedLower);
        if (matches.Count == 0)
        {
            return (false, false);
        }

        foreach (Match match in matches)
        {
            var windowStart = Math.Max(0, match.Index - 32);
            var windowEnd = Math.Min(normalizedLower.Length, match.Index + match.Length + 32);
            var window = normalizedLower[windowStart..windowEnd];
            foreach (var token in SolicitationTokens)
            {
                if (window.Contains(token, StringComparison.Ordinal))
                {
                    return (true, true);
                }
            }
        }

        return (true, false);
    }

    /// <summary>计算带站点盐的定长 SHA-256 十六进制摘要。</summary>
    public static string SaltedHash(string salt, string kind, string value)
    {
        var payload = $"{salt}|{kind}|{value}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
    }

    /// <summary>计算无盐定长 SHA-256 十六进制摘要（用于正文指纹）。</summary>
    public static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool MatchesPrefix(byte[] target, byte[] network, int prefixBits)
    {
        var fullBytes = prefixBits / 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (target[i] != network[i])
            {
                return false;
            }
        }

        var remainingBits = prefixBits % 8;
        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - remainingBits));
        return (target[fullBytes] & mask) == (network[fullBytes] & mask);
    }

    [GeneratedRegex(@"(?:(?:微信|v信|vx|wx|威信|微信号|扣扣|qq|qq号|企鹅|电报|飞机)\s*[:：号加\-]?\s*[a-z0-9_\-]{5,24}|(?:t\.me|telegram\.me|wa\.me)/[a-z0-9_+\-]{4,40}|(?<!\d)1[3-9]\d{9}(?!\d))", RegexOptions.CultureInvariant)]
    private static partial Regex ContactHandleRegex();
}
