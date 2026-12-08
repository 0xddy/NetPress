using System.Buffers;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Localization;
using NetPress.Mail;

namespace NetPress.Plugins.Mailer.Providers;

/// <summary>发信服务商调用失败异常，区分永久拒收错误（不切备用通道）与可重试/可切换故障。</summary>
public sealed class MailerProviderException : Exception
{
    public MailerProviderException(string provider, int? statusCode, bool isPermanentRecipientError, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Provider = provider;
        StatusCode = statusCode;
        IsPermanentRecipientError = isPermanentRecipientError;
    }

    public string Provider { get; }
    public int? StatusCode { get; }
    public bool IsPermanentRecipientError { get; }
}

/// <summary>发信服务商分发器：内置通用 SMTP 及 6 家主流 HTTPS 发信服务，不引入重型第三方 SDK。</summary>
public sealed class MailerProviderDispatcher
{
    private readonly IMailerSmtpSender _smtp;
    private readonly IMailerHttpSender _http;
    private readonly TimeProvider _clock;
    private readonly IStringLocalizer? _localizer;

    public MailerProviderDispatcher(IMailerSmtpSender smtp, IMailerHttpSender http, TimeProvider clock, IStringLocalizerFactory? localizers = null)
    {
        ArgumentNullException.ThrowIfNull(smtp);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(clock);
        _smtp = smtp;
        _http = http;
        _clock = clock;
        _localizer = localizers?.Create(MailerIds.Plugin, "");
    }

