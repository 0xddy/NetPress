using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Settings;

namespace NetPress.Plugins.WebMonitor;

/// <summary>Web Monitor 的持久化配置。</summary>
public sealed class WebMonitorSettings
{
    /// <summary>乐观并发版本号。</summary>
    public int Version { get; set; } = 1;

    /// <summary>监控总开关。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>是否允许在非 Development 环境下向管理员注入监控脚本（默认仅 Development 生效）。</summary>
    public bool AllowInProduction { get; set; }

    /// <summary>是否在管理后台（<c>/admin/*</c>）启用监控。</summary>
    public bool EnableAdmin { get; set; } = true;

    /// <summary>是否在前台主题页启用监控（仅对登录且拥有 <c>web-monitor:use</c> 的管理员生效）。</summary>
    public bool EnableFrontend { get; set; } = true;

    /// <summary>是否启用实时交互监控（点击卡顿、误选文本、死点击、禁用光标）。</summary>
    public bool MonitorInteractions { get; set; } = true;

    /// <summary>是否启用 NPUI 控件与表单契约检查（裸原生控件、重复 ID、悬空标签、弹窗关闭项）。</summary>
    public bool MonitorNpuiContract { get; set; } = true;

    /// <summary>是否启用布局与媒体异常检查（横向溢出、破图、失真图片、标签异常折行）。</summary>
    public bool MonitorLayout { get; set; } = true;

    /// <summary>是否启用运行时异常与接口监控（未捕获错误、console.error、4xx/5xx、慢接口）。</summary>
    public bool MonitorRuntime { get; set; } = true;

    /// <summary>是否显示右下角悬浮胶囊（关闭后仍可通过 <c>window.__npWebMonitor</c> 无头读取）。</summary>
    public bool ShowFloatingBadge { get; set; } = true;

    /// <summary>交互卡顿警告阈值（毫秒，范围 30–2000）。</summary>
    public int InteractionWarnMs { get; set; } = 100;

    /// <summary>慢请求警告阈值（毫秒，范围 100–10000）。</summary>
    public int SlowRequestMs { get; set; } = 800;

    /// <summary>判断当前环境与配置组合下是否允许注入 Web Monitor。</summary>
    public static bool IsEffectiveActive(WebMonitorSettings settings, bool isDevelopment, bool configAllowsProduction)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Enabled && (isDevelopment || configAllowsProduction || settings.AllowInProduction);
    }

    /// <summary>组装前端脚本读取的只读 <c>data-*</c> 属性（纯 ASCII 标量，零额外 HTTP 请求）。</summary>
    public static IReadOnlyDictionary<string, string> BuildDataAttributes(string mode, WebMonitorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var flags = new List<string>(4);
        if (settings.MonitorInteractions)
        {
            flags.Add("interactions");
        }

        if (settings.MonitorNpuiContract)
        {
            flags.Add("npui");
        }

        if (settings.MonitorLayout)
        {
            flags.Add("layout");
        }

        if (settings.MonitorRuntime)
        {
            flags.Add("runtime");
        }

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["data-np-wm"] = mode,
            ["data-np-wm-flags"] = string.Join(',', flags),
            ["data-np-wm-badge"] = settings.ShowFloatingBadge ? "1" : "0",
            ["data-np-wm-interaction-ms"] = settings.InteractionWarnMs.ToString(CultureInfo.InvariantCulture),
            ["data-np-wm-slow-ms"] = settings.SlowRequestMs.ToString(CultureInfo.InvariantCulture),
        };
    }
}

/// <summary>后台 API 返回的 Web Monitor 设置与运行态快照。</summary>
public sealed class WebMonitorSettingsResponse
{
    /// <summary>当前配置。</summary>
    public WebMonitorSettings Settings { get; set; } = new();

    /// <summary>当前宿主是否处于 Development 环境。</summary>
    public bool IsDevelopment { get; set; }

    /// <summary>是否由宿主配置项强制允许在非 Development 环境运行。</summary>
    public bool ConfigAllowsProduction { get; set; }

    /// <summary>当前整体是否处于有效注入状态。</summary>
    public bool EffectiveActive { get; set; }

    /// <summary>当前宿主环境名。</summary>
    public string EnvironmentName { get; set; } = "";
}

/// <summary>更新 Web Monitor 配置的请求体。</summary>
public sealed class WebMonitorSettingsUpdateRequest
{
    /// <summary>期望版本号（乐观并发校验；为 0 时跳过校验）。</summary>
    public int ExpectedVersion { get; set; }

    /// <summary>监控总开关。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>允许在非 Development 环境下向管理员注入监控脚本。</summary>
    public bool AllowInProduction { get; set; }

    /// <summary>在后台启用。</summary>
    public bool EnableAdmin { get; set; } = true;

    /// <summary>在前台启用。</summary>
    public bool EnableFrontend { get; set; } = true;

    /// <summary>启用实时交互监控。</summary>
    public bool MonitorInteractions { get; set; } = true;

    /// <summary>启用 NPUI 控件与表单契约检查。</summary>
    public bool MonitorNpuiContract { get; set; } = true;

    /// <summary>启用布局与媒体异常检查。</summary>
    public bool MonitorLayout { get; set; } = true;

    /// <summary>启用运行时异常与接口监控。</summary>
    public bool MonitorRuntime { get; set; } = true;

