using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Themes;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress theme option list / set</c>、<c>theme variation list / use</c>、<c>theme styles get / set / reset</c>：主题设置（选项值、风格变体、用户全局样式）。</summary>
internal static class ThemeSettingsCommands
{
    /// <summary>打印 JSON 用的序列化选项：不转义中文（默认编码器会把中文变成 \uXXXX）。</summary>
    private static readonly JsonSerializerOptions DisplayOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>某个值的 JSON 文本（给人看，不转义中文）。</summary>
    /// <param name="element">值。</param>
    /// <returns>JSON 文本。</returns>
    private static string RawText(JsonElement element) => JsonSerializer.Serialize(element, DisplayOptions);

    public static Command Options(CommandContext context)
    {
        var option = new Command("option", "主题选项（清单 options 声明，存库）");
        option.Subcommands.Add(OptionList(context));
        option.Subcommands.Add(OptionSet(context));
        return option;
    }

    public static Command Variations(CommandContext context)
    {
        var variation = new Command("variation", "风格变体（主题包 styles/{id}.json）");
        variation.Subcommands.Add(VariationList(context));
        variation.Subcommands.Add(VariationUse(context));
        return variation;
    }

    public static Command Styles(CommandContext context)
    {
        var styles = new Command("styles", "用户全局样式（叠在变体之上）");
        styles.Subcommands.Add(StylesGet(context));
        styles.Subcommands.Add(StylesSet(context));
        styles.Subcommands.Add(StylesReset(context));
        return styles;
    }

    private static Option<string> ThemeOption() => new("--theme") { Description = "主题 ID", Required = true };

    private static Command OptionList(CommandContext context)
    {
        var theme = ThemeOption();
        var command = new Command("list", "列出某个主题的选项与当前值");
        command.Options.Add(theme);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var themeId = parse.GetValue(theme)!;
            var settings = await store.GetAsync(themeId, cancellationToken);
            var declarations = store.Declarations(themeId);
            await runtime.Output.WriteLineAsync($"主题 {themeId} 的选项 {declarations.Count} 项");
            foreach (var declaration in declarations)
            {
                var group = declaration.Group is { } g ? $"，分组 {g}" : "";
                var current = CurrentValueText(settings.Options, declaration);
                await runtime.Output.WriteLineAsync($"  {declaration.Name}（{declaration.Type}，{declaration.Label}{group}）= {current}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static string CurrentValueText(JsonElement? options, ThemeOptionDeclaration declaration)
    {
        if (options is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(declaration.Name, out var stored))
        {
            return RawText(stored);
        }

        if (declaration.Default is { } @default)
        {
            return RawText(@default);
        }

        return "（未设置）";
    }

    private static Command OptionSet(CommandContext context)
    {
        var theme = ThemeOption();
        var name = new Option<string>("--name") { Description = "选项名", Required = true };
        var value = new Option<string>("--value") { Description = "值（先按 JSON 解析，失败就当字符串）", Required = true };
        var command = new Command("set", "设置一个选项的值（按声明校验）");
        command.Options.Add(theme);
        command.Options.Add(name);
        command.Options.Add(value);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var themeId = parse.GetValue(theme)!;
            var optionName = parse.GetValue(name)!;
            var raw = parse.GetValue(value)!;
            JsonElement parsedValue;
            try
            {
                parsedValue = JsonDocument.Parse(raw).RootElement.Clone();
            }
            catch (JsonException)
            {
                parsedValue = JsonSerializer.SerializeToElement(raw, DisplayOptions);
            }

            var current = await store.GetAsync(themeId, cancellationToken);
            var options = current.Options is { ValueKind: JsonValueKind.Object } o
                ? JsonNode.Parse(o.GetRawText())!.AsObject()
                : new JsonObject();
            options[optionName] = JsonNode.Parse(parsedValue.GetRawText());
            var result = await store.SaveAsync(themeId, current with { Options = JsonSerializer.SerializeToElement(options, DisplayOptions) }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var saved = result.Settings!.Options!.Value.GetProperty(optionName);
            await runtime.Output.WriteLineAsync($"已设置 {themeId} 的选项 {optionName} = {RawText(saved)}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command VariationList(CommandContext context)
    {
        var theme = ThemeOption();
        var command = new Command("list", "列出某个主题可选的风格变体");
        command.Options.Add(theme);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var themeId = parse.GetValue(theme)!;
            var settings = await store.GetAsync(themeId, cancellationToken);
            var variations = store.Variations(themeId);
            await runtime.Output.WriteLineAsync($"主题 {themeId} 的风格变体 {variations.Count} 个");
            foreach (var item in variations)
            {
                var mark = settings.Variation == item.Id ? "当前" : "    ";
                await runtime.Output.WriteLineAsync($"  [{mark}] {item.Id} {item.Title}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command VariationUse(CommandContext context)
    {
        var theme = ThemeOption();
        var id = new Option<string?>("--id") { Description = "风格变体 ID；不给或给 none 恢复主题默认" };
        var command = new Command("use", "切换风格变体");
        command.Options.Add(theme);
        command.Options.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var themeId = parse.GetValue(theme)!;
            var variationId = parse.GetValue(id);
            variationId = string.IsNullOrWhiteSpace(variationId) || variationId == "none" ? null : variationId;
            var current = await store.GetAsync(themeId, cancellationToken);
            var result = await store.SaveAsync(themeId, current with { Variation = variationId }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已切换 {themeId} 的风格变体为 {result.Settings!.Variation ?? "（默认）"}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command StylesGet(CommandContext context)
    {
        var theme = ThemeOption();
        var command = new Command("get", "打印用户全局样式 JSON");
        command.Options.Add(theme);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var settings = await store.GetAsync(parse.GetValue(theme)!, cancellationToken);
            if (settings.Styles is not { } styles)
            {
                await runtime.Error.WriteLineAsync("没有用户全局样式");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync(RawText(styles));
            return CliApp.Ok;
        });
        return command;
    }

    private static Command StylesSet(CommandContext context)
    {
        var theme = ThemeOption();
        var file = new Option<string>("--file") { Description = "用户全局样式 JSON 文件", Required = true };
        var command = new Command("set", "保存用户全局样式");
        command.Options.Add(theme);
        command.Options.Add(file);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var fileName = parse.GetValue(file)!;
            if (!File.Exists(fileName))
            {
                await context.Error.WriteLineAsync($"文件 {fileName} 不存在");
                return CliApp.Failed;
            }

            var element = JsonDocument.Parse(await File.ReadAllTextAsync(fileName, cancellationToken)).RootElement.Clone();

            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var themeId = parse.GetValue(theme)!;
            var current = await store.GetAsync(themeId, cancellationToken);
            var result = await store.SaveAsync(themeId, current with { Styles = element }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已保存 {themeId} 的用户全局样式");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command StylesReset(CommandContext context)
    {
        var theme = ThemeOption();
        var command = new Command("reset", "清除用户全局样式");
        command.Options.Add(theme);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            if (!await ActivateAsync(runtime, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IThemeSettingsStore>();
            var themeId = parse.GetValue(theme)!;
            var current = await store.GetAsync(themeId, cancellationToken);
            var result = await store.SaveAsync(themeId, current with { Styles = null }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已清除 {themeId} 的用户全局样式");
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
