using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.Extensions.Localization;
using NetPress.Jobs;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Shells;
using NetPress.UI;

namespace NetPress.Admin.Services;

/// <summary>任务队列页的状态标签页。</summary>
/// <param name="Key">查询串 <c>status</c> 的值；「全部」为空。</param>
/// <param name="Label">显示名。</param>
/// <param name="Count">条数。</param>
/// <param name="Url">地址。</param>
/// <param name="IsCurrent">是否当前。</param>
public sealed record JobStatusTab(string? Key, string Label, int Count, string Url, bool IsCurrent);

/// <summary>任务表格的一行。</summary>
public sealed record JobRow
{
    /// <summary>任务。</summary>
    public required Job Job { get; init; }

    /// <summary>插件显示名（核心为「核心」）。</summary>
    public required string PluginLabel { get; init; }

    /// <summary>插件详情页地址；核心为 <see langword="null"/>。</summary>
    public string? PluginUrl { get; init; }

    /// <summary>状态文字。</summary>
    public required string StatusLabel { get; init; }

    /// <summary>状态色调。</summary>
    public NpTone StatusTone { get; init; }

    /// <summary>执行中（画转圈）。</summary>
    public bool Running { get; init; }

    /// <summary>详情抽屉地址。</summary>
    public required string DetailUrl { get; init; }

    /// <summary>能重试（失败或死信）。</summary>
    public bool CanRetry { get; init; }

    /// <summary>能删除（不是执行中）。</summary>
    public bool CanDelete { get; init; }
}

/// <summary>详情抽屉的数据。</summary>
public sealed record JobDetailModel
{
    /// <summary>任务。</summary>
    public required Job Job { get; init; }

    /// <summary>插件显示名。</summary>
    public required string PluginLabel { get; init; }

    /// <summary>插件详情页地址；核心为 <see langword="null"/>。</summary>
    public string? PluginUrl { get; init; }

    /// <summary>状态文字。</summary>
    public required string StatusLabel { get; init; }

    /// <summary>状态色调。</summary>
    public NpTone StatusTone { get; init; }

    /// <summary>负载 JSON（已格式化）。</summary>
    public required string PayloadJson { get; init; }

    /// <summary>能重试。</summary>
    public bool CanRetry { get; init; }

    /// <summary>能删除。</summary>
    public bool CanDelete { get; init; }
}

/// <summary>入队对话框的数据：登记的类型 + 「其它…」文本，失败回填提交过的值与原因。</summary>
public sealed record JobEnqueueModel
{
    /// <summary>登记的类型（下拉）。</summary>
    public required IReadOnlyList<NpOption> Types { get; init; }

    /// <summary>下拉选中的值；选「其它…」时为空串。</summary>
    public string SelectedType { get; init; } = "";

    /// <summary>「其它…」旁的自定义类型名。</summary>
    public string CustomType { get; init; } = "";

    /// <summary>负载 JSON 文本。</summary>
    public string Payload { get; init; } = "{}";

    /// <summary>计划时间（<c>datetime-local</c> 文本，站点时区）；空为立即执行。</summary>
    public string? RunAtLocal { get; init; }

    /// <summary>去重键。</summary>
    public string? UniqueKey { get; init; }

    /// <summary>上一次提交失败的原因。</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>任务队列页（35 P24）的数据。</summary>
public sealed record JobListModel
{
    /// <summary>当前地址状态（不含抽屉 / 对话框开关）。</summary>
    public required ListQuery Query { get; init; }

    /// <summary>状态标签页。</summary>
    public required IReadOnlyList<JobStatusTab> Tabs { get; init; }

    /// <summary>类型筛选下拉（含「全部类型」）。</summary>
    public required IReadOnlyList<NpOption> TypeFilterOptions { get; init; }

    /// <summary>选中的类型；没筛选为 <see langword="null"/>。</summary>
    public string? SelectedType { get; init; }

    /// <summary>行。</summary>
    public required IReadOnlyList<JobRow> Rows { get; init; }

    /// <summary>结果页。</summary>
    public required JobPage Page { get; init; }

    /// <summary>详情抽屉；没打开为 <see langword="null"/>。</summary>
    public JobDetailModel? Detail { get; init; }

    /// <summary>入队对话框；没打开为 <see langword="null"/>。</summary>
    public JobEnqueueModel? Enqueue { get; init; }

