using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NetPress.Jobs;
using NetPress.Mail;
using NetPress.Modules.Posts;
using NetPress.Plugins.Mailer;
using NetPress.Plugins.Mailer.Data;
using NetPress.Plugins.Mailer.Providers;
using NetPress.Sites;

namespace NetPress.Contents.Tests;

/// <summary>
/// 邮件插件综合场景测试（遵循「一个站点一条场景」）：
/// 覆盖 7 家服务商协议/保留头过滤/阿里云官方向量签名、主备故障转移（含超时切换与 422/406 永久拒收不切换）、
/// 精确与域名发件匹配路由优先级、强制发件人优先级、凭据与端点绑定、配置快照隔离与乐观锁、
/// 敏感账户邮件正文保护、队列入队→投递→失败日志全生命周期关联、完整重发恢复、即时测试与定时清理。
/// </summary>
public sealed class MailerScenarioTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 七家服务商分发主备转移发件策略日志重发与清理全流程()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
        var fakeHttp = new FakeMailerHttpSender();
        var fakeSmtp = new FakeMailerSmtpSender();

        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(MailerPlugin)],
            configure: null,
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: services => services.AddSingleton<TimeProvider>(clock));

        // 1. 核对插件已替换 IMailTransport，且在未添加自定义通道前优雅回退到宿主默认投递目录（PickupDirectory）
        var transport = site.Shell.Services.GetRequiredService<IMailTransport>();
        Assert.IsType<MailerTransport>(transport);
        Assert.True(transport.IsConfigured);
        Assert.Equal("pickup", transport.Name);

        await using (var scope = site.CreateScope())
        {
            var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();
            var queued = await mailer.SendAsync(new MailMessage
            {
                To = [new MailAddress("host-fallback@example.com")],
                Subject = "宿主回退验证",
                TextBody = "未建通道前走宿主默认传输。",
                Kind = "host-test",
            }, Ct);
            Assert.True(queued.Queued);
            Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
            Assert.Single(Directory.GetFiles(site.MailDirectory!, "*.eml"));
        }

        // 2. 用测试双替身验证全部 7 家内置服务商的请求构造、保留头过滤、MIME 显式信封与阿里云官方签名向量
        var dispatcher = new MailerProviderDispatcher(fakeSmtp, fakeHttp, clock);
        var sampleMsg = new MailMessage
        {
            From = new MailAddress("noreply@demo.example", "Demo Site"),
            To = [new MailAddress("user@example.com", "Alice")],
            Cc = [new MailAddress("cc@example.com", "Bob")],
            Bcc = [new MailAddress("bcc@example.com")],
            ReplyTo = new MailAddress("reply@demo.example", "Support Team"),
            Subject = "测试主题",
            TextBody = "纯文本正文",
            HtmlBody = "<p>HTML 正文</p>",
            Kind = "verify",
            Headers = new Dictionary<string, string>
            {
                ["X-Custom"] = "ok",
                ["From"] = "evil@attacker.example",
                ["Sender"] = "spoof@attacker.example",
                ["Resent-To"] = "hijack@attacker.example",
            },
        };

        // SMTP MIME 与显式信封核验：保留头（From / Sender / Resent-To）必须被过滤，仅 X-Custom 保留
        var mime = MailKitSmtpSender.BuildMime(sampleMsg);
        var (envSender, envRecipients) = MailKitSmtpSender.BuildEnvelope(sampleMsg);
        Assert.Equal("noreply@demo.example", envSender.Address);
        Assert.Equal(["user@example.com", "cc@example.com", "bcc@example.com"], envRecipients.Select(static r => r.Address).ToArray());
        Assert.Equal("ok", mime.Headers["X-Custom"]);
        Assert.Null(mime.Headers["Sender"]);
        Assert.Null(mime.Headers["Resent-To"]);
        Assert.Single(mime.From);

        var smtpConn = new MailerConnection { Id = "c-smtp", Name = "Main SMTP", Provider = MailerIds.Providers.Smtp, SmtpHost = "smtp.example.com", SmtpPort = 587, SmtpUserName = "u" };
        Assert.Equal("<smtp-msg-1@example.com>", await dispatcher.SendAsync(smtpConn, "smtp-pass", sampleMsg, cancellationToken: Ct));
        Assert.Single(fakeSmtp.Sent);

        // Resend：校验 Bearer 认证、自定义头放行、保留头过滤与幂等键
        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.OK, """{"id":"re_123"}""", new Dictionary<string, string>());
        var resendConn = new MailerConnection { Id = "c-resend", Name = "Resend", Provider = MailerIds.Providers.Resend };
        Assert.Equal("re_123", await dispatcher.SendAsync(resendConn, "re_key", sampleMsg, idempotencyKey: "job-100", cancellationToken: Ct));
        Assert.Equal("https://api.resend.com/emails", fakeHttp.LastUrl);
        Assert.Equal("Bearer re_key", fakeHttp.LastAuth);
        Assert.Equal("job-100", fakeHttp.LastHeaders["Idempotency-Key"]);
        Assert.Contains("\"X-Custom\":\"ok\"", fakeHttp.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", fakeHttp.LastBody, StringComparison.Ordinal);

        // Postmark
        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.OK, """{"MessageID":"pm-456"}""", new Dictionary<string, string>());
        var pmConn = new MailerConnection { Id = "c-pm", Name = "Postmark", Provider = MailerIds.Providers.Postmark, ApiAccountId = "transactional" };
        Assert.Equal("pm-456", await dispatcher.SendAsync(pmConn, "pm_tok", sampleMsg, cancellationToken: Ct));
        Assert.Equal("https://api.postmarkapp.com/email", fakeHttp.LastUrl);
        Assert.Equal("pm_tok", fakeHttp.LastHeaders["X-Postmark-Server-Token"]);
        Assert.Contains("\"MessageStream\":\"transactional\"", fakeHttp.LastBody, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker.example", fakeHttp.LastBody, StringComparison.Ordinal);

        // Brevo
        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.Created, """{"messageId":"<brevo-789>"}""", new Dictionary<string, string>());
        var brevoConn = new MailerConnection { Id = "c-brevo", Name = "Brevo", Provider = MailerIds.Providers.Brevo };
        Assert.Equal("<brevo-789>", await dispatcher.SendAsync(brevoConn, "xkeysib-1", sampleMsg, cancellationToken: Ct));
        Assert.Equal("https://api.brevo.com/v3/smtp/email", fakeHttp.LastUrl);
        Assert.Equal("xkeysib-1", fakeHttp.LastHeaders["api-key"]);
        Assert.Contains("\"htmlContent\"", fakeHttp.LastBody, StringComparison.Ordinal);

        // SendGrid
        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.Accepted, "", new Dictionary<string, string> { ["X-Message-Id"] = "sg-001" });
        var sgConn = new MailerConnection { Id = "c-sg", Name = "SendGrid", Provider = MailerIds.Providers.SendGrid };
        Assert.Equal("sg-001", await dispatcher.SendAsync(sgConn, "SG.key", sampleMsg, cancellationToken: Ct));
        Assert.Equal("https://api.sendgrid.com/v3/mail/send", fakeHttp.LastUrl);
        Assert.Equal("Bearer SG.key", fakeHttp.LastAuth);

        // Mailgun US & EU
        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.OK, """{"id":"<mg-us@mg.demo.example>"}""", new Dictionary<string, string>());
        var mgUsConn = new MailerConnection { Id = "c-mg-us", Name = "Mailgun US", Provider = MailerIds.Providers.Mailgun, ApiDomain = "mg.demo.example", ApiRegion = "us" };
        Assert.Equal("<mg-us@mg.demo.example>", await dispatcher.SendAsync(mgUsConn, "mg-key", sampleMsg, cancellationToken: Ct));
        Assert.Equal("https://api.mailgun.net/v3/mg.demo.example/messages", fakeHttp.LastUrl);

        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.OK, """{"id":"<mg-eu@mg.demo.example>"}""", new Dictionary<string, string>());
        var mgEuConn = new MailerConnection { Id = "c-mg-eu", Name = "Mailgun EU", Provider = MailerIds.Providers.Mailgun, ApiDomain = "mg.demo.example", ApiRegion = "eu" };
        Assert.Equal("<mg-eu@mg.demo.example>", await dispatcher.SendAsync(mgEuConn, "mg-key", sampleMsg, cancellationToken: Ct));
        Assert.Equal("https://api.eu.mailgun.net/v3/mg.demo.example/messages", fakeHttp.LastUrl);
        Assert.DoesNotContain("attacker.example", fakeHttp.LastBody, StringComparison.Ordinal);

        // 阿里云 DirectMail：校验官方 RPC 1.0 HMAC-SHA1 标准文档固定向量、显式 ReplyAddress 映射，以及含 Cc/Bcc 时拒绝而非静默丢失
        var aliyunDocVector = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["AccessKeyId"] = "testid",
            ["Action"] = "DescribeRegions",
            ["Format"] = "XML",
            ["SignatureMethod"] = "HMAC-SHA1",
            ["SignatureNonce"] = "3ee8c1b8-83d3-44af-a94f-4e0ad82fd6cf",
            ["SignatureVersion"] = "1.0",
            ["Timestamp"] = "2016-02-23T12:46:24Z",
            ["Version"] = "2014-05-26",
        };
        Assert.Equal("OLeaidS1JvxuMvnyHOwuJ+uX5qY=", MailerProviderDispatcher.ComputeAliyunSignature(aliyunDocVector, "testsecret", "GET"));

        var aliConn = new MailerConnection { Id = "c-ali", Name = "Aliyun", Provider = MailerIds.Providers.AliyunDm, ApiAccountId = "LTAI_TEST", ApiRegion = "cn-hangzhou" };
        // 带 Cc/Bcc 的邮件不得静默丢弃收件人，应抛可切换异常
        var aliCcEx = await Assert.ThrowsAsync<MailerProviderException>(() => dispatcher.SendAsync(aliConn, "ALI_SECRET", sampleMsg, cancellationToken: Ct));
        Assert.False(aliCcEx.IsPermanentRecipientError);

        // 无 Cc/Bcc 时正常发送，且显式 ReplyTo 映射为 ReplyAddress + ReplyAddressAlias（ReplyToAddress=false）
        fakeHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.OK, """{"EnvId":"ali-env-99","RequestId":"req-1"}""", new Dictionary<string, string>());
        var aliSingleMsg = sampleMsg with { Cc = null, Bcc = null };
        Assert.Equal("ali-env-99", await dispatcher.SendAsync(aliConn, "ALI_SECRET", aliSingleMsg, cancellationToken: Ct));
        Assert.Equal("https://dm.aliyuncs.com/", fakeHttp.LastUrl);
        Assert.Contains("ReplyToAddress=false", fakeHttp.LastBody, StringComparison.Ordinal);
        Assert.Contains("ReplyAddress=reply%40demo.example", fakeHttp.LastBody, StringComparison.Ordinal);
        Assert.Contains("ReplyAddressAlias=Support+Team", fakeHttp.LastBody, StringComparison.Ordinal);

        // 3. 在真实站点里配置主通道 + 备用通道 + 精确/域名两条发件匹配路由，并验证凭据绑定、快照隔离与乐观锁
        await using var customFactory = new SiteFactory();
        var liveHttp = new FakeMailerHttpSender();
        var liveSmtp = new FakeMailerSmtpSender();
        var liveConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        await using var liveSite = await customFactory.CreateAsync(
            [typeof(PostsPlugin), typeof(MailerPlugin)],
            configure: kernel => kernel.ConfigureShell(o =>
            {
                o.ForwardedServices.Add(typeof(IConfiguration));
                o.ForwardedServices.Add(typeof(IMailerHttpSender));
                o.ForwardedServices.Add(typeof(IMailerSmtpSender));
            }),
            theme: null,
            themesPath: null,
            install: true,
            cancellationToken: Ct,
            hostServices: services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IConfiguration>(liveConfig);
                services.AddSingleton(new MailOptions());
                services.AddSingleton<IMailerHttpSender>(liveHttp);
                services.AddSingleton<IMailerSmtpSender>(liveSmtp);
            });

        var liveUsers = await TestUsers.CreateAsync(liveSite, Ct);
        var unconfiguredTestRes = await ApiClient.SendAsync(liveSite, "POST", "/api/netpress.mailer/v1/test",
            new { toEmail = "ops@example.com" }, liveUsers.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, unconfiguredTestRes.StatusCode);
        var unconfiguredTestJson = ApiClient.Json(unconfiguredTestRes);
        Assert.False(unconfiguredTestJson.GetProperty("ok").GetBoolean());
        Assert.Equal("none", unconfiguredTestJson.GetProperty("provider").GetString());
        Assert.Equal("0", unconfiguredTestRes.Headers["X-NetPress-Long-Op"].ToString());

        string primaryId;
        string fallbackId;
        string domainRouteId;
        string exactRouteId;
        await using (var scope = liveSite.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<MailerSettingsStore>();
            var state = scope.ServiceProvider.GetRequiredService<MailerRuntimeState>();

            var (_, c1) = await store.UpsertConnectionAsync(null, new MailerConnectionUpsertRequest
            {
                Name = "主通道 Resend",
                Provider = MailerIds.Providers.Resend,
                Enabled = true,
                SetAsPrimary = true,
                FromEmail = "primary@demo.example",
                Secret = "re_live_secret",
            }, cancellationToken: Ct);
            primaryId = c1.Id;

            var (_, c2) = await store.UpsertConnectionAsync(null, new MailerConnectionUpsertRequest
            {
                Name = "备用 SMTP",
                Provider = MailerIds.Providers.Smtp,
                Enabled = true,
                SetAsFallback = true,
                SmtpHost = "smtp.backup.example",
                SmtpPort = 587,
                SmtpAuth = true,
                SmtpUserName = "backup@demo.example",
                Secret = "backup_secret",
                FromEmail = "backup@demo.example",
                FromName = "Backup Sender",
            }, cancellationToken: Ct);
            fallbackId = c2.Id;

            // 先加域名匹配，再加精确邮箱匹配，验证精确匹配始终优先于域名匹配
            var (_, c3) = await store.UpsertConnectionAsync(null, new MailerConnectionUpsertRequest
            {
                Name = "域名路由 Brevo",
                Provider = MailerIds.Providers.Brevo,
                Enabled = true,
                SenderMatch = "@alerts.demo.example",
                Secret = "brevo_secret",
            }, cancellationToken: Ct);
            domainRouteId = c3.Id;

            var (_, c4) = await store.UpsertConnectionAsync(null, new MailerConnectionUpsertRequest
            {
                Name = "精确路由 Postmark",
                Provider = MailerIds.Providers.Postmark,
                Enabled = true,
                SenderMatch = "pager@alerts.demo.example",
                Secret = "pm_exact_secret",
            }, cancellationToken: Ct);
            exactRouteId = c4.Id;

            // 凭据绑定检查：切换已有连接的服务商或 SMTP 主机而不提供新密钥必须被拒绝（绝不把旧密钥转给新端点）
            var beforeVersion = (await store.ReadAsync(Ct)).Version;
            await Assert.ThrowsAsync<InvalidDataException>(() => store.UpsertConnectionAsync(primaryId, new MailerConnectionUpsertRequest
            {
                ExpectedVersion = beforeVersion,
                Name = "主通道切 Brevo",
                Provider = MailerIds.Providers.Brevo,
                Enabled = true,
                Secret = null,
            }, cancellationToken: Ct));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.UpsertConnectionAsync(fallbackId, new MailerConnectionUpsertRequest
            {
                ExpectedVersion = beforeVersion,
                Name = "备用换主机",
                Provider = MailerIds.Providers.Smtp,
                Enabled = true,
                SmtpHost = "evil.smtp.example",
                SmtpPort = 587,
                SmtpAuth = true,
                SmtpUserName = "backup@demo.example",
                Secret = null,
            }, cancellationToken: Ct));
            // 乐观锁版本不匹配应抛冲突异常
            await Assert.ThrowsAsync<MailerConflictException>(() => store.UpsertConnectionAsync(primaryId, new MailerConnectionUpsertRequest
            {
                ExpectedVersion = beforeVersion - 1,
                Name = "过期版本写入",
                Provider = MailerIds.Providers.Resend,
                Enabled = true,
            }, cancellationToken: Ct));

            // 快照隔离验证：非法全局更新抛异常后，内存热快照不得被前半段已改字段污染
            var snapBefore = state.Current.DefaultFromEmail;
            await Assert.ThrowsAsync<InvalidDataException>(() => store.UpdateGlobalAsync(new MailerSettingsUpdateRequest
            {
                Version = beforeVersion,
                DefaultFromEmail = "polluted@demo.example",
                LogRetentionDays = 99999,
            }, cancellationToken: Ct));
            Assert.Equal(snapBefore, state.Current.DefaultFromEmail);

            // 校验视图绝不回传明文密钥
            var current = await store.ReadAsync(Ct);
            var view = store.ToView(current, canManage: true, hostConfigured: true, "pickup", "mailer (resend)");
            Assert.Equal(4, view.Connections.Count);
            Assert.All(view.Connections, static c => Assert.True(c.HasSecret));
            Assert.Equal(primaryId, view.PrimaryConnectionId);
            Assert.Equal(fallbackId, view.FallbackConnectionId);

            // 开启全局默认发件人与强制显示名（先不强制邮箱，便于真实队列测试精确/域名发件匹配路由）
            var updated = await store.UpdateGlobalAsync(new MailerSettingsUpdateRequest
            {
                Version = current.Version,
                DefaultFromEmail = "forced@demo.example",
                DefaultFromName = "NetPress 通知",
                ForceFromEmail = false,
                ForceFromName = true,
                DefaultReplyTo = "support@demo.example",
                EnableLogging = true,
                StoreBodyInLogs = true,
                LogRetentionDays = 7,
            }, cancellationToken: Ct);
            Assert.NotNull(updated);
        }

        // 4. 真实入队测试发件匹配优先级：精确邮箱 pager@alerts.demo.example 命中 Postmark（胜过先创建的 @alerts.demo.example Brevo）
        liveHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.OK, """{"MessageID":"pm-exact-1"}""", new Dictionary<string, string>());
        long exactJobId;
        await using (var scope = liveSite.CreateScope())
        {
            var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();
            var sendRes = await mailer.SendAsync(new MailMessage
            {
                To = [new MailAddress("oncall@example.com", "值班")],
                Cc = [new MailAddress("lead@example.com", "主管")],
                Bcc = [new MailAddress("audit@example.com")],
                From = new MailAddress("pager@alerts.demo.example", "原显示名"),
                ReplyTo = new MailAddress("ops@demo.example", "运维台"),
                Subject = "严重告警",
                TextBody = "磁盘告警正文",
                HtmlBody = "<p>磁盘告警正文</p>",
                Kind = "alert",
                Headers = new Dictionary<string, string> { ["X-Alert-Id"] = "A-42", ["From"] = "blocked@evil.test" },
            }, Ct);
            Assert.True(sendRes.Queued);
            exactJobId = sendRes.JobId!.Value;
        }

        Assert.Equal(1, await liveSite.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        await using (var scope = liveSite.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MailerDbContext>();
            var exactRow = await db.Logs.AsNoTracking().SingleAsync(r => r.JobId == exactJobId, Ct);
            Assert.Equal(MailerIds.LogStatuses.Sent, exactRow.Status);
            Assert.Equal(MailerIds.Providers.Postmark, exactRow.Provider);
            Assert.Equal("精确路由 Postmark", exactRow.ConnectionName);
            Assert.Equal("pm-exact-1", exactRow.ProviderMessageId);
            Assert.Equal("pager@alerts.demo.example", exactRow.FromAddress);
            Assert.Equal("NetPress 通知", exactRow.FromName); // ForceFromName 生效

            // 校验完整重发恢复（Cc / Bcc / ReplyTo 显示名 / 安全过滤后的 Headers）
            var restored = MailerLogService.RestoreMessage(exactRow);
            Assert.NotNull(restored);
            Assert.Equal("严重告警", restored.Subject);
            Assert.Equal("lead@example.com", Assert.Single(restored.Cc!).Address);
            Assert.Equal("audit@example.com", Assert.Single(restored.Bcc!).Address);
            Assert.Equal("ops@demo.example", restored.ReplyTo!.Address);
            Assert.Equal("运维台", restored.ReplyTo.Name);
            Assert.Equal("A-42", restored.Headers!["X-Alert-Id"]);
            Assert.False(restored.Headers.ContainsKey("From"));
        }

        // 5. 开启强制发件邮箱：验证主通道超时（TimeoutException）自动切备用 SMTP，且备用通道不得覆盖 ForceFromEmail/ForceFromName
        await using (var scope = liveSite.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<MailerSettingsStore>();
            var cur = await store.ReadAsync(Ct);
            await store.UpdateGlobalAsync(new MailerSettingsUpdateRequest
            {
                Version = cur.Version,
                ForceFromEmail = true,
                ForceFromName = true,
            }, cancellationToken: Ct);
        }

        liveHttp.NextException = new TimeoutException("主通道连接超时");
        long timeoutFailoverJobId;
        await using (var scope = liveSite.CreateScope())
        {
            var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();
            var res = await mailer.SendAsync(new MailMessage
            {
                To = [new MailAddress("failover@example.com")],
                Subject = "超时主备切换验证",
                TextBody = "包含一次性重置令牌 https://demo.example/reset?t=secret-token",
                Kind = "password-reset",
            }, Ct);
            Assert.True(res.Queued);
            timeoutFailoverJobId = res.JobId!.Value;
        }

        Assert.Equal(1, await liveSite.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        await using (var scope = liveSite.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MailerDbContext>();
            var fbRow = await db.Logs.AsNoTracking().SingleAsync(r => r.JobId == timeoutFailoverJobId, Ct);
            Assert.Equal(MailerIds.LogStatuses.Sent, fbRow.Status);
            Assert.Equal(MailerIds.Providers.Smtp, fbRow.Provider);
            Assert.Equal("备用 SMTP", fbRow.ConnectionName);
            Assert.True(fbRow.FallbackUsed);
            // 强制发件人优先级验证：备用通道的 backup@demo.example / Backup Sender 不得覆盖 ForceFrom
            var lastSmtp = liveSmtp.Sent[^1].Message;
            Assert.Equal("forced@demo.example", lastSmtp.From!.Address);
            Assert.Equal("NetPress 通知", lastSmtp.From.Name);
            Assert.Equal("forced@demo.example", fbRow.FromAddress);
            Assert.Equal("NetPress 通知", fbRow.FromName);
            // 敏感账户邮件保护验证：password-reset 强制不落库正文且禁止重发
            Assert.Null(fbRow.TextBody);
            Assert.Null(fbRow.HtmlBody);
            Assert.Null(MailerLogService.RestoreMessage(fbRow));
            Assert.False(MailerLogService.ToListItem(fbRow).CanResend);
        }

        // 6. 永久收件人拒收（HTTP 422）不得绕过抑制切备用通道，且失败日志必须精确记录实际尝试通道而非默认主通道
        liveHttp.NextException = null;
        liveHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.UnprocessableEntity, """{"message":"Recipient inactive"}""", new Dictionary<string, string>());
        var smtpCountBeforePermanentErr = liveSmtp.Sent.Count;
        long permFailJobId;
        await using (var scope = liveSite.CreateScope())
        {
            var mailer = scope.ServiceProvider.GetRequiredService<IMailer>();
            var res = await mailer.SendAsync(new MailMessage
            {
                To = [new MailAddress("bounced@example.com")],
                Subject = "永久拒收验证",
                TextBody = "不应切备用",
                Kind = "notice",
            }, Ct);
            Assert.True(res.Queued);
            permFailJobId = res.JobId!.Value;
        }

        await liveSite.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct);
        Assert.Equal(smtpCountBeforePermanentErr, liveSmtp.Sent.Count); // 绝未切备用 SMTP
        await using (var scope = liveSite.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MailerDbContext>();
            var failedRow = await db.Logs.AsNoTracking().SingleAsync(r => r.JobId == permFailJobId, Ct);
            Assert.Equal(MailerIds.LogStatuses.Retrying, failedRow.Status);
            Assert.Equal(MailerIds.Providers.Resend, failedRow.Provider);
            Assert.Equal("主通道 Resend", failedRow.ConnectionName);
            Assert.Contains("422", failedRow.ErrorMessage, StringComparison.Ordinal);
        }

        // 7. 即时测试发信（指定域名路由通道）与定时日志清理验证
        liveHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.Created, """{"messageId":"<brevo-test-1>"}""", new Dictionary<string, string>());
        await using (var scope = liveSite.CreateScope())
        {
            var mt = scope.ServiceProvider.GetRequiredService<MailerTransport>();
            var testRes = await mt.SendDirectTestAsync(
                new MailerTestRequest { ToEmail = "ops@example.com", ConnectionId = domainRouteId, IsHtml = true, Subject = "通道测试" },
                scope.ServiceProvider.GetRequiredService<ISiteInfo>(),
                scope.ServiceProvider.GetRequiredService<MailerSettingsStore>(),
                scope.ServiceProvider.GetRequiredService<MailerLogService>(),
                cancellationToken: Ct);
            Assert.True(testRes.Ok, testRes.Error);
            Assert.Equal(MailerIds.Providers.Brevo, testRes.Provider);
            Assert.Equal("<brevo-test-1>", testRes.ProviderMessageId);
        }

        liveHttp.NextResponse = new MailerHttpResponse(HttpStatusCode.Created, """{"messageId":"<brevo-api-test-1>"}""", new Dictionary<string, string>());
        var apiTestRes = await ApiClient.SendAsync(liveSite, "POST", "/api/netpress.mailer/v1/test",
            new { toEmail = "ops@example.com", connectionId = domainRouteId, isHtml = true, subject = "API 测试" },
            liveUsers.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, apiTestRes.StatusCode);
        Assert.True(ApiClient.Json(apiTestRes).GetProperty("ok").GetBoolean());
        Assert.Equal("1", apiTestRes.Headers["X-NetPress-Long-Op"].ToString());

        // 含换行符的 Brevo 部署密钥会在请求头构造阶段本地失败，未触达底层发送器，必须回落为 0
        liveConfig[$"Mailer:Connections:{domainRouteId}:Secret"] = "bad\nbrevo-secret";
        var httpCallsBefore = liveHttp.SendCount;
        var badHeaderTestRes = await ApiClient.SendAsync(liveSite, "POST", "/api/netpress.mailer/v1/test",
            new { toEmail = "ops@example.com", connectionId = domainRouteId, isHtml = true, subject = "Bad Header Test" },
            liveUsers.Admin, cancellationToken: Ct);
        liveConfig[$"Mailer:Connections:{domainRouteId}:Secret"] = null;
        Assert.Equal(StatusCodes.Status200OK, badHeaderTestRes.StatusCode);
        Assert.False(ApiClient.Json(badHeaderTestRes).GetProperty("ok").GetBoolean());
        Assert.Equal("0", badHeaderTestRes.Headers["X-NetPress-Long-Op"].ToString());
        Assert.Equal(httpCallsBefore, liveHttp.SendCount);

        // 时间前进 10 天（> 7 天保留期）执行清理任务，应清空过期日志
        clock.Advance(TimeSpan.FromDays(10));
        await using (var scope = liveSite.CreateScope())
        {
            var cleanup = scope.ServiceProvider.GetRequiredService<MailerCleanupJob>();
            await cleanup.RunAsync(new JobContext
            {
                Job = new Job
                {
                    Id = 1,
                    PluginId = MailerIds.Plugin,
                    Type = MailerIds.CleanupJob,
                    Status = JobStatus.Running,
                    RunAt = clock.GetUtcNow(),
                    CreatedAt = clock.GetUtcNow(),
                },
                Services = scope.ServiceProvider,
                Attempt = 1,
                CancellationToken = Ct,
            });
            var db = scope.ServiceProvider.GetRequiredService<MailerDbContext>();
            Assert.Equal(0, await db.Logs.CountAsync(Ct));
        }

        Assert.NotEmpty(exactRouteId);
    }

    private sealed class FakeMailerHttpSender : IMailerHttpSender
    {
        public MailerHttpResponse NextResponse { get; set; } = new(HttpStatusCode.OK, "{}", new Dictionary<string, string>());
        public Exception? NextException { get; set; }
        public int SendCount { get; private set; }
        public string LastUrl { get; private set; } = "";
        public string LastAuth { get; private set; } = "";
        public string LastBody { get; private set; } = "";
        public Dictionary<string, string> LastHeaders { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

        public async Task<MailerHttpResponse> SendAsync(HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            SendCount++;
            LastUrl = request.RequestUri?.ToString() ?? "";
            LastAuth = request.Headers.Authorization?.ToString() ?? "";
            LastHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers)
            {
                LastHeaders[h.Key] = string.Join(", ", h.Value);
            }

            LastBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            if (NextException is { } ex)
            {
                throw ex;
            }

            return NextResponse;
        }
    }

    private sealed class FakeMailerSmtpSender : IMailerSmtpSender
    {
        private int _seq;
        public List<(MailerConnection Connection, MailMessage Message)> Sent { get; } = [];

        public Task<string?> SendAsync(MailerConnection connection, string? password, MailMessage message, CancellationToken cancellationToken)
        {
            Sent.Add((connection, message));
            var n = Interlocked.Increment(ref _seq);
            return Task.FromResult<string?>($"<smtp-msg-{n}@example.com>");
        }
    }
}