    /// <summary>按通道类型发送邮件并返回服务端消息回执 ID。</summary>
    public Task<string?> SendAsync(
        MailerConnection connection,
        string? secret,
        MailMessage message,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        SendAsync(connection, secret, message, idempotencyKey, onBeforeSend: null, cancellationToken);

    internal Task<string?> SendAsync(
        MailerConnection connection,
        string? secret,
        MailMessage message,
        string? idempotencyKey,
        Action? onBeforeSend,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(message);

        return connection.Provider switch
        {
            MailerIds.Providers.Smtp => SendSmtpAsync(connection, secret, message, onBeforeSend, cancellationToken),
            MailerIds.Providers.Resend => SendResendAsync(connection, RequireSecret(secret, "Resend"), message, idempotencyKey, onBeforeSend, cancellationToken),
            MailerIds.Providers.Postmark => SendPostmarkAsync(connection, RequireSecret(secret, "Postmark"), message, onBeforeSend, cancellationToken),
            MailerIds.Providers.Brevo => SendBrevoAsync(connection, RequireSecret(secret, "Brevo"), message, onBeforeSend, cancellationToken),
            MailerIds.Providers.SendGrid => SendSendGridAsync(connection, RequireSecret(secret, "SendGrid"), message, onBeforeSend, cancellationToken),
            MailerIds.Providers.Mailgun => SendMailgunAsync(connection, RequireSecret(secret, "Mailgun"), message, onBeforeSend, cancellationToken),
            MailerIds.Providers.AliyunDm => SendAliyunDmAsync(connection, RequireSecret(secret, L("阿里云邮件推送")), message, onBeforeSend, cancellationToken),
            _ => throw new InvalidOperationException(L("不支持的发信服务商：{0}", connection.Provider)),
        };
    }

    private Task<string?> SendSmtpAsync(MailerConnection conn, string? secret, MailMessage message, Action? onBeforeSend, CancellationToken ct)
    {
        if (_smtp is MailKitSmtpSender mailKit)
        {
            return mailKit.SendAsync(conn, secret, message, onBeforeSend, ct);
        }

        onBeforeSend?.Invoke();
        return _smtp.SendAsync(conn, secret, message, ct);
    }

    private async Task<string?> SendResendAsync(MailerConnection conn, string apiKey, MailMessage message, string? idempotencyKey, Action? onBeforeSend, CancellationToken ct)
    {
        var headers = MailerHeaderPolicy.Filter(message.Headers).ToList();
        var json = WriteJson(w =>
        {
            w.WriteStartObject();
            w.WriteString("from", FormatMailbox(message.From!));
            WriteAddressStrings(w, "to", message.To);
            if (message.Cc is { Count: > 0 })
            {
                WriteAddressStrings(w, "cc", message.Cc);
            }

            if (message.Bcc is { Count: > 0 })
            {
                WriteAddressStrings(w, "bcc", message.Bcc);
            }

            if (message.ReplyTo is { } reply)
            {
                w.WriteString("reply_to", FormatMailbox(reply));
            }

            w.WriteString("subject", MailerHeaderPolicy.CleanLine(message.Subject));
            w.WriteString("text", message.TextBody);
            if (!string.IsNullOrEmpty(message.HtmlBody))
            {
                w.WriteString("html", message.HtmlBody);
            }

            if (headers.Count > 0)
            {
                w.WriteStartObject("headers");
                foreach (var (k, v) in headers)
                {
                    w.WriteString(k, v);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            req.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        onBeforeSend?.Invoke();
        var res = await _http.SendAsync(req, TimeoutOf(conn), ct);
        EnsureSuccess("Resend", res);
        return TryReadJsonString(res.Body, "id");
    }

    private async Task<string?> SendPostmarkAsync(MailerConnection conn, string serverToken, MailMessage message, Action? onBeforeSend, CancellationToken ct)
    {
        var stream = string.IsNullOrWhiteSpace(conn.ApiAccountId) ? "outbound" : conn.ApiAccountId;
        var headers = MailerHeaderPolicy.Filter(message.Headers).ToList();
        var json = WriteJson(w =>
        {
            w.WriteStartObject();
            w.WriteString("From", FormatMailbox(message.From!));
            w.WriteString("To", string.Join(", ", message.To.Select(FormatMailbox)));
            if (message.Cc is { Count: > 0 })
            {
                w.WriteString("Cc", string.Join(", ", message.Cc.Select(FormatMailbox)));
            }

            if (message.Bcc is { Count: > 0 })
            {
                w.WriteString("Bcc", string.Join(", ", message.Bcc.Select(FormatMailbox)));
            }

            if (message.ReplyTo is { } reply)
            {
                w.WriteString("ReplyTo", FormatMailbox(reply));
            }

            w.WriteString("Subject", MailerHeaderPolicy.CleanLine(message.Subject));
            w.WriteString("TextBody", message.TextBody);
            if (!string.IsNullOrEmpty(message.HtmlBody))
            {
                w.WriteString("HtmlBody", message.HtmlBody);
            }

            w.WriteString("MessageStream", stream);
            if (headers.Count > 0)
            {
                w.WriteStartArray("Headers");
                foreach (var (k, v) in headers)
                {
                    w.WriteStartObject();
                    w.WriteString("Name", k);
                    w.WriteString("Value", v);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteEndObject();
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.postmarkapp.com/email")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Add("X-Postmark-Server-Token", serverToken);

        onBeforeSend?.Invoke();
        var res = await _http.SendAsync(req, TimeoutOf(conn), ct);
        EnsureSuccess("Postmark", res);
        return TryReadJsonString(res.Body, "MessageID");
    }

    private async Task<string?> SendBrevoAsync(MailerConnection conn, string apiKey, MailMessage message, Action? onBeforeSend, CancellationToken ct)
    {
        var headers = MailerHeaderPolicy.Filter(message.Headers).ToList();
        var json = WriteJson(w =>
        {
            w.WriteStartObject();
            w.WriteStartObject("sender");
            w.WriteString("email", MailerHeaderPolicy.CleanLine(message.From!.Address));
            if (!string.IsNullOrWhiteSpace(message.From.Name))
            {
                w.WriteString("name", MailerHeaderPolicy.CleanLine(message.From.Name));
            }

            w.WriteEndObject();

            WriteNameEmailArray(w, "to", message.To);
            if (message.Cc is { Count: > 0 })
            {
                WriteNameEmailArray(w, "cc", message.Cc);
            }

            if (message.Bcc is { Count: > 0 })
            {
                WriteNameEmailArray(w, "bcc", message.Bcc);
            }

            if (message.ReplyTo is { } reply)
            {
                w.WriteStartObject("replyTo");
                w.WriteString("email", MailerHeaderPolicy.CleanLine(reply.Address));
                if (!string.IsNullOrWhiteSpace(reply.Name))
                {
                    w.WriteString("name", MailerHeaderPolicy.CleanLine(reply.Name));
                }

                w.WriteEndObject();
            }

            w.WriteString("subject", MailerHeaderPolicy.CleanLine(message.Subject));
            w.WriteString("textContent", message.TextBody);
            if (!string.IsNullOrEmpty(message.HtmlBody))
            {
                w.WriteString("htmlContent", message.HtmlBody);
            }

            if (headers.Count > 0)
            {
                w.WriteStartObject("headers");
                foreach (var (k, v) in headers)
                {
                    w.WriteString(k, v);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.brevo.com/v3/smtp/email")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("api-key", apiKey);

        onBeforeSend?.Invoke();
        var res = await _http.SendAsync(req, TimeoutOf(conn), ct);
        EnsureSuccess("Brevo", res);
        return TryReadJsonString(res.Body, "messageId");
    }

    private async Task<string?> SendSendGridAsync(MailerConnection conn, string apiKey, MailMessage message, Action? onBeforeSend, CancellationToken ct)
    {
        var headers = MailerHeaderPolicy.Filter(message.Headers).ToList();
        var json = WriteJson(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("personalizations");
            w.WriteStartObject();
            WriteNameEmailArray(w, "to", message.To);
            if (message.Cc is { Count: > 0 })
            {
                WriteNameEmailArray(w, "cc", message.Cc);
            }

            if (message.Bcc is { Count: > 0 })
            {
                WriteNameEmailArray(w, "bcc", message.Bcc);
            }

            w.WriteEndObject();
            w.WriteEndArray();

            w.WriteStartObject("from");
            w.WriteString("email", MailerHeaderPolicy.CleanLine(message.From!.Address));
            if (!string.IsNullOrWhiteSpace(message.From.Name))
            {
                w.WriteString("name", MailerHeaderPolicy.CleanLine(message.From.Name));
            }

            w.WriteEndObject();

            if (message.ReplyTo is { } reply)
            {
                w.WriteStartObject("reply_to");
                w.WriteString("email", MailerHeaderPolicy.CleanLine(reply.Address));
                if (!string.IsNullOrWhiteSpace(reply.Name))
                {
                    w.WriteString("name", MailerHeaderPolicy.CleanLine(reply.Name));
                }

                w.WriteEndObject();
            }

            w.WriteString("subject", MailerHeaderPolicy.CleanLine(message.Subject));
            w.WriteStartArray("content");
            w.WriteStartObject();
            w.WriteString("type", "text/plain");
            w.WriteString("value", message.TextBody);
            w.WriteEndObject();
            if (!string.IsNullOrEmpty(message.HtmlBody))
            {
                w.WriteStartObject();
                w.WriteString("type", "text/html");
                w.WriteString("value", message.HtmlBody);
                w.WriteEndObject();
            }

            w.WriteEndArray();

            if (headers.Count > 0)
            {
                w.WriteStartObject("headers");
                foreach (var (k, v) in headers)
                {
                    w.WriteString(k, v);
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.sendgrid.com/v3/mail/send")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        onBeforeSend?.Invoke();
        var res = await _http.SendAsync(req, TimeoutOf(conn), ct);
        EnsureSuccess("SendGrid", res);
        return res.Headers.TryGetValue("X-Message-Id", out var msgId) ? msgId : null;
    }

    private async Task<string?> SendMailgunAsync(MailerConnection conn, string apiKey, MailMessage message, Action? onBeforeSend, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(conn.ApiDomain))
        {
            throw new InvalidOperationException(L("Mailgun 发信域名未配置。"));
        }

        var host = string.Equals(conn.ApiRegion, "eu", StringComparison.OrdinalIgnoreCase)
            ? "https://api.eu.mailgun.net"
            : "https://api.mailgun.net";
        var url = $"{host}/v3/{Uri.EscapeDataString(conn.ApiDomain)}/messages";

        var pairs = new List<KeyValuePair<string, string>>
        {
            new("from", FormatMailbox(message.From!)),
            new("subject", MailerHeaderPolicy.CleanLine(message.Subject)),
            new("text", message.TextBody),
        };
        foreach (var to in message.To)
        {
            pairs.Add(new("to", FormatMailbox(to)));
        }

        if (message.Cc is { Count: > 0 })
        {
            foreach (var cc in message.Cc)
            {
                pairs.Add(new("cc", FormatMailbox(cc)));
            }
        }

        if (message.Bcc is { Count: > 0 })
        {
            foreach (var bcc in message.Bcc)
            {
                pairs.Add(new("bcc", FormatMailbox(bcc)));
            }
        }

        if (message.ReplyTo is { } reply)
        {
            pairs.Add(new("h:Reply-To", FormatMailbox(reply)));
        }

        if (!string.IsNullOrEmpty(message.HtmlBody))
        {
            pairs.Add(new("html", message.HtmlBody));
        }

        foreach (var (k, v) in MailerHeaderPolicy.Filter(message.Headers))
        {
            pairs.Add(new("h:" + k, v));
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(pairs),
        };
        var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes("api:" + apiKey));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);

        onBeforeSend?.Invoke();
        var res = await _http.SendAsync(req, TimeoutOf(conn), ct);
        EnsureSuccess("Mailgun", res);
        return TryReadJsonString(res.Body, "id");
    }

    private async Task<string?> SendAliyunDmAsync(MailerConnection conn, string accessKeySecret, MailMessage message, Action? onBeforeSend, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(conn.ApiAccountId))
        {
            throw new InvalidOperationException(L("阿里云 AccessKey ID 未配置。"));
        }

        // SingleSendMail 2015-11-23 不支持 Cc，且 Bcc 仅支持极少数受限场景；
        // 绝不静默丢弃抄送/密送收件人，明确报错以便在配置备用通道时自动切换至完整通道。
        if (message.Cc is { Count: > 0 } || message.Bcc is { Count: > 0 })
        {
            throw new MailerProviderException(
                L("阿里云邮件推送"),
                statusCode: null,
                isPermanentRecipientError: false,
                L("阿里云邮件推送 SingleSendMail 接口不支持抄送（Cc）或密送（Bcc），请改用支持完整收件人列表的通道或配置备用通道。"));
        }

        var (endpoint, regionId) = conn.ApiRegion switch
        {
            "ap-southeast-1" => ("https://dm.ap-southeast-1.aliyuncs.com/", "ap-southeast-1"),
            "ap-southeast-2" => ("https://dm.ap-southeast-2.aliyuncs.com/", "ap-southeast-2"),
            _ => ("https://dm.aliyuncs.com/", "cn-hangzhou"),
        };

        // 阿里云 DirectMail SingleSendMail 2015-11-23 RPC 签名（HMAC-SHA1 over HTTPS POST）
        var parameters = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["AccessKeyId"] = conn.ApiAccountId,
            ["AccountName"] = MailerHeaderPolicy.CleanLine(message.From!.Address),
            ["Action"] = "SingleSendMail",
            ["AddressType"] = "1",
            ["Format"] = "JSON",
            ["RegionId"] = regionId,
            ["ReplyToAddress"] = "false",
            ["SignatureMethod"] = "HMAC-SHA1",
            ["SignatureNonce"] = Guid.NewGuid().ToString("N"),
            ["SignatureVersion"] = "1.0",
            ["Subject"] = MailerHeaderPolicy.CleanLine(message.Subject),
            ["Timestamp"] = _clock.GetUtcNow().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["ToAddress"] = string.Join(",", message.To.Select(static a => MailerHeaderPolicy.CleanLine(a.Address))),
            ["Version"] = "2015-11-23",
        };

        if (!string.IsNullOrWhiteSpace(message.From.Name))
        {
            parameters["FromAlias"] = MailerHeaderPolicy.CleanLine(message.From.Name);
        }

        if (message.ReplyTo is { } reply)
        {
            parameters["ReplyAddress"] = MailerHeaderPolicy.CleanLine(reply.Address);
            if (!string.IsNullOrWhiteSpace(reply.Name))
            {
                parameters["ReplyAddressAlias"] = MailerHeaderPolicy.CleanLine(reply.Name);
            }
        }

        if (!string.IsNullOrEmpty(message.HtmlBody))
        {
            parameters["HtmlBody"] = message.HtmlBody;
        }

        if (!string.IsNullOrEmpty(message.TextBody))
        {
            parameters["TextBody"] = message.TextBody;
        }

        var signature = ComputeAliyunSignature(parameters, accessKeySecret);

        var formPairs = parameters.Select(static kv => new KeyValuePair<string, string>(kv.Key, kv.Value)).ToList();
        formPairs.Add(new KeyValuePair<string, string>("Signature", signature));

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new FormUrlEncodedContent(formPairs),
        };

        onBeforeSend?.Invoke();
        var res = await _http.SendAsync(req, TimeoutOf(conn), ct);
        EnsureSuccess(L("阿里云邮件推送"), res);
        return TryReadJsonString(res.Body, "EnvId") ?? TryReadJsonString(res.Body, "RequestId");
    }

    /// <summary>按阿里云 RPC 2015-11-23 规范计算 HMAC-SHA1 签名（供单测与官方向量核验）。</summary>
    internal static string ComputeAliyunSignature(SortedDictionary<string, string> parameters, string accessKeySecret, string httpMethod = "POST")
    {
        var canonicalQuery = string.Join("&", parameters.Select(static kv => $"{PercentEncode(kv.Key)}={PercentEncode(kv.Value)}"));
        var stringToSign = $"{httpMethod}&%2F&{PercentEncode(canonicalQuery)}";
#pragma warning disable CA5350 // 阿里云 DirectMail 2015-11-23 RPC 签名规范强制要求 HMAC-SHA1。
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(accessKeySecret + "&"));
#pragma warning restore CA5350
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
    }

    private string RequireSecret(string? secret, string providerLabel) =>
        string.IsNullOrWhiteSpace(secret)
            ? throw new InvalidOperationException(L("{0} 密钥未配置或已失效，请在通道设置中重新保存。", providerLabel))
            : secret;

    private static TimeSpan TimeoutOf(MailerConnection conn) => TimeSpan.FromSeconds(Math.Clamp(conn.TimeoutSeconds, 3, 60));

    private void EnsureSuccess(string provider, MailerHttpResponse response)
    {
        var code = (int)response.StatusCode;
        if (code is >= 200 and < 300)
        {
            return;
        }

        var detail = ExtractErrorDetail(response.Body);
        var permanent = IsPermanentRecipientError(provider, code, response.Body);
        var message = string.IsNullOrEmpty(detail)
            ? L("{0} 返回 HTTP {1}", provider, code)
            : L("{0} 返回 HTTP {1}：{2}", provider, code, detail);
        throw new MailerProviderException(provider, code, permanent, message);
    }

    private static bool IsPermanentRecipientError(string provider, int statusCode, string body)
    {
        // Postmark ErrorCode 406（收件人已停用/退订抑制）或 300（无效邮箱）绝不切备用通道绕过抑制列表
        if (string.Equals(provider, "Postmark", StringComparison.Ordinal) && TryReadJsonInt(body, "ErrorCode") is 406 or 300)
        {
            return true;
        }

        // HTTP 422 / 400（排除鉴权 401/403、限流 429、超时 408 和服务端 5xx）属于永久请求/收件人拒收
        return statusCode is 400 or 422;
    }

    private static string ExtractErrorDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "";
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[] { "message", "Message", "error", "detail" })
                {
                    if (root.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                    {
                        return Truncate(prop.GetString() ?? "", 280);
                    }
                }

                if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
                {
                    var first = errors[0];
                    if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                    {
                        return Truncate(msg.GetString() ?? "", 280);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // 非 JSON 错误体直接截断原文
        }

        return Truncate(body.Trim(), 280);
    }

    private static string? TryReadJsonString(string body, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(propertyName, out var prop)
                && prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (JsonException)
        {
            // 忽略非 JSON 回执
        }

        return null;
    }

    private static int? TryReadJsonInt(string body, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(propertyName, out var prop)
                && prop.ValueKind == JsonValueKind.Number
                && prop.TryGetInt32(out var val))
            {
                return val;
            }
        }
        catch (JsonException)
        {
            // 忽略非 JSON 错误体
        }

        return null;
    }

    private static string WriteJson(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteAddressStrings(Utf8JsonWriter writer, string propertyName, IReadOnlyList<MailAddress> addresses)
    {
        writer.WriteStartArray(propertyName);
        foreach (var addr in addresses)
        {
            writer.WriteStringValue(FormatMailbox(addr));
        }

        writer.WriteEndArray();
    }

    private static void WriteNameEmailArray(Utf8JsonWriter writer, string propertyName, IReadOnlyList<MailAddress> addresses)
    {
        writer.WriteStartArray(propertyName);
        foreach (var addr in addresses)
        {
            writer.WriteStartObject();
            writer.WriteString("email", MailerHeaderPolicy.CleanLine(addr.Address));
            if (!string.IsNullOrWhiteSpace(addr.Name))
            {
                writer.WriteString("name", MailerHeaderPolicy.CleanLine(addr.Name));
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string FormatMailbox(MailAddress address)
    {
        var email = MailerHeaderPolicy.CleanLine(address.Address);
        var name = MailerHeaderPolicy.CleanLine(address.Name);
        if (name.Length == 0)
        {
            return email;
        }

        var escaped = name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"\"{escaped}\" <{email}>";
    }

    private static string PercentEncode(string value)
    {
        var sb = new StringBuilder(value.Length * 2);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') || b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    private string L(string key, params object[] args)
    {
        if (_localizer is not null)
        {
            return args.Length == 0 ? _localizer[key].Value : _localizer[key, args].Value;
        }

        return args.Length == 0 ? key : string.Format(CultureInfo.InvariantCulture, key, args);
    }
}
