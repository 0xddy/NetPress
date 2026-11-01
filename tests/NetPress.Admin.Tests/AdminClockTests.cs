using Microsoft.Extensions.Time.Testing;
using NetPress.Admin.Services;
using NetPress.Localization;
using NetPress.Settings;
using NetPress.Sites;

namespace NetPress.Admin.Tests;

/// <summary>后台时钟（41 第 2 周）：缺省格式按站点时区写日期与时刻、读到常规选项的格式串立刻生效、格式串坏了退回缺省不抛；格式串的校验与不认识的时区 / 语言。</summary>
public sealed class AdminClockTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 25, 9, 3, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 缺省格式与读到的格式()
    {
        // —— 步骤：缺省格式按站点时区写日期与时刻 ——
        var clock = Clock(new GeneralSettings());
        Assert.Equal("2026年10月25日", clock.Date(Noon));
        Assert.Equal("下午5:03", clock.Time(Noon));
        Assert.Equal("2026年10月25日 下午5:03", clock.Listed(Noon));
        Assert.Equal("2026年10月25日 下午5:03 (UTC+08:00)", clock.Full(Noon));

        // 今天 / 昨天只把日期换成相对词，时刻还是时间格式
        Assert.Equal("今天 下午5:03", clock.Brief(Noon));
        Assert.Equal("昨天 下午5:03", clock.Brief(Noon.AddDays(-1)));
        Assert.Equal("2026年10月23日 下午5:03", clock.Brief(Noon.AddDays(-2)));

        // —— 步骤：读到的格式立刻生效，上下午按站点语言写 ——
        var formats = new AdminFormats();
        var configured = Clock(new GeneralSettings { DateFormat = "yyyy-MM-dd", TimeFormat = "tt h:mm" }, formats);
        // 还没读设置：缺省格式
        Assert.Equal("2026年10月25日 下午5:03", configured.Listed(Noon));

        await configured.ReadFormatsAsync(Ct);
        Assert.Equal("2026-10-25", configured.Date(Noon));
        Assert.Contains("下午", configured.Time(Noon), StringComparison.Ordinal);
        Assert.Contains("5:03", configured.Time(Noon), StringComparison.Ordinal);
        Assert.StartsWith("今天 ", configured.Brief(Noon), StringComparison.Ordinal);

        // —— 步骤：存进来的格式串不合法时退回缺省 ——
        var broken = Clock(new GeneralSettings { DateFormat = "yyyy年%", TimeFormat = "" });
        await broken.ReadFormatsAsync(Ct);
        // 不抛、也不把整页弄坏：各自退回缺省格式
        Assert.Equal("2026年10月25日", broken.Date(Noon));
        Assert.Equal("下午5:03", broken.Time(Noon));
    }

    [Fact]
    public void 格式串校验与不认识的时区语言()
    {
        // —— 步骤：格式串的校验 ——
        Assert.True(AdminClock.IsValidFormat("yyyy年M月d日"));
        Assert.True(AdminClock.IsValidFormat("HH:mm"));
        Assert.True(AdminClock.IsValidFormat("tt h:mm"));
        Assert.False(AdminClock.IsValidFormat(null));
        Assert.False(AdminClock.IsValidFormat("  "));
        Assert.False(AdminClock.IsValidFormat("yyyy年%"));

        // —— 步骤：时区与语言不认识时按 UTC 与简体中文 ——
        var clock = Clock(new GeneralSettings(), zone: "Mars/Olympus", locale: "xx-XX");
        Assert.Equal(TimeZoneInfo.Utc, clock.Zone);
        Assert.Equal("zh-CN", clock.Culture.Name);
        Assert.Equal("2026年10月25日 上午9:03", clock.Listed(Noon));
    }

    private static AdminClock Clock(GeneralSettings settings, AdminFormats? formats = null, string zone = "Asia/Shanghai", string locale = "zh-CN") =>
        new(new FakeTimeProvider(Noon), new FixedSite(new SiteInfo("站", null, "https://example.com", locale, zone)), formats ?? new AdminFormats(), new FixedGeneral(settings), I18n.Source);

    private sealed class FixedSite(SiteInfo info) : ISiteInfo
    {
        public SiteInfo Current => info;
    }

    private sealed class FixedGeneral(GeneralSettings settings) : IGeneralSettings
    {
        public Task<GeneralSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(settings);

        public Task SaveAsync(GeneralSettings value, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
