using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Themes;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress theme template list / get / set / reset</c> 与 <c>theme region get / set / reset</c>：用户覆盖层（数据库里的模板）与区域内容。</summary>
internal static class ThemeContentCommands
{
    public static Command Templates(CommandContext context)
    {
        var template = new Command("template", "模板覆盖（五层查找的第一层，存库）");
        template.Subcommands.Add(TemplateList(context));
        template.Subcommands.Add(TemplateGet(context));
        template.Subcommands.Add(TemplateSet(context));
        template.Subcommands.Add(TemplateReset(context));
        return template;
    }

    public static Command Regions(CommandContext context)
    {
        var region = new Command("region", "区域内容（{% region %} 渲染的区块）");
        region.Subcommands.Add(RegionGet(context));
        region.Subcommands.Add(RegionSet(context));
        region.Subcommands.Add(RegionReset(context));
        return region;
    }

    private static Option<string> ThemeOption() => new("--theme") { Description = "主题 ID", Required = true };

    private static Command TemplateList(CommandContext context)
    {
        var theme = ThemeOption();
        var command = new Command("list", "列出某个主题的模板覆盖");
        command.Options.Add(theme);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var themeId = parse.GetValue(theme)!;
            var overrides = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().ListAsync(themeId, cancellationToken);
            await runtime.Output.WriteLineAsync($"主题 {themeId} 的模板覆盖 {overrides.Count} 个");
            foreach (var item in overrides)
            {
                await runtime.Output.WriteLineAsync($"  {item.Path}（{item.Content.Length} 字符，{item.UpdatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}Z）");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command TemplateGet(CommandContext context)
    {
        var theme = ThemeOption();
        var path = new Option<string>("--path") { Description = "主题包内的相对路径，如 templates/single.liquid", Required = true };
        var command = new Command("get", "打印一个模板覆盖的内容");
        command.Options.Add(theme);
        command.Options.Add(path);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var item = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().GetAsync(parse.GetValue(theme)!, parse.GetValue(path)!, cancellationToken);
            if (item is null)
            {
                await runtime.Error.WriteLineAsync("没有这个覆盖");
                return CliApp.Failed;
            }

            await runtime.Output.WriteAsync(item.Content);
            return CliApp.Ok;
        });
        return command;
    }

    private static Command TemplateSet(CommandContext context)
    {
        var theme = ThemeOption();
        var path = new Option<string>("--path") { Description = "主题包内的相对路径，如 templates/single.liquid", Required = true };
        var file = new Option<string?>("--file") { Description = "从文件读内容" };
        var content = new Option<string?>("--content") { Description = "直接给内容" };
        var command = new Command("set", "保存模板覆盖（先校验，错误即拒绝）");
        command.Options.Add(theme);
        command.Options.Add(path);
        command.Options.Add(file);
        command.Options.Add(content);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var text = parse.GetValue(content);
            if (parse.GetValue(file) is { } fileName)
            {
                if (!File.Exists(fileName))
                {
                    await context.Error.WriteLineAsync($"文件 {fileName} 不存在");
                    return CliApp.Failed;
                }

                text = await File.ReadAllTextAsync(fileName, cancellationToken);
            }

            if (text is null)
            {
                await context.Error.WriteLineAsync("要给 --file 或 --content");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var result = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync(parse.GetValue(theme)!, parse.GetValue(path)!, text, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("模板被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已保存 {result.Override!.ThemeId} 的覆盖 {result.Override.Path}{(result.Warnings.Count > 0 ? "；提示：" + string.Join("；", result.Warnings) : "")}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command TemplateReset(CommandContext context)
    {
        var theme = ThemeOption();
        var path = new Option<string>("--path") { Description = "主题包内的相对路径", Required = true };
        var command = new Command("reset", "删除模板覆盖，恢复主题文件");
        command.Options.Add(theme);
        command.Options.Add(path);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            if (!await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().DeleteAsync(parse.GetValue(theme)!, parse.GetValue(path)!, cancellationToken))
            {
                await runtime.Error.WriteLineAsync("没有这个覆盖");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已删除覆盖 {parse.GetValue(path)}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command RegionGet(CommandContext context)
    {
        var theme = ThemeOption();
        var region = new Option<string>("--region") { Description = "区域名", Required = true };
        var command = new Command("get", "打印区域的区块树 JSON");
        command.Options.Add(theme);
        command.Options.Add(region);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var item = await scope.ServiceProvider.GetRequiredService<IRegionStore>().GetAsync(parse.GetValue(theme)!, parse.GetValue(region)!, cancellationToken);
            if (item is null)
            {
                await runtime.Error.WriteLineAsync("区域没有内容");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync(item.Body.ToJson());
            return CliApp.Ok;
        });
        return command;
    }

    private static Command RegionSet(CommandContext context)
    {
        var theme = ThemeOption();
        var region = new Option<string>("--region") { Description = "区域名", Required = true };
        var text = new Option<string?>("--text") { Description = "纯文本：按段落变成段落区块" };
        var file = new Option<string?>("--file") { Description = "区块树 JSON 文件" };
        var command = new Command("set", "保存区域内容");
        command.Options.Add(theme);
        command.Options.Add(region);
        command.Options.Add(text);
        command.Options.Add(file);
        command.SetAction(async (parse, cancellationToken) =>
        {
            BlockTree body;
            if (parse.GetValue(file) is { } fileName)
            {
                if (!File.Exists(fileName))
                {
                    await context.Error.WriteLineAsync($"文件 {fileName} 不存在");
                    return CliApp.Failed;
                }

                body = BlockTree.Parse(await File.ReadAllTextAsync(fileName, cancellationToken));
            }
            else if (parse.GetValue(text) is { } plain)
            {
                body = BlockTree.FromText(plain);
            }
            else
            {
                await context.Error.WriteLineAsync("要给 --text 或 --file");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IRegionStore>().SaveAsync(parse.GetValue(theme)!, parse.GetValue(region)!, body, cancellationToken);
            await runtime.Output.WriteLineAsync($"已保存 {saved.ThemeId} 的区域 {saved.Region}（{saved.Body.Blocks.Count} 个区块）");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command RegionReset(CommandContext context)
    {
        var theme = ThemeOption();
        var region = new Option<string>("--region") { Description = "区域名", Required = true };
        var command = new Command("reset", "清空区域");
        command.Options.Add(theme);
        command.Options.Add(region);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            if (!await scope.ServiceProvider.GetRequiredService<IRegionStore>().DeleteAsync(parse.GetValue(theme)!, parse.GetValue(region)!, cancellationToken))
            {
                await runtime.Error.WriteLineAsync("区域本来就没有内容");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已清空区域 {parse.GetValue(region)}");
            return CliApp.Ok;
        });
        return command;
    }

    private static async Task<bool> ActivateAsync(CliRuntime runtime, CancellationToken cancellationToken)
    {
        var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
        return await runtime.ActivateAsync(descriptor, cancellationToken);
    }
}