    /// <summary>是否按类型筛选。</summary>
    public bool IsFiltered => SelectedType is not null;
}

/// <summary>
/// 组装任务队列页（35 P24）：状态标签页计数（「失败」并计失败与死信）、按类型筛选、详情抽屉、入队对话框。
/// 任务类型没有列出接口，但后台是直接接 Shell 的 Blazor 应用，不受 REST 限制，所以类型下拉直接读 <see cref="IJobRegistry"/>
/// （登记的类型 + 「其它…」自由文本），比「从出现过的任务里归纳」更准。请求作用域。
/// </summary>
public sealed class JobListService(IJobQueue queue, IJobRegistry registry, IPluginCatalog catalog, IStringLocalizer translator)
{
    // 中文负载不转成 \uXXXX：和整站的 HTML 编码器策略一致（放行全部 Unicode）
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    /// <summary>状态标签页的键（查询串 <c>status</c>）。</summary>
    public static class StatusKeys
    {
        /// <summary>待执行。</summary>
        public const string Pending = "pending";

        /// <summary>运行中。</summary>
        public const string Running = "running";

        /// <summary>成功。</summary>
        public const string Succeeded = "succeeded";

        /// <summary>失败（含死信）。</summary>
        public const string Failed = "failed";
    }

    /// <summary>抽屉与对话框的开关、回填字段：只在地址里，不跟着筛选、翻页与回跳走。</summary>
    public static readonly string[] PanelKeys = ["job", "enqueue", "payload", "runAt", "uniqueKey", "customType", "error"];

    /// <summary>组装。</summary>
    /// <param name="query">当前地址状态（含抽屉与对话框的开关）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面数据。</returns>
    public async Task<JobListModel> LoadAsync(ListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var listQuery = ListQuery.Parse(query.Without(PanelKeys)).WithDefaultPageSize(query.DefaultPageSize);

        var counts = await queue.CountsAsync(cancellationToken);
        var pendingCount = counts.GetValueOrDefault(JobStatus.Pending);
        var runningCount = counts.GetValueOrDefault(JobStatus.Running);
        var succeededCount = counts.GetValueOrDefault(JobStatus.Succeeded);
        var failedCount = counts.GetValueOrDefault(JobStatus.Failed) + counts.GetValueOrDefault(JobStatus.Dead);
        var all = counts.Values.Sum();

        var current = listQuery.Text("status") is { } raw && raw is StatusKeys.Pending or StatusKeys.Running or StatusKeys.Succeeded or StatusKeys.Failed ? raw : null;
        var tabs = new List<JobStatusTab>
        {
            new(null, translator["PatternsPanel.All"].Value, all, listQuery.With("status", null), current is null),
            new(StatusKeys.Pending, translator["JobList.Pending"].Value, pendingCount, listQuery.With("status", StatusKeys.Pending), current == StatusKeys.Pending),
            new(StatusKeys.Running, translator["JobList.Running"].Value, runningCount, listQuery.With("status", StatusKeys.Running), current == StatusKeys.Running),
            new(StatusKeys.Succeeded, translator["JobList.Success"].Value, succeededCount, listQuery.With("status", StatusKeys.Succeeded), current == StatusKeys.Succeeded),
            new(StatusKeys.Failed, translator["JobList.Failed"].Value, failedCount, listQuery.With("status", StatusKeys.Failed), current == StatusKeys.Failed),
        };

        IReadOnlyList<string> statuses = current switch
        {
            StatusKeys.Pending => [JobStatus.Pending],
            StatusKeys.Running => [JobStatus.Running],
            StatusKeys.Succeeded => [JobStatus.Succeeded],
            StatusKeys.Failed => [JobStatus.Failed, JobStatus.Dead],
            _ => [],
        };

        var selectedType = listQuery.Text("type");
        var page = await queue.QueryAsync(new JobQuery { Statuses = statuses, Type = selectedType, Page = listQuery.Page, PageSize = listQuery.PageSize }, cancellationToken);
        var rows = page.Items.Select(job => BuildRow(job, listQuery)).ToList();

        var typeOptions = new List<NpOption> { new("", translator["JobList.AllTypes"].Value) };
        typeOptions.AddRange(registry.All.Select(static d => new NpOption(d.Type, d.Type)));

        JobDetailModel? detail = null;
        if (query.Text("job") is { } jobRaw && long.TryParse(jobRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var jobId) && await queue.GetAsync(jobId, cancellationToken) is { } found)
        {
            detail = BuildDetail(found);
        }

        JobEnqueueModel? enqueue = null;
        if (query.Text("enqueue") == "1")
        {
            var enqueueTypes = new List<NpOption>(registry.All.Select(static d => new NpOption(d.Type, d.Type))) { new("", translator["JobList.Other"].Value) };
            enqueue = new JobEnqueueModel
            {
                Types = enqueueTypes,
                SelectedType = query.Text("type") ?? (enqueueTypes.Count > 1 ? enqueueTypes[0].Value : ""),
                CustomType = query.Text("customType") ?? "",
                Payload = query.Text("payload") ?? "{}",
                RunAtLocal = query.Text("runAt"),
                UniqueKey = query.Text("uniqueKey"),
                Errors = Errors(query),
            };
        }

        return new JobListModel
        {
            Query = listQuery,
            Tabs = tabs,
            TypeFilterOptions = typeOptions,
            SelectedType = selectedType,
            Rows = rows,
            Page = page,
            Detail = detail,
            Enqueue = enqueue,
        };
    }

