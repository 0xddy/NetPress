using System.CommandLine;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Users;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress oauth create / list / delete</c>：管理 OAuth 公共客户端。</summary>
internal static class OAuthCommands
{
    public static Command Create(CommandContext context)
    {
        var oauth = new Command("oauth", "OAuth 应用管理");
        oauth.Subcommands.Add(CreateCommand(context));
        oauth.Subcommands.Add(ListCommand(context));
        oauth.Subcommands.Add(DeleteCommand(context));
        return oauth;
    }

    private static Command CreateCommand(CommandContext context)
    {
        var name = new Option<string>("--name") { Description = "应用名称", Required = true };
        var redirectUris = new Option<string[]>("--redirect-uri") { Description = "回调地址（HTTPS、回环 HTTP 或 RFC 8252 反向域名私有协议），可重复", Required = true, Arity = ArgumentArity.OneOrMore };
        var scopes = new Option<string[]>("--scope") { Description = "允许申请的能力或协议范围（如 offline_access），可重复", Arity = ArgumentArity.OneOrMore };
        var command = new Command("create", "登记 OAuth 公共客户端并打印客户端标识");
        command.Options.Add(name);
        command.Options.Add(redirectUris);
        command.Options.Add(scopes);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            try
            {
                var created = await scope.ServiceProvider.GetRequiredService<IOAuthApplicationService>().CreateAsync(new OAuthApplicationDraft
                {
                    Name = parse.GetValue(name)!,
                    RedirectUris = parse.GetValue(redirectUris)!,
                    Scopes = parse.GetValue(scopes) ?? [],
                }, cancellationToken);
                await runtime.Output.WriteLineAsync($"已创建 OAuth 应用「{created.Name}」");
                await runtime.Output.WriteLineAsync(created.ClientId);
                return CliApp.Ok;
            }
            catch (Exception ex) when (ex is UserException or ArgumentException)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }
        });
        return command;
    }

    private static Command ListCommand(CommandContext context)
    {
        var command = new Command("list", "列出所有已登记的 OAuth 应用");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var applications = await scope.ServiceProvider.GetRequiredService<IOAuthApplicationService>().ListAsync(cancellationToken);
            await runtime.Output.WriteLineAsync($"OAuth 应用 {applications.Count} 个");
            foreach (var application in applications)
            {
                var capabilityScopes = application.Scopes.Where(static scope => !string.Equals(scope, "offline_access", StringComparison.Ordinal)).ToArray();
                var allowOffline = application.Scopes.Contains("offline_access", StringComparer.Ordinal);
                await runtime.Output.WriteLineAsync($"  {application.ClientId}「{application.Name}」");
                await runtime.Output.WriteLineAsync($"    回调地址 {string.Join("、", application.RedirectUris)}");
                await runtime.Output.WriteLineAsync($"    允许能力 {(capabilityScopes.Length == 0 ? "（无）" : string.Join("、", capabilityScopes))}");
                if (allowOffline)
                {
                    await runtime.Output.WriteLineAsync("    离线刷新 允许（offline_access）");
                }
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command DeleteCommand(CommandContext context)
    {
        var clientId = new Argument<string>("clientId") { Description = "客户端标识" };
        var command = new Command("delete", "删除 OAuth 应用及其令牌与授权");
        command.Arguments.Add(clientId);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var id = parse.GetValue(clientId)!;
            try
            {
                if (!await scope.ServiceProvider.GetRequiredService<IOAuthApplicationService>().DeleteAsync(id, cancellationToken))
                {
                    await runtime.Error.WriteLineAsync($"OAuth 应用 {id} 不存在");
                    return CliApp.Failed;
                }

                await runtime.Output.WriteLineAsync($"已删除 OAuth 应用 {id}");
                return CliApp.Ok;
            }
            catch (Exception ex) when (ex is UserException or ArgumentException)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }
        });
        return command;
    }
}
