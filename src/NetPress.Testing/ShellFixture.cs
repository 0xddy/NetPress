using Microsoft.Extensions.Time.Testing;

namespace NetPress.Testing;

/// <summary>
/// 内存站点夹具。阶段 2 随 Shell 构建器补全 <c>CreateSiteAsync(plugins: [...])</c>；
/// 现在只提供可控时钟，供早期测试统一使用。
/// </summary>
public sealed class ShellFixture : IAsyncDisposable
{
    /// <summary>可控时钟，初始为 2026-01-01T00:00:00Z。</summary>
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
