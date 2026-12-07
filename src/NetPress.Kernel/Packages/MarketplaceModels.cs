using System.Text.Json.Serialization;
using NuGet.Versioning;

namespace NetPress.Kernel.Packages;

/// <summary>应用市场分类条目。</summary>
/// <param name="Id">分类标识。</param>
/// <param name="Name">简体中文名称。</param>
/// <param name="NameEn">英文名称。</param>
public sealed record MarketplaceCategoryInfo(string Id, string Name, string? NameEn = null);

/// <summary>应用市场里单个插件的某一版本完整详情。</summary>
public sealed record MarketplacePluginVersionInfo
{
    /// <summary>规范化语义化版本号。</summary>
    public required string Version { get; init; }

    /// <summary>发布时间（UTC）。</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>对宿主版本的要求（<c>requires.netpress</c>）。</summary>
    public string? RequiresNetPress { get; init; }

    /// <summary>当前宿主是否满足版本要求。</summary>
    public bool HostCompatible { get; init; } = true;

    /// <summary>包体下载地址（HTTPS）。</summary>
    public required string DownloadUrl { get; init; }

    /// <summary>包文件 SHA-256（64 位小写十六进制）。</summary>
    public required string Sha256 { get; init; }

    /// <summary>包大小（字节）。</summary>
    public long Size { get; init; }

    /// <summary>一句话描述。</summary>
    public string? Description { get; init; }

    /// <summary>英文一句话描述（可选）。</summary>
    public string? DescriptionEn { get; init; }

    /// <summary>作者列表。</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>许可证。</summary>
    public string? License { get; init; }

    /// <summary>主页链接（仅合法 http/https）。</summary>
    public string? Homepage { get; init; }

    /// <summary>该版本声明的插件权限（<c>sdk:*</c>）。</summary>
    public IReadOnlyList<string> Permissions { get; init; } = [];