    /// <summary>把保存失败的原因拼进地址（动作端点回跳时用 <c>|</c> 分隔）。</summary>
    /// <param name="messages">原因。</param>
    /// <returns>查询串里的值。</returns>
    public static string Pack(IReadOnlyList<string> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return string.Join('|', messages.Where(static m => !string.IsNullOrWhiteSpace(m)));
    }

    /// <summary>某个状态的文字与色调。</summary>
    /// <param name="status">状态。</param>
    /// <param name="translator">翻译器。</param>
    /// <returns>文字与色调。</returns>
    public static (string Label, NpTone Tone) Describe(string status, IStringLocalizer translator) => status switch
    {
        JobStatus.Pending => (translator["JobList.Pending"].Value, NpTone.Neutral),
        JobStatus.Running => (translator["JobList.Running"].Value, NpTone.Info),
        JobStatus.Succeeded => (translator["JobList.Success"].Value, NpTone.Success),
        JobStatus.Failed => (translator["JobList.Failed"].Value, NpTone.Danger),
        JobStatus.Dead => (translator["JobList.DeadLetters"].Value, NpTone.Danger),
        _ => (status, NpTone.Neutral),
    };

    private static IReadOnlyList<string> Errors(ListQuery query) =>
        query.Text("error") is { } packed ? [.. packed.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [];

    private JobRow BuildRow(Job job, ListQuery listQuery)
    {
        var (label, tone) = Describe(job.Status, translator);
        var (pluginLabel, pluginUrl) = PluginInfo(job.PluginId);
        return new JobRow
        {
            Job = job,
            PluginLabel = pluginLabel,
            PluginUrl = pluginUrl,
            StatusLabel = label,
            StatusTone = tone,
            Running = job.Status == JobStatus.Running,
            DetailUrl = listQuery.With("job", job.Id.ToString(CultureInfo.InvariantCulture), resetPage: false),
            CanRetry = job.Status is JobStatus.Failed or JobStatus.Dead,
            CanDelete = job.Status != JobStatus.Running,
        };
    }

    private JobDetailModel BuildDetail(Job job)
    {
        var (label, tone) = Describe(job.Status, translator);
        var (pluginLabel, pluginUrl) = PluginInfo(job.PluginId);
        return new JobDetailModel
        {
            Job = job,
            PluginLabel = pluginLabel,
            PluginUrl = pluginUrl,
            StatusLabel = label,
            StatusTone = tone,
            PayloadJson = JsonSerializer.Serialize(job.Payload, JsonOptions),
            CanRetry = job.Status is JobStatus.Failed or JobStatus.Dead,
            CanDelete = job.Status != JobStatus.Running,
        };
    }

    private (string Label, string? Url) PluginInfo(string pluginId)
    {
        if (string.Equals(pluginId, RegistrySet.CorePluginId, StringComparison.Ordinal))
        {
            return (translator["JobList.Core"].Value, null);
        }

        var descriptors = catalog.Find(pluginId);
        var name = descriptors.Count > 0 ? descriptors[0].Manifest.Name : null;
        return (string.IsNullOrEmpty(name) ? pluginId : name, AdminPaths.PluginDetail(pluginId));
    }
}
