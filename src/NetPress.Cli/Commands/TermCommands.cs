using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Routing;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress term create / list</c>：起当前描述的 Shell，经 <see cref="ITermStore"/> 读写术语。</summary>
internal static class TermCommands
{
    public static Command Create(CommandContext context)
    {
        var term = new Command("term", "术语管理（分类、标签……）");
        term.Subcommands.Add(CreateCommand(context));
        term.Subcommands.Add(ListCommand(context));
        return term;
    }

    private static Command CreateCommand(CommandContext context)
    {
        var taxonomy = new Option<string>("--taxonomy") { Description = "分类法，如 category / tag", Required = true };
        var name = new Option<string>("--name") { Description = "名称", Required = true };
        var slug = new Option<string?>("--slug") { Description = "slug；缺省由名称生成" };
        var parent = new Option<string?>("--parent") { Description = "父术语的 slug（分层分类法）" };
        var description = new Option<string?>("--description") { Description = "描述" };
        var field = new Option<string[]>("--field") { Description = "字段值，name=value，可重复" };

        var command = new Command("create", "创建术语");
        command.Options.Add(taxonomy);
        command.Options.Add(name);
        command.Options.Add(slug);
        command.Options.Add(parent);
        command.Options.Add(description);
        command.Options.Add(field);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var router = scope.ServiceProvider.GetRequiredService<IPermalinkRouter>();
            var taxonomyName = parse.GetValue(taxonomy)!;
            try
            {
                long? parentId = null;
                if (parse.GetValue(parent) is { } parentSlug)
                {
                    var found = await store.FindAsync(taxonomyName, parentSlug, cancellationToken);
                    if (found is null)
                    {
                        await runtime.Error.WriteLineAsync($"分类法 {taxonomyName} 里没有 slug 为 {parentSlug} 的术语");
                        return CliApp.Failed;
                    }

                    parentId = found.Id;
                }

                var result = await store.SaveAsync(new TermDraft(taxonomyName)
                {
                    Name = parse.GetValue(name)!,
                    Slug = parse.GetValue(slug),
                    ParentId = parentId,
                    Description = parse.GetValue(description),
                    Fields = ContentCommands.ParseFields(parse.GetValue(field) ?? []),
                }, cancellationToken);
                if (result.Vetoed)
                {
                    await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                    return CliApp.Failed;
                }

                var saved = result.Term!;
                await runtime.Output.WriteLineAsync($"已创建 {saved.Taxonomy} 术语 #{saved.Id}「{saved.Name}」，slug {saved.Slug}，地址 {router.TermArchiveFor(saved.Taxonomy, saved.Slug) ?? "（不公开）"}");
                return CliApp.Ok;
            }
            catch (ContentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }
            catch (ArgumentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }
        });
        return command;
    }

    private static Command ListCommand(CommandContext context)
    {
        var taxonomy = new Option<string?>("--taxonomy") { Description = "只列某个分类法" };
        var command = new Command("list", "列出术语");
        command.Options.Add(taxonomy);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<ITermStore>();
            var taxonomies = scope.ServiceProvider.GetRequiredService<ITaxonomyRegistry>();
            var only = parse.GetValue(taxonomy);
            foreach (var definition in taxonomies.All.Where(t => only is null || t.Name == only))
            {
                var page = await store.QueryAsync(TermQuery.For(definition.Name).Paged(1, TermQuery.MaxPageSize), cancellationToken);
                var label = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Localization.IStringLocalizerFactory>().Create(definition.PluginId, string.Empty)[definition.Label].Value;
                await runtime.Output.WriteLineAsync($"{definition.Name}（{label}，{(definition.Hierarchical ? "分层" : "扁平")}，{page.Total} 个）");
                foreach (var term in page.Items)
                {
                    var parent = term.ParentId is { } parentId ? $"，父 #{parentId.ToString(CultureInfo.InvariantCulture)}" : "";
                    await runtime.Output.WriteLineAsync($"  #{term.Id} {term.Name} ({term.Slug}) 内容 {term.Count}{parent}");
                }
            }

            if (only is not null && taxonomies.Find(only) is null)
            {
                await runtime.Error.WriteLineAsync($"分类法 {only} 没有注册");
                return CliApp.Failed;
            }

            return CliApp.Ok;
        });
        return command;
    }
}
