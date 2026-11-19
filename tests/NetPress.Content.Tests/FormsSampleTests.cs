using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Documents;
using NetPress.Jobs;
using NetPress.Mail;
using NetPress.Samples.Forms;
using NetPress.Settings;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>整站走真实表单与防伪流程，检查文档持久化和本地邮件投递。</summary>
public sealed partial class FormsSampleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 匿名联系表单拒绝伪造与非法字段并保存排队重建保留()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(FormsPlugin)], cancellationToken: Ct);
        await site.Services.GetRequiredService<IGeneralSettings>().SaveAsync(new GeneralSettings { AdminEmail = "admin@example.test" }, Ct);
        var (token, cookie) = await GetFormAsync(site);
        var fields = Fields(token);
        var headers = ApiClient.Headers(("Cookie", cookie));

        fields.Remove("__RequestVerificationToken");
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.FormAsync(site, FormsPlugin.ContactPath, fields, headers, Ct)).StatusCode);
        fields["__RequestVerificationToken"] = "forged";
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.FormAsync(site, FormsPlugin.ContactPath, fields, headers, Ct)).StatusCode);

        fields["__RequestVerificationToken"] = token;
        Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.SendAsync(site, "POST", FormsPlugin.ContactPath,
            new { name = "Reader", email = "reader@example.test", message = "JSON is not a form" },
            headers: ApiClient.Headers(("Cookie", cookie), ("X-CSRF-Token", token)), cancellationToken: Ct)).StatusCode);
        foreach (var (field, value) in new (string, string)[]
        {
            ("name", " "), ("name", new string('n', 101)),
            ("email", ""), ("email", "invalid"), ("email", "reader@example.test\r\nBcc: other@example.test"),
            ("email", new string('a', 243) + "@example.test"),
            ("message", ""), ("message", new string('m', 4001)),
        })
        {
            var invalid = new Dictionary<string, string>(fields, StringComparer.Ordinal) { [field] = value };
            Assert.Equal(StatusCodes.Status400BadRequest, (await ApiClient.FormAsync(site, FormsPlugin.ContactPath, invalid, headers, Ct)).StatusCode);
        }

        Assert.Equal(0, await site.Services.GetRequiredService<IDocumentStore<ContactSubmission>>().CountAsync(FormsPlugin.SubmissionCollection, cancellationToken: Ct));
        Assert.Empty((await site.Services.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = MailJobs.Send }, Ct)).Items);

        // 请求者加的 to 字段不能改变固定管理员收件人。
        fields["to"] = "attacker@example.test";
        var response = await ApiClient.FormAsync(site, FormsPlugin.ContactPath, fields, headers, Ct);
        Assert.Equal(StatusCodes.Status202Accepted, response.StatusCode);
        var receipt = ApiClient.Json(response);
        var id = receipt.GetProperty("id").GetString()!;
        Assert.True(Guid.TryParseExact(id, "N", out _));
        Assert.True(receipt.GetProperty("notificationQueued").GetBoolean());
        var store = site.Services.GetRequiredService<IDocumentStore<ContactSubmission>>();
        var saved = (await store.GetAsync(FormsPlugin.SubmissionCollection, id, Ct))!;
        Assert.Equal(fields["name"], saved.Name);
        Assert.Equal(fields["email"], saved.Email);
        Assert.Equal(fields["message"], saved.Message);
        Assert.Equal(factory.Fixture.Clock.GetUtcNow(), saved.SubmittedAt);
        Assert.Equal(id, Assert.Single(await store.QueryAsync(FormsPlugin.SubmissionCollection,
            new DocumentQuery { Field = FormsPlugin.EmailIndex, EqualTo = fields["email"] }, Ct)).Key);

        var job = Assert.Single((await site.Services.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = MailJobs.Send }, Ct)).Items);
        Assert.Equal(JobStatus.Pending, job.Status);
        Assert.Equal("sample-contact", job.Payload.GetProperty("kind").GetString());
        Assert.Equal("admin@example.test", job.Payload.GetProperty("to")[0].GetProperty("address").GetString());
        Assert.Equal(fields["email"], job.Payload.GetProperty("replyTo").GetProperty("address").GetString());
        Assert.EndsWith(fields["message"], job.Payload.GetProperty("textBody").GetString(), StringComparison.Ordinal);
        Assert.True(!job.Payload.TryGetProperty("htmlBody", out var html) || html.ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.Equal(1, await site.Shell.Services.GetRequiredService<IJobRunner>().RunPendingAsync(cancellationToken: Ct));
        var eml = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(site.MailDirectory!, "*.eml")), Ct);
        Assert.Contains("To: admin@example.test", eml, StringComparison.Ordinal);
        Assert.Contains("Reply-To: reader@example.test", eml, StringComparison.Ordinal);
        Assert.Contains("X-NetPress-Mail: sample-contact", eml, StringComparison.Ordinal);
        Assert.DoesNotContain("attacker@example.test", eml, StringComparison.Ordinal);

        var oldShell = site.Shell;
        await site.ReloadAsync([typeof(FormsPlugin)], Ct);
        Assert.NotSame(oldShell, site.Shell);
        Assert.Equal(saved.Message, (await site.Services.GetRequiredService<IDocumentStore<ContactSubmission>>().GetAsync(FormsPlugin.SubmissionCollection, id, Ct))!.Message);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.GetAsync(site, FormsPlugin.ContactPath + "/" + id, cancellationToken: Ct)).StatusCode);

        // 管理员邮箱未配置时仍接收并保存，邮件不排队。
        await site.Services.GetRequiredService<IGeneralSettings>().SaveAsync(new GeneralSettings(), Ct);
        (token, cookie) = await GetFormAsync(site);
        var withoutRecipient = await ApiClient.FormAsync(site, FormsPlugin.ContactPath, Fields(token), ApiClient.Headers(("Cookie", cookie)), Ct);
        Assert.Equal(StatusCodes.Status202Accepted, withoutRecipient.StatusCode);
        var second = ApiClient.Json(withoutRecipient);
        Assert.False(second.GetProperty("notificationQueued").GetBoolean());
        Assert.NotEqual(id, second.GetProperty("id").GetString());
        Assert.NotNull(await site.Services.GetRequiredService<IDocumentStore<ContactSubmission>>().GetAsync(FormsPlugin.SubmissionCollection, second.GetProperty("id").GetString()!, Ct));
        Assert.Single((await site.Services.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = MailJobs.Send }, Ct)).Items);
    }

    [Fact]
    public async Task 未配置邮件传输仍保存联系表单并返回未排队()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(FormsPlugin)], configure: null, theme: null, themesPath: null,
            install: true, cancellationToken: Ct, hostServices: static services => services.AddSingleton(new MailOptions()));
        await site.Services.GetRequiredService<IGeneralSettings>().SaveAsync(new GeneralSettings { AdminEmail = "admin@example.test" }, Ct);
        var (token, cookie) = await GetFormAsync(site);
        var response = await ApiClient.FormAsync(site, FormsPlugin.ContactPath, Fields(token), ApiClient.Headers(("Cookie", cookie)), Ct);
        Assert.Equal(StatusCodes.Status202Accepted, response.StatusCode);
        var receipt = ApiClient.Json(response);
        Assert.False(receipt.GetProperty("notificationQueued").GetBoolean());
        Assert.NotNull(await site.Services.GetRequiredService<IDocumentStore<ContactSubmission>>().GetAsync(FormsPlugin.SubmissionCollection, receipt.GetProperty("id").GetString()!, Ct));
        Assert.Empty((await site.Services.GetRequiredService<IJobQueue>().QueryAsync(new JobQuery { Type = MailJobs.Send }, Ct)).Items);
        Assert.Equal("none", site.Services.GetRequiredService<IMailTransport>().Name);
    }

    private static async Task<(string Token, string Cookie)> GetFormAsync(TestSite site)
    {
        var page = await ApiClient.GetAsync(site, FormsPlugin.ContactPath, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, page.StatusCode);
        Assert.Contains("no-store", page.Headers.CacheControl.ToString(), StringComparison.Ordinal);
        Assert.Contains("maxlength=\"4000\"", page.Body, StringComparison.Ordinal);
        var match = TokenPattern().Match(page.Body);
        Assert.True(match.Success);
        return (WebUtility.HtmlDecode(match.Groups[1].Value), ApiClient.Cookie(page, "np_csrf"));
    }

    private static Dictionary<string, string> Fields(string token) => new(StringComparer.Ordinal)
    {
        ["__RequestVerificationToken"] = token,
        ["name"] = "Sample Reader",
        ["email"] = "reader@example.test",
        ["message"] = "Please contact me about NetPress.",
    };

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex TokenPattern();
}