    /// <summary>显示右下角悬浮胶囊。</summary>
    public bool ShowFloatingBadge { get; set; } = true;

    /// <summary>交互卡顿警告阈值（毫秒）。</summary>
    public int InteractionWarnMs { get; set; } = 100;

    /// <summary>慢请求警告阈值（毫秒）。</summary>
    public int SlowRequestMs { get; set; } = 800;
}

/// <summary>Web Monitor JSON 源生成上下文。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(WebMonitorSettings))]
[JsonSerializable(typeof(WebMonitorSettingsResponse))]
[JsonSerializable(typeof(WebMonitorSettingsUpdateRequest))]
internal sealed partial class WebMonitorJsonContext : JsonSerializerContext;

/// <summary>
/// 读写并规范化 Web Monitor 配置（请求作用域内缓存一次，跨请求直接读持久化存储，保证多实例部署即时一致）。
/// </summary>
internal sealed class WebMonitorSettingsStore(
    ISettingStore store,
    IDistributedLock locks,
    ILogger<WebMonitorSettingsStore> logger,
    IHostEnvironment? environment = null,
    IConfiguration? configuration = null)
{
    private WebMonitorSettings? _cached;

    /// <summary>当前宿主是否处于 Development 环境。</summary>
    public bool IsDevelopment => environment?.IsDevelopment() ?? false;

    /// <summary>是否由宿主配置允许在非 Development 环境下运行。</summary>
    public bool ConfigAllowsProduction => string.Equals(configuration?[WebMonitorIds.AllowInProductionConfigKey], "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>当前宿主环境名。</summary>
    public string EnvironmentName => environment?.EnvironmentName ?? Environments.Production;

    /// <summary>当前请求内判断配置是否有效激活。</summary>
    public bool IsActive(WebMonitorSettings settings) =>
        WebMonitorSettings.IsEffectiveActive(settings, IsDevelopment, ConfigAllowsProduction);

    /// <summary>读取当前持久化配置（同一请求内复用，多实例部署始终读取最新持久化状态）。</summary>
    public async Task<WebMonitorSettings> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        _cached = await ReadDirectAsync(cancellationToken);
        return _cached;
    }

    /// <summary>更新配置；版本号不匹配时返回 <see langword="null"/>。</summary>
    public async Task<WebMonitorSettings?> SaveAsync(WebMonitorSettingsUpdateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var lease = await locks.AcquireAsync(WebMonitorIds.SettingsLock, cancellationToken);
        var current = await ReadDirectAsync(cancellationToken);
        if (request.ExpectedVersion > 0 && current.Version != request.ExpectedVersion)
        {
            return null;
        }

        var next = Normalize(new WebMonitorSettings
        {
            Version = current.Version + 1,
            Enabled = request.Enabled,
            AllowInProduction = request.AllowInProduction,
            EnableAdmin = request.EnableAdmin,
            EnableFrontend = request.EnableFrontend,
            MonitorInteractions = request.MonitorInteractions,
            MonitorNpuiContract = request.MonitorNpuiContract,
            MonitorLayout = request.MonitorLayout,
            MonitorRuntime = request.MonitorRuntime,
            ShowFloatingBadge = request.ShowFloatingBadge,
            InteractionWarnMs = request.InteractionWarnMs,
            SlowRequestMs = request.SlowRequestMs,
        });

        var json = JsonSerializer.SerializeToElement(next, WebMonitorJsonContext.Default.WebMonitorSettings);
        await store.SaveAsync(WebMonitorIds.SettingsKey, json, WebMonitorIds.Plugin, cancellationToken);
        _cached = next;
        return next;
    }

    /// <summary>组装带运行态信息的响应体。</summary>
    public WebMonitorSettingsResponse ToResponse(WebMonitorSettings settings) => new()
    {
        Settings = settings,
        IsDevelopment = IsDevelopment,
        ConfigAllowsProduction = ConfigAllowsProduction,
        EffectiveActive = IsActive(settings),
        EnvironmentName = EnvironmentName,
    };

    private async Task<WebMonitorSettings> ReadDirectAsync(CancellationToken cancellationToken)
    {
        var raw = await store.GetAsync(WebMonitorIds.SettingsKey, cancellationToken);
        if (raw is not { } element)
        {
            return new WebMonitorSettings();
        }

        try
        {
            return Normalize(element.Deserialize(WebMonitorJsonContext.Default.WebMonitorSettings) ?? new WebMonitorSettings());
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "读取 Web Monitor 配置失败，已回退默认配置。");
            return new WebMonitorSettings();
        }
    }

    private static WebMonitorSettings Normalize(WebMonitorSettings value) => new()
    {
        Version = Math.Max(1, value.Version),
        Enabled = value.Enabled,
        AllowInProduction = value.AllowInProduction,
        EnableAdmin = value.EnableAdmin,
        EnableFrontend = value.EnableFrontend,
        MonitorInteractions = value.MonitorInteractions,
        MonitorNpuiContract = value.MonitorNpuiContract,
        MonitorLayout = value.MonitorLayout,
        MonitorRuntime = value.MonitorRuntime,
        ShowFloatingBadge = value.ShowFloatingBadge,
        InteractionWarnMs = Math.Clamp(value.InteractionWarnMs, 30, 2000),
        SlowRequestMs = Math.Clamp(value.SlowRequestMs, 100, 10000),
    };
}
