using System.Text.RegularExpressions;
using Cronos;
using NetPress.Kernel.Shells;

namespace NetPress.Jobs;

/// <summary>核心的任务注册表，每个 Shell 一份：核心任务先登记，插件在 <c>Configure</c> 里加自己的。冻结后只读。</summary>
public sealed partial class JobRegistry : IJobRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<JobDefinition> _definitions = [];

    /// <inheritdoc />
    public string Name => "jobs";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<JobDefinition> All => _definitions;

    /// <inheritdoc />
    public void Add<THandler, TPayload>(string type, int maxAttempts = 5)
        where THandler : IJobHandler<TPayload> =>
        Add(new JobDefinition(type, typeof(THandler), typeof(TPayload), null, maxAttempts), RegistrySet.CorePluginId);

    /// <inheritdoc />
    public void AddRecurring<TJob>(string type, string cron, int maxAttempts = 3)
        where TJob : IJob =>
        Add(new JobDefinition(type, typeof(TJob), null, cron, maxAttempts), RegistrySet.CorePluginId);

    /// <inheritdoc />
    public JobDefinition? Find(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _definitions.Find(d => d.Type == type);
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    /// <summary>任务类型名是否合法。</summary>
    /// <param name="type">类型名。</param>
    /// <returns>合法为 <see langword="true"/>。</returns>
    public static bool IsValidType(string? type) => type is not null && type.Length <= 100 && TypePattern().IsMatch(type);

    private void Add(JobDefinition definition, string pluginId)
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("任务注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记");
        }

        if (!IsValidType(definition.Type))
        {
            throw new ArgumentException($"任务类型名「{definition.Type}」不合法：小写字母开头，只能含小写字母、数字、点、连字符", nameof(definition));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(definition.MaxAttempts, 1);
        if (definition.Cron is { } cron)
        {
            try
            {
                CronExpression.Parse(cron);
            }
            catch (CronFormatException ex)
            {
                throw new ArgumentException($"任务 {definition.Type} 的 Cron 表达式「{cron}」不合法：{ex.Message}", nameof(definition), ex);
            }
        }

        if (Find(definition.Type) is { } existing)
        {
            throw new InvalidOperationException($"任务类型 {definition.Type} 已由 {existing.PluginId} 登记");
        }

        _definitions.Add(definition with { PluginId = pluginId });
    }

    [GeneratedRegex("^[a-z][a-z0-9.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex TypePattern();

    private sealed class PluginView(JobRegistry core, string pluginId) : IJobRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<JobDefinition> All => core.All;

        public void Add<THandler, TPayload>(string type, int maxAttempts = 5)
            where THandler : IJobHandler<TPayload> =>
            core.Add(new JobDefinition(type, typeof(THandler), typeof(TPayload), null, maxAttempts), pluginId);

        public void AddRecurring<TJob>(string type, string cron, int maxAttempts = 3)
            where TJob : IJob =>
            core.Add(new JobDefinition(type, typeof(TJob), null, cron, maxAttempts), pluginId);

        public JobDefinition? Find(string type) => core.Find(type);
    }
}