    /// <summary>该版本的必需依赖。</summary>
    public IReadOnlyDictionary<string, string> Dependencies { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>该版本的可选依赖。</summary>
    public IReadOnlyDictionary<string, string> OptionalDependencies { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>该版本的冲突声明。</summary>
    public IReadOnlyDictionary<string, string> Conflicts { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>该版本导出的契约程序集。</summary>
    public IReadOnlyList<string> Exports { get; init; } = [];

    /// <summary>该版本声明替换的核心服务。</summary>
    public IReadOnlyList<string> Replaces { get; init; } = [];

    /// <summary>纯文本更新日志。</summary>
    public string? ReleaseNotes { get; init; }
}

/// <summary>应用市场里一个插件的完整详情（供未安装插件的独立详情页与厚窗展示）。</summary>
public sealed record MarketplacePluginDetail
{
    /// <summary>来源名称。</summary>
    public required string Source { get; init; }

    /// <summary>插件 ID。</summary>
    public required string Id { get; init; }

    /// <summary>包种类（<c>plugin</c>）。</summary>
    public required string Kind { get; init; }

    /// <summary>显示名。</summary>
    public required string Name { get; init; }

    /// <summary>简介。</summary>
    public string? Description { get; init; }

    /// <summary>英文简介（可选）。</summary>
    public string? DescriptionEn { get; init; }

    /// <summary>作者列表。</summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>许可证。</summary>
    public string? License { get; init; }

    /// <summary>主页地址（仅合法 http/https）。</summary>
    public string? Homepage { get; init; }

    /// <summary>仓库地址（仅合法 http/https）。</summary>
    public string? Repository { get; init; }

    /// <summary>市场展示分类。</summary>
    public string? Category { get; init; }

    /// <summary>搜索标签。</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>内容寻址图标地址（安全受限端点或回退空）。</summary>
    public string? IconUrl { get; init; }

    /// <summary>是否官方认证。</summary>
    public bool Verified { get; init; }

    /// <summary>是否精选。</summary>
    public bool Featured { get; init; }

    /// <summary>全部版本详情（按版本降序）。</summary>
    public IReadOnlyList<MarketplacePluginVersionInfo> Versions { get; init; } = [];
}

/// <summary>存在更高版本但不兼容当前宿主的提示（不计入可执行更新队列）。</summary>
/// <param name="Id">插件 ID。</param>
/// <param name="Current">当前运行版本。</param>
/// <param name="Latest">源上更高的最新不兼容版本。</param>
/// <param name="RequiredNetPress">目标版本要求的 NetPress 版本约束。</param>
/// <param name="Source">来源名称。</param>
/// <param name="CheckedAt">检查时间。</param>
public sealed record PluginIncompatibleUpdateInfo(
    string Id,
    SemanticVersion Current,
    SemanticVersion Latest,
    string RequiredNetPress,
    string Source,
    DateTimeOffset CheckedAt);

/// <summary>静态市场索引的 JSON 反序列化模型（<c>netpress-marketplace/v1</c>）。</summary>
internal sealed class MarketplaceIndexDocument
{
    public string Schema { get; set; } = "";
    public string? Name { get; set; }
    public string? Repository { get; set; }
    public string? Generation { get; set; }
    public DateTimeOffset? GeneratedAt { get; set; }
    public List<MarketplaceCategoryDocument> Categories { get; set; } = [];
    public List<MarketplacePackageDocument> Packages { get; set; } = [];
}

/// <summary>市场分类 JSON 模型。</summary>
internal sealed class MarketplaceCategoryDocument
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? NameEn { get; set; }
}

/// <summary>索引内单个包摘要 JSON 模型。</summary>
internal sealed class MarketplacePackageDocument
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? DescriptionEn { get; set; }
    public List<string> Authors { get; set; } = [];
    public string? License { get; set; }
    public string? Homepage { get; set; }
    public string? Category { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? IconUrl { get; set; }
    public bool Verified { get; set; }
    public bool Featured { get; set; }
    public string? DetailUrl { get; set; }
    public string? DetailSha256 { get; set; }
    public string? Latest { get; set; }
    public string? LatestPrerelease { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public List<MarketplaceVersionDocument> Versions { get; set; } = [];
}

/// <summary>单包详情 JSON 模型（<c>netpress-marketplace-detail/v1</c>）。</summary>
internal sealed class MarketplaceDetailDocument
{
    public string Schema { get; set; } = "";
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? DescriptionEn { get; set; }
    public List<string> Authors { get; set; } = [];
    public string? License { get; set; }
    public string? Homepage { get; set; }
    public string? Repository { get; set; }
    public string? Category { get; set; }
    public List<string> Tags { get; set; } = [];
    public string? IconUrl { get; set; }
    public bool Verified { get; set; }
    public bool Featured { get; set; }
    public List<MarketplaceVersionDocument> Versions { get; set; } = [];
}

/// <summary>索引与详情共用的版本条目 JSON 模型。</summary>
internal sealed class MarketplaceVersionDocument
{
    public string Version { get; set; } = "";
    public DateTimeOffset? PublishedAt { get; set; }
    public string? RequiresNetPress { get; set; }
    public string DownloadUrl { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string? Tag { get; set; }
    public long? AssetId { get; set; }
    public string? Description { get; set; }
    public string? DescriptionEn { get; set; }
    public List<string>? Authors { get; set; }
    public string? License { get; set; }
    public string? Homepage { get; set; }
    public List<string>? Permissions { get; set; }
    public Dictionary<string, string>? Dependencies { get; set; }
    public Dictionary<string, string>? OptionalDependencies { get; set; }
    public Dictionary<string, string>? Conflicts { get; set; }
    public List<string>? Exports { get; set; }
    public List<string>? Replaces { get; set; }
    public string? ReleaseNotes { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(MarketplaceIndexDocument))]
[JsonSerializable(typeof(MarketplaceDetailDocument))]
internal sealed partial class MarketplaceJsonContext : JsonSerializerContext;
