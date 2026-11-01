using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetPress.Samples.Forms;

/// <summary>保存到插件文档集合的联系表单。</summary>
public sealed class ContactSubmission
{
    /// <summary>提交者姓名，最多 100 个字符。</summary>
    public string Name { get; set; } = "";

    /// <summary>提交者邮箱，最多 254 个字符。</summary>
    public string Email { get; set; } = "";

    /// <summary>留言，最多 4000 个字符。</summary>
    public string Message { get; set; } = "";

    /// <summary>提交时间（UTC）。</summary>
    public DateTimeOffset SubmittedAt { get; set; }
}

/// <summary>接收成功的回执；排队不表示邮件已投递。</summary>
internal sealed class ContactReceipt
{
    public string Id { get; set; } = "";

    public bool NotificationQueued { get; set; }
}

/// <summary>表单请求错误。</summary>
internal sealed class ContactError
{
    public string Error { get; set; } = "";
}

/// <summary>插件的文档与响应只使用源生成 JSON。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ContactSubmission))]
[JsonSerializable(typeof(ContactReceipt))]
[JsonSerializable(typeof(ContactError))]
internal sealed partial class FormsJsonContext : JsonSerializerContext;
