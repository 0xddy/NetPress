using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Documents;
using NetPress.Mail;
using NetPress.Settings;

namespace NetPress.Samples.Forms;

/// <summary>最小联系表单：验证防伪与字段，先保存文档，再给固定管理员排队通知。</summary>
public sealed class FormsPlugin : Plugin
{
    /// <summary>提交记录的文档集合。</summary>
    public const string SubmissionCollection = "submissions";

    /// <summary>提交邮箱的查询索引。</summary>
    public const string EmailIndex = "email";

    /// <summary>公开表单和提交端点。</summary>
    public const string ContactPath = "/api/netpress.samples.forms/v1/contact";

    /// <inheritdoc />
    public override void ConfigureServices(IServiceCollection services, PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = services.AddDocumentStore(context, FormsJsonContext.Default.ContactSubmission,
            static indexes => indexes.Add(EmailIndex, static submission => submission.Email));
    }

    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        shell.Forms.Add("sample-contact", ContactPath);
        shell.Api.Map("v1", static api =>
        {
            _ = api.MapGet("/contact", (Delegate)Show);
            // 端点主动验证匿名请求的防伪令牌，保持错误状态为 403。
            _ = api.MapPost("/contact", (Delegate)SubmitAsync).DisableAntiforgery();
        });
    }

    private static IResult Show(HttpContext http)
    {
        var tokens = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        http.Response.Headers.CacheControl = "no-store, no-cache";
        var field = HtmlEncoder.Default.Encode(tokens.FormFieldName);
        var token = HtmlEncoder.Default.Encode(tokens.RequestToken ?? "");
        return Results.Content($$"""
            <!doctype html>
            <html lang="zh-CN"><head><meta charset="utf-8"><title>联系表单示例</title></head><body>
            <h1>联系表单示例</h1>
            <form method="post" action="{{ContactPath}}">
              <input type="hidden" name="{{field}}" value="{{token}}">
              <label>姓名 <input name="name" required maxlength="100" autocomplete="name"></label>
              <label>邮箱 <input name="email" type="email" required maxlength="254" autocomplete="email"></label>
              <label>留言 <textarea name="message" required maxlength="4000"></textarea></label>
              <button type="submit">提交</button>
            </form></body></html>
            """, "text/html; charset=utf-8");
    }

    private static async Task<IResult> SubmitAsync(HttpContext http)
    {
        var services = http.RequestServices;
        var cancellationToken = http.RequestAborted;
        try
        {
            await services.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            return Error("防伪令牌缺失或无效。", StatusCodes.Status403Forbidden);
        }

        if (!http.Request.HasFormContentType)
        {
            return Error("只接受表单提交。", StatusCodes.Status400BadRequest);
        }

        IFormCollection form;
        try
        {
            form = await http.Request.ReadFormAsync(cancellationToken);
        }
        catch (InvalidDataException)
        {
            return Error("无法读取表单。", StatusCodes.Status400BadRequest);
        }

        var name = form["name"].ToString();
        var email = form["email"].ToString();
        var message = form["message"].ToString();
        if (form["name"].Count != 1 || form["email"].Count != 1 || form["message"].Count != 1
            || string.IsNullOrWhiteSpace(name) || name.Length > 100
            || string.IsNullOrWhiteSpace(message) || message.Length > 4000
            || !IsEmail(email))
        {
            return Error("请填写姓名（最多100字）、有效邮箱（最多254字）和留言（最多4000字）。", StatusCodes.Status400BadRequest);
        }

        var id = Guid.NewGuid().ToString("N");
        var submission = new ContactSubmission
        {
            Name = name.Trim(),
            Email = email,
            Message = message.Trim(),
            SubmittedAt = services.GetRequiredService<TimeProvider>().GetUtcNow(),
        };
        await services.GetRequiredService<IDocumentStore<ContactSubmission>>()
            .SaveAsync(SubmissionCollection, id, submission, cancellationToken);

        var settings = await services.GetRequiredService<IGeneralSettings>().GetAsync(cancellationToken);
        var queued = false;
        if (!string.IsNullOrWhiteSpace(settings.AdminEmail))
        {
            var result = await services.GetRequiredService<IMailer>().SendAsync(new MailMessage
            {
                To = [new MailAddress(settings.AdminEmail)],
                ReplyTo = new MailAddress(email),
                Subject = "联系表单新留言",
                TextBody = $"编号：{id}\n姓名：{submission.Name}\n邮箱：{email}\n时间：{submission.SubmittedAt:O}\n\n{submission.Message}",
                Kind = "sample-contact",
            }, cancellationToken);
            queued = result.Queued;
        }

        return Results.Json(new ContactReceipt { Id = id, NotificationQueued = queued },
            FormsJsonContext.Default.ContactReceipt, statusCode: StatusCodes.Status202Accepted);
    }

    private static bool IsEmail(string email) => !string.IsNullOrWhiteSpace(email) && email.Length <= 254
        && !email.Contains('\r', StringComparison.Ordinal) && !email.Contains('\n', StringComparison.Ordinal)
        && System.Net.Mail.MailAddress.TryCreate(email, out var address)
        && string.Equals(address.Address, email, StringComparison.Ordinal);

    private static IResult Error(string message, int statusCode) => Results.Json(new ContactError { Error = message },
        FormsJsonContext.Default.ContactError, statusCode: statusCode);
}
