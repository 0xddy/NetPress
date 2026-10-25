using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetPress.Hooks;
using NetPress.Jobs;
using NetPress.Mail;
using NetPress.Modules.Posts;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Contents.Tests;

/// <summary>邮件子系统（41 第 1 周）：排队与钩子、任务投递、投递目录传输、配置解析、账户邮件模板、找回密码令牌。</summary>
public sealed class MailTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 发信排进任务队列由工作者写到投递目录()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin)], cancellationToken: Ct);
        Assert.Contains(MailJobs.Send, site.Shell.Registries.Get<IJobRegistry>().All.Select(static d => d.Type));

        MailSendResult result;
        await using (var scope = site.CreateScope())
        {
            var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();
            result = await mailer.SendAsync(new MailMessage
            {
                To = [new MailAddress("reader@example.com", "读者")],
                Subject = "你好",
                TextBody = "第一封。",
                Kind = "test",
            }, Ct);
        }

        Assert.True(result.Queued, result.Reason);
        Assert.NotNull(result.JobId);
        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));

        await using (var scope = site.CreateScope())
        {
            var job = (await scope.ServiceProvider.GetRequiredService<IJobQueue>().GetAsync(result.JobId.Value, Ct))!;
            Assert.Equal(JobStatus.Succeeded, job.Status);
        }

        var files = Directory.GetFiles(site.MailDirectory!, "*.eml");
        var eml = await File.ReadAllTextAsync(Assert.Single(files), Ct);
        Assert.Contains("To: =?utf-8?b?6K+76ICF?= <reader@example.com>", eml, StringComparison.Ordinal);
        Assert.Contains("X-NetPress-Mail: test", eml, StringComparison.Ordinal);
        // 缺省发件人：noreply@站点域名、显示名是站点名
        Assert.Contains("noreply@", eml, StringComparison.Ordinal);
        Assert.Contains("From: ", eml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 钩子能改能取消没有收件人不发()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(MailHookPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();

        var changed = await mailer.SendAsync(new MailMessage { To = [new MailAddress("a@example.com")], Subject = "原主题", TextBody = "x" }, Ct);
        Assert.True(changed.Queued);
        var job = (await scope.ServiceProvider.GetRequiredService<IJobQueue>().GetAsync(changed.JobId!.Value, Ct))!;
        Assert.Equal("[改过] 原主题", job.Payload.GetProperty("subject").GetString());

        var cancelled = await mailer.SendAsync(new MailMessage { To = [new MailAddress("a@example.com")], Subject = "别发", TextBody = "x" }, Ct);
        Assert.False(cancelled.Queued);
        Assert.Equal("被钩子取消", cancelled.Reason);

        var nobody = await mailer.SendAsync(new MailMessage { To = [new MailAddress(" ")], Subject = "没人", TextBody = "x" }, Ct);
        Assert.False(nobody.Queued);
        Assert.Equal("没有收件人", nobody.Reason);
    }

    [Fact]
    public async Task 投递失败报钩子并抛出让队列重试()
    {
        var hooks = new RecordingHooks();
        var transport = new FailingTransport();
        var handler = new SendMailHandler(transport, hooks, NullLogger<SendMailHandler>.Instance);
        var message = new MailMessage { To = [new MailAddress("a@example.com")], Subject = "s", TextBody = "b", Kind = "k" };
        await Assert.ThrowsAsync<IOException>(() => handler.HandleAsync(message, new JobContext { Job = null!, Services = null!, Attempt = MailJobs.MaxAttempts, CancellationToken = Ct }));
        var failed = Assert.IsType<MailFailed>(Assert.Single(hooks.Events));
        Assert.Equal(MailJobs.MaxAttempts, failed.Attempt);
        Assert.True(failed.Final);
        Assert.Equal("连不上", failed.Error);
    }

    [Fact]
    public void 配置解析主机端口与传输名()
    {
        Assert.Equal("none", new MailOptions().TransportName);
        Assert.Equal("pickup", new MailOptions { PickupDirectory = "x", Host = "smtp.example.com" }.TransportName);
        var aspire = new MailOptions { Host = "tcp://localhost:54321" };
        Assert.Equal(("localhost", 54321, "smtp"), (aspire.ResolvedHost, aspire.ResolvedPort, aspire.TransportName));
        var pair = new MailOptions { Host = "mail.example.com:2525" };
        Assert.Equal(("mail.example.com", 2525), (pair.ResolvedHost, pair.ResolvedPort));
        var plain = new MailOptions { Host = "mail.example.com", Port = 465 };
        Assert.Equal(("mail.example.com", 465), (plain.ResolvedHost, plain.ResolvedPort));
        var ipv6 = new MailOptions { Host = "[::1]" };
        Assert.Equal(("[::1]", 587), (ipv6.ResolvedHost, ipv6.ResolvedPort));
    }

    [Fact]
    public void 账户邮件模板带站点名用户名与链接()
    {
        var site = new SiteInfo("我的站", null, "https://example.com", "zh-CN", "Asia/Shanghai");
        var user = new User { Id = 7, UserName = "zhou", DisplayName = "周以宁", Email = "zhou@example.com", Slug = "zhou", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch, Version = 1 };
        var reset = AccountMail.PasswordReset(site, user, "https://example.com/account/reset-password?uid=7&token=t");
        Assert.Equal("[我的站] 密码重置", reset.Subject);
        Assert.Equal("password-reset", reset.Kind);
        Assert.Equal("zhou@example.com", Assert.Single(reset.To).Address);
        Assert.Contains("用户名：zhou", reset.TextBody, StringComparison.Ordinal);
        Assert.Contains("token=t", reset.TextBody, StringComparison.Ordinal);
        Assert.Equal("new-user", AccountMail.NewUser(site, user, "https://example.com/x").Kind);
        Assert.Contains("https://example.com/admin/login", AccountMail.NewUser(site, user, "https://example.com/x").TextBody, StringComparison.Ordinal);
        Assert.Equal("password-changed", AccountMail.PasswordChanged(site, user).Kind);
    }

    [Fact]
    public async Task 找回密码的令牌一次有效改完密码报钩子且旧会话失效()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(MailHookPlugin)], cancellationToken: Ct);
        await using var scope = site.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        var created = await users.SaveAsync(new UserDraft { UserName = "lin", Email = "lin@example.com", DisplayName = "林舟", Roles = ["author"] }, "Old-Pass-2026", Ct);
        Assert.False(created.Vetoed, string.Join("；", created.Messages));
        var id = created.User!.Id;

        Assert.Null(await users.CreatePasswordResetTokenAsync(987654, Ct));
        var token = (await users.CreatePasswordResetTokenAsync(id, Ct))!;
        Assert.NotEmpty(token);

        var bad = await users.ResetPasswordAsync(id, "not-a-token", "New-Pass-2026", Ct);
        Assert.True(bad.Vetoed);
        Assert.Contains("这个链接已失效", bad.Messages[0], StringComparison.Ordinal);
        var weak = await users.ResetPasswordAsync(id, token, "short", Ct);
        Assert.True(weak.Vetoed);

        var ok = await users.ResetPasswordAsync(id, token, "New-Pass-2026", Ct);
        Assert.False(ok.Vetoed, string.Join("；", ok.Messages));
        Assert.NotNull(await users.CheckPasswordAsync("lin", "New-Pass-2026", Ct));
        Assert.Null(await users.CheckPasswordAsync("lin", "Old-Pass-2026", Ct));
        // 令牌只能用一次
        Assert.True((await users.ResetPasswordAsync(id, token, "Third-Pass-2026", Ct)).Vetoed);
        var changed = Assert.Single(factory.Recorder.Events, static e => e.StartsWith("password-changed:", StringComparison.Ordinal));
        Assert.Equal("password-changed:lin:reset", changed);
    }

    private sealed class FailingTransport : IMailTransport
    {
        public string Name => "fail";

        public bool IsConfigured => true;

        public Task DeliverAsync(MailMessage message, CancellationToken cancellationToken = default) => throw new IOException("连不上");
    }

    private sealed class RecordingHooks : IHooks
    {
        public List<object> Events { get; } = [];

        public ValueTask DoAsync<TArgs>(ActionHook<TArgs> hook, TArgs args, CancellationToken cancellationToken = default)
        {
            Events.Add(args!);
            return ValueTask.CompletedTask;
        }

        public TValue Apply<TValue, TArgs>(FilterHook<TValue, TArgs> hook, TValue value, TArgs args) => value;

        public ValueTask<TValue> ApplyAsync<TValue, TArgs>(AsyncFilterHook<TValue, TArgs> hook, TValue value, TArgs args, CancellationToken cancellationToken = default) => ValueTask.FromResult(value);

        public ValueTask<Takeover<TResult>> TakeoverAsync<TArgs, TResult>(TakeoverHook<TArgs, TResult> hook, TArgs args, CancellationToken cancellationToken = default) => ValueTask.FromResult<Takeover<TResult>>(default);

        public bool HasHandlers(HookKey hook) => false;
    }
}

/// <summary>测试插件：改主题、按主题取消、记密码钩子。</summary>
public sealed class MailHookPlugin : Plugin
{
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Hooks.Filter(MailHooks.Sending, static (value, original) => original.Subject == "别发" ? null : value is null ? null : value with { Subject = "[改过] " + value.Subject }, id: "subject");
        shell.Hooks.On(UserHooks.PasswordChanged, static (args, context) =>
        {
            context.Services.GetRequiredService<Recorder>().Add($"password-changed:{args.User.UserName}:{(args.ByReset ? "reset" : "set")}");
            return ValueTask.CompletedTask;
        }, id: "record");
    }
}
