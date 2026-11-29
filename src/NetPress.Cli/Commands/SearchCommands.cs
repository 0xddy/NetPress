using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Routing;
using NetPress.Search;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress search status / rebuild / query</c>：查看当前全文搜索引擎状态、重建索引或执行检索测试。</summary>
internal static class SearchCommands
{
    public static Command Create(CommandContext context)
    {
        var search = new Command("search", "全文检索：查看引擎状态、重建索引、执行检索");
        search.Subcommands.Add(StatusCommand(context));
        search.Subcommands.Add(RebuildCommand(context));
        search.Subcommands.Add(QueryCommand(context));
        return search;
    }

    private static Command StatusCommand(CommandContext context)
    {
        var command = new Command("status", "查看当前生效的搜索引擎、健康状态与索引文档数");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<ISearchIndexManager>();
            var status = await manager.GetStatusAsync(cancellationToken);
            var healthText = status.Healthy ? "正常" : "异常";
            var countText = status.DocumentCount?.ToString(CultureInfo.InvariantCulture) ?? "未知";
            await runtime.Output.WriteLineAsync($"引擎：{status.Provider}，状态：{healthText}，已索引文档：{countText}");
            if (!string.IsNullOrWhiteSpace(status.Message))
            {
                await runtime.Output.WriteLineAsync($"说明：{status.Message}");
            }

            return status.Healthy ? CliApp.Ok : CliApp.Failed;
        });
        return command;
    }

    private static Command RebuildCommand(CommandContext context)
    {
        var type = new Option<string?>("--type") { Description = "仅重建指定内容类型（如 post）；省略则清空并全量重建" };
        var command = new Command("rebuild", "重建站点或指定类型的全文索引");
        command.Options.Add(type);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var manager = scope.ServiceProvider.GetRequiredService<ISearchIndexManager>();
            try
            {
                var result = await manager.RebuildAsync(parse.GetValue(type), cancellationToken);
                await runtime.Output.WriteLineAsync(
                    $"重建完成：引擎 {result.Provider}，已索引 {result.Indexed} 篇，跳过 {result.Skipped} 篇，耗时 {(long)Math.Round(result.Elapsed.TotalMilliseconds)}ms");
                return CliApp.Ok;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await runtime.Error.WriteLineAsync($"全文索引重建失败：{ex.Message}");
                return CliApp.Failed;
            }
        });
        return command;
    }

    private static Command QueryCommand(CommandContext context)
    {
        var query = new Argument<string>("query") { Description = "搜索词" };
        var type = new Option<string?>("--type") { Description = "限定内容类型" };
        var page = new Option<int>("--page") { Description = "页码", DefaultValueFactory = static _ => 1 };
        var pageSize = new Option<int>("--page-size") { Description = "每页条数", DefaultValueFactory = static _ => 10 };

        var command = new Command("query", "使用当前生效的全文搜索引擎执行查询");
        command.Arguments.Add(query);
        command.Options.Add(type);
        command.Options.Add(page);
        command.Options.Add(pageSize);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var term = parse.GetValue(query);
            if (string.IsNullOrWhiteSpace(term))
            {
                await context.Error.WriteLineAsync("请提供非空的搜索词。");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var provider = scope.ServiceProvider.GetRequiredService<ISearchProvider>();
            var types = scope.ServiceProvider.GetRequiredService<IContentTypeRegistry>();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();

            var typeValue = parse.GetValue(type);
            var publicTypes = types.All
                .Where(t => t.IsPublic && (typeValue is null || string.Equals(t.Name, typeValue, StringComparison.Ordinal)))
                .Select(static t => t.Name)
                .ToArray();

            var result = await provider.SearchAsync(new SearchRequest
            {
                Query = term,
                Types = publicTypes,
                Statuses = [ContentStatus.Published],
                Page = Math.Max(parse.GetValue(page), 1),
                PageSize = Math.Clamp(parse.GetValue(pageSize), 1, 50),
                IncludeSnippets = true,
            }, cancellationToken);

            await runtime.Output.WriteLineAsync($"引擎：{result.Provider}，命中 {result.Total} 条（第 {result.Page} 页）");
            if (result.Hits.Count > 0)
            {
                var loaded = await contents.QueryAsync(new ContentQuery
                {
                    Ids = [.. result.Hits.Select(static h => h.ContentId)],
                    Statuses = [ContentStatus.Published, ContentStatus.Private],
                    PageSize = result.Hits.Count,
                    NoCache = true,
                }, cancellationToken);
                var byId = loaded.Items.ToDictionary(static c => c.Id);
                foreach (var hit in result.Hits)
                {
                    if (!byId.TryGetValue(hit.ContentId, out var content))
                    {
                        continue;
                    }

                    var url = router.PermalinkFor(content) ?? "";
                    await runtime.Output.WriteLineAsync($"  #{content.Id} [{content.Type}] ({hit.Score:0.###}) {content.Title} {url}");
                    if (!content.IsProtected && !string.IsNullOrWhiteSpace(hit.Snippet))
                    {
                        await runtime.Output.WriteLineAsync($"      {hit.Snippet}");
                    }
                }
            }

            return CliApp.Ok;
        });
        return command;
    }
}
