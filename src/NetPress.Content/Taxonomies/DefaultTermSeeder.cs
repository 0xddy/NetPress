using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NetPress.Contents.Taxonomies;

/// <summary>
/// Shell 启动时确认每个声明了默认术语的分类法都有那一条（同 WordPress 装好就有「未分类」）：新站点装好后第一次启动时建，
/// 这个版本之前的站点升级后第一次启动时补，已经有了什么都不做。站点还没装（表不在）时跳过，等装好后的那次启动。
/// 平时用到默认术语的地方（保存内容、删术语、术语页）也会按需补，这里只是让它尽早出现。
/// </summary>
internal sealed class DefaultTermSeeder(ITaxonomyRegistry taxonomies, IServiceScopeFactory scopes, ILogger<DefaultTermSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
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
                ContentLog.DefaultTermUnavailable(logger, taxonomy.Name, ex);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
