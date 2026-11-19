using System.Text.Json.Serialization;

namespace NetPress.Plugins.Redirection;

/// <summary>HTTP、持久化和导入使用相同的源生成 JSON 契约。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RedirectRule))]
[JsonSerializable(typeof(RedirectGroup))]
[JsonSerializable(typeof(RedirectLog))]
[JsonSerializable(typeof(RedirectionSettings))]
[JsonSerializable(typeof(TablePage<RedirectRule>))]
[JsonSerializable(typeof(TablePage<RedirectGroup>))]
[JsonSerializable(typeof(TablePage<RedirectLog>))]
[JsonSerializable(typeof(TableQuery))]
[JsonSerializable(typeof(BulkRequest))]
[JsonSerializable(typeof(ImportRequest))]
[JsonSerializable(typeof(ExportRequest))]
[JsonSerializable(typeof(ImportReport))]
[JsonSerializable(typeof(ExportFile))]
[JsonSerializable(typeof(TransferBundle))]
[JsonSerializable(typeof(CheckRequest))]
[JsonSerializable(typeof(RssTokenRequest))]
[JsonSerializable(typeof(ImportPreviewRow))]
[JsonSerializable(typeof(UrlChangeJob))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class RedirectionJson : JsonSerializerContext;
