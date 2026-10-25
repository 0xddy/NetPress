using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>
/// 流程 ⑩：开放注册整条走通——登录页点「注册」→ 填用户名与邮箱 → 出提示 → 从投递目录取「你的账户」邮件里的链接 →
/// 打开它设密码 → 回登录页 → 用新密码登录到仪表盘。
/// 开关（常规设置的「成员资格」）先用管理员会话 <c>PUT /api/v1/settings/general</c> 打开，用完关回去，
/// 别的用例看到的还是关着的站点；那个端点要是没了，整条用例跳过而不是红。
/// </summary>
/// <param name="host">夹具。</param>
public sealed partial class RegisterFlowTests(HostFixture host) : E2EFlow(host)
{
    [Fact]
    public async Task 开放注册后注册并用新密码登录()
    {
        Ready();
        await using var admin = await SignInAsync();
        if (!await MembershipAsync(admin.Page, true))
        {
            Assert.Skip("开放注册还没有可自动化的开关：PUT /api/v1/settings/general 还没落地（常规设置页也还没有「成员资格」）。");
        }

        try
        {
            var name = "e2e" + Guid.NewGuid().ToString("N")[..6];
            var before = Mails(Host.MailDirectory);
            await using var context = await Host.NewContextAsync();
            var page = await context.NewPageAsync();
            page.SetDefaultTimeout(Timeout);

            // 登录页的「注册」进注册页
            await page.GotoAsync("/admin/login");
            await page.ClickAsync(".pg-auth__nav a[href='/admin/register']");
            await Assertions.Expect(page.Locator("#user-login")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

            await page.FillAsync("#user-login", name);
            await page.FillAsync("#user-email", name + "@example.com");
            await page.ClickAsync(".pg-auth__form button[type=submit]");
            await Assertions.Expect(page.GetByText("注册完成，请查收电子邮件设置密码。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });

            // 「你的账户」邮件里的设密码链接
            var link = await ResetLinkAsync(Host.MailDirectory, before, TestContext.Current.CancellationToken);
            Assert.Contains("/admin/reset-password?uid=", link, StringComparison.Ordinal);

            const string Password = "E2e-New-Pass!2026";
            await page.GotoAsync(link);
            await Assertions.Expect(page.Locator("#np-rp-pass")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await page.FillAsync("#np-rp-pass", Password);
            await page.FillAsync("#np-rp-pass2", Password);
            await page.ClickAsync(".pg-auth__form button[type=submit]");

            // 回登录页带提示；用刚设的密码登录落在仪表盘
            await Assertions.Expect(page.GetByText("密码已重置，请登录。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
            await page.FillAsync("#login-user", name);
            await page.FillAsync("#login-pass", Password);
            await page.ClickAsync(".pg-auth__form button[type=submit]");
            await Assertions.Expect(page.Locator("h1.np-h1")).ToHaveTextAsync("仪表盘", new LocatorAssertionsToHaveTextOptions { Timeout = Timeout });
        }
        finally
        {
            _ = await MembershipAsync(admin.Page, false);
        }
    }

    [Fact]
    public async Task 关着注册时注册页是404()
    {
        Ready();
        await using var context = await Host.NewContextAsync();
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(Timeout);

        var response = await page.GotoAsync("/admin/register");
        Assert.Equal(404, response!.Status);
        await Assertions.Expect(page.GetByText("用户注册当前未开放。")).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = Timeout });
        await Assertions.Expect(page.Locator(".pg-auth__nav a[href='/admin/register']")).ToHaveCountAsync(0, new LocatorAssertionsToHaveCountOptions { Timeout = Timeout });
    }

    /// <summary>用已登录的后台会话开 / 关「成员资格」；端点还没有就返回假（用例跳过）。</summary>
    private static async Task<bool> MembershipAsync(IPage page, bool open)
    {
        await page.GotoAsync("/admin/account");
        var token = await page.Locator("input[name='__RequestVerificationToken']").First.GetAttributeAsync("value");
        var status = await page.EvaluateAsync<int>(
            """
            async ([token, open]) => {
              const response = await fetch('/api/v1/settings/general', {
                method: 'PUT',
                headers: { 'Content-Type': 'application/json', 'X-CSRF-Token': token },
                body: JSON.stringify({ membership: open }),
              });
              return response.status;
            }
            """,
            new object[] { token ?? "", open });
        return status is >= 200 and < 300;
    }

    private static HashSet<string> Mails(string directory) =>
        Directory.Exists(directory) ? [.. Directory.GetFiles(directory, "*.eml")] : [];

    /// <summary>等投递目录里出现一封新邮件，取出正文里的设密码链接。</summary>
    private static async Task<string> ResetLinkAsync(string directory, HashSet<string> before, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            foreach (var file in Mails(directory).Except(before).OrderByDescending(static f => f, StringComparer.Ordinal))
            {
                var match = LinkPattern().Match(await MailBody.ReadAsync(file, cancellationToken));
                if (match.Success)
                {
                    return match.Value;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        throw new InvalidOperationException($"60 秒内 {directory} 里没出现带设密码链接的邮件。");
    }

    [GeneratedRegex(@"https?://\S*reset-password\?\S+")]
    private static partial Regex LinkPattern();
}
