using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetPress.Modules.Audit;

/// <summary>
/// 上次见过的站点描述。<c>Shell.Activated</c> 的参数只有新描述，所以把上一份存在模块自己的文档存储里，
/// 比对出启用 / 停用了哪些插件、主题换成了什么（存设置会再触发 <c>Settings.Changed</c>，所以不存设置）。
/// </summary>
public sealed class AuditShellSnapshot
{
    /// <summary>文档集合名。</summary>
    public const string Collection = "shell";

    /// <summary>文档键（单站点，只有一份）。</summary>
    public const string Key = "last";

    /// <summary>描述版本号。</summary>
    public long Version { get; set; }

    /// <summary>当前主题 ID。</summary>
    public string? Theme { get; set; }

    /// <summary>启用的插件 ID。</summary>
    public string[] Plugins { get; set; } = [];
}

/// <summary>审计模块自己的 JSON 上下文。</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(AuditShellSnapshot))]
public sealed partial class AuditJsonContext : JsonSerializerContext;
