using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑨：找回密码整条走通——登录页点「忘记密码？」→ 填用户名 → 出提示 → 从投递目录（宿主在 Development 下把邮件写成 .eml）
/// 取出链接 → 打开它设新密码 → 回登录页看到提示 → 用新密码登录到仪表盘。
/// 设的「新密码」仍是夹具里那一个：集合里别的用例共用这个账户，密码不能被这条用例改掉。
/// 真改没改（旧密码失效、令牌一次有效、限速）由端点测试 <c>LostPasswordTests</c> 盯着；这里只管界面与邮件这条链路。
/// </summary>
/// <param name="host">夹具。</param>
public sealed partial class LostPasswordFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 从登录页找回密码并用新密码登录()
    {
        Ready();
        await using var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);
        var before = Mails(Host.MailDirectory);

        // 登录页的「忘记密码？」进找回密码页
        await page.GotoAsync("/admin/login");
        await page.ClickAsync(".pg-auth__nav a[href='/admin/lost-password']");
        await Assertions.Expect(page.Locator("#user-login")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 填用户名提交：账号存不存在都是同一句提示
        await page.FillAsync("#user-login", HostFixture.AdminUser);
        await page.ClickAsync(".pg-auth__form button[type=submit]");
        await Assertions.Expect(page.GetByText("如果这个账号存在，重置链接已发到它的邮箱。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

        // 邮件走任务队列，宿主的工作者隔几秒扫一次
        var link = await ResetLinkAsync(Host.MailDirectory, before, TestContext.Current.CancellationToken);
        Assert.Contains("/admin/reset-password?uid=", link, StringComparison.Ordinal);

        // 打开链接设新密码
        await page.GotoAsync(link);
        await Assertions.Expect(page.Locator("#np-rp-pass")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.FillAsync("#np-rp-pass", HostFixture.AdminPassword);
        await page.FillAsync("#np-rp-pass2", HostFixture.AdminPassword);
        await page.ClickAsync(".pg-auth__form button[type=submit]");

        // 回登录页带提示；用新密码登录落在仪表盘
        await Assertions.Expect(page.GetByText("密码已重置，请登录。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.FillAsync("#login-user", HostFixture.AdminUser);
        await page.FillAsync("#login-pass", HostFixture.AdminPassword);
        await page.ClickAsync(".pg-auth__form button[type=submit]");
        await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("仪表盘", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
    }

    [Fact]
    public async Task 链接失效的重置页给重新申请()
    {
        Ready();
        await using var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);

        await page.GotoAsync("/admin/reset-password");
        await Assertions.Expect(page.GetByText("这个链接已失效，重新申请一次。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await page.ClickAsync(".pg-auth__nav a[href='/admin/lost-password']");
        await Assertions.Expect(page.Locator("#user-login")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
    }

    private static HashSet<string> Mails(string directory) =>
        Directory.Exists(directory) ? [.. Directory.GetFiles(directory, "*.eml")] : [];

    /// <summary>等投递目录里出现一封新邮件，取出正文里的重置链接。</summary>
    private static async Task<string> ResetLinkAsync(string directory, HashSet<string> before, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            foreach (var file in Mails(directory).Except(before).OrderByDescending(static f => f, StringComparer.Ordinal))
            {
                var match = LinkPattern().Match(await BodyAsync(file, cancellationToken));
                if (match.Success)
                {
                    return match.Value;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        throw new InvalidOperationException($"60 秒内 {directory} 里没出现带重置链接的邮件。");
    }

    /// <summary>一封 .eml 的纯文本正文（只有一个 text/plain 部分；按头里的传输编码解码）。</summary>
    private static async Task<string> BodyAsync(string path, CancellationToken cancellationToken)
    {
        string raw;
        try
        {
            raw = await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (IOException)
        {
            // 还在写
            return "";
        }

        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal);
        var separator = normalized.IndexOf("\n\n", StringComparison.Ordinal);
        if (separator < 0)
        {
            return normalized;
        }

        var headers = normalized[..separator];
        var body = normalized[(separator + 2)..];
        if (headers.Contains("base64", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(WhitespacePattern().Replace(body, "")));
        }

        if (headers.Contains("quoted-printable", StringComparison.OrdinalIgnoreCase))
        {
            var folded = body.Replace("=\n", "", StringComparison.Ordinal);
            return Encoding.UTF8.GetString([.. Bytes(folded)]);
        }

        return body;
    }

    private static IEnumerable<byte> Bytes(string quotedPrintable)
    {
        for (var i = 0; i < quotedPrintable.Length; i++)
        {
            if (quotedPrintable[i] == '=' && i + 2 < quotedPrintable.Length)
            {
                yield return Convert.ToByte(quotedPrintable.Substring(i + 1, 2), 16);
                i += 2;
            }
            else
            {
                yield return (byte)quotedPrintable[i];
            }
        }
    }

    [GeneratedRegex(@"https?://\S*reset-password\?\S+")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"\s")]
    private static partial Regex WhitespacePattern();
}
