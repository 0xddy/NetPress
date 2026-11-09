using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetPress.Contents.Taxonomies;

namespace NetPress.Data;

/// <summary>
/// 站点设置落库后初始化默认术语。已安装的站点启动时也检查一遍，以补齐升级或新启用分类法缺少的术语。
/// </summary>
internal sealed partial class DefaultTermSeeder(
    IServiceScopeFactory scopes, ILogger<DefaultTermSeeder> logger, ITaxonomyRegistry? taxonomies = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (taxonomies is null)
            return;

        foreach (var taxonomy in taxonomies.All)
        {
            if (taxonomy.DefaultTerm is null)
            {
                continue;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ITermStore>().DefaultAsync(taxonomy.Name, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                DefaultTermUnavailable(logger, taxonomy.Name, ex);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 323, Level = LogLevel.Debug, Message = "没能确认分类法 {Taxonomy} 的默认术语")]
    private static partial void DefaultTermUnavailable(ILogger logger, string taxonomy, Exception exception);
}
