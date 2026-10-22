using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Users;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress token create / list / revoke</c>：个人访问令牌（脚本、CI 用 <c>Authorization: Bearer np_…</c> 调 API）。明文只在创建时打印一次。</summary>
internal static class TokenCommands
{
    public static Command Create(CommandContext context)
    {
        var token = new Command("token", "个人访问令牌");
        token.Subcommands.Add(CreateCommand(context));
        token.Subcommands.Add(ListCommand(context));
        token.Subcommands.Add(RevokeCommand(context));
        return token;
    }

    private static Command CreateCommand(CommandContext context)
    {
        var user = new Option<string>("--user") { Description = "用户登录名", Required = true };
        var name = new Option<string>("--name") { Description = "令牌名字（如 ci）", Required = true };
        var scopes = new Option<string[]>("--scope") { Description = "限定能力，可重复；缺省不限" };
        var expires = new Option<DateTimeOffset?>("--expires") { Description = "过期时间（ISO 8601）；缺省不过期" };

        var command = new Command("create", "创建令牌并打印明文（只打印这一次）");
        command.Options.Add(user);
        command.Options.Add(name);
        command.Options.Add(scopes);
        command.Options.Add(expires);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var account = await users.FindByNameAsync(parse.GetValue(user)!, cancellationToken);
            if (account is null)
            {
                await runtime.Error.WriteLineAsync($"用户 {parse.GetValue(user)} 不存在");
                return CliApp.Failed;
            }

            try
            {
                var scopeList = parse.GetValue(scopes) is { Length: > 0 } given ? given : null;
                var created = await scope.ServiceProvider.GetRequiredService<IAccessTokenService>().CreateAsync(account.Id, parse.GetValue(name)!, scopeList, parse.GetValue(expires), cancellationToken);
                await runtime.Output.WriteLineAsync($"已为 {account.UserName} 创建令牌 #{created.Token.Id}「{created.Token.Name}」{(scopeList is null ? "（不限能力）" : "，能力：" + string.Join("、", scopeList))}{(created.Token.ExpiresAt is { } e ? "，" + e.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z 过期" : "")}");
                await runtime.Output.WriteLineAsync(created.Secret);
                return CliApp.Ok;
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
        var user = new Option<string>("--user") { Description = "用户登录名", Required = true };
        var command = new Command("list", "列出某个用户的令牌");
        command.Options.Add(user);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var account = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync(parse.GetValue(user)!, cancellationToken);
            if (account is null)
            {
                await runtime.Error.WriteLineAsync($"用户 {parse.GetValue(user)} 不存在");
                return CliApp.Failed;
            }

            var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
            var tokens = await scope.ServiceProvider.GetRequiredService<IAccessTokenService>().ListAsync(account.Id, cancellationToken);
            await runtime.Output.WriteLineAsync($"{account.UserName} 的令牌 {tokens.Count} 个");
            foreach (var token in tokens)
            {
                var state = token.RevokedAt is not null ? "已吊销" : token.ExpiresAt is { } e && e <= now ? "已过期" : "有效";
                await runtime.Output.WriteLineAsync($"  #{token.Id} {token.Name} np_{token.Prefix}_… {state}{(token.Scopes is { } s ? "，能力：" + string.Join("、", s) : "")}{(token.LastUsedAt is { } u ? "，最近使用 " + u.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z" : "")}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command RevokeCommand(CommandContext context)
    {
        var id = new Argument<long>("id") { Description = "令牌 ID" };
        var command = new Command("revoke", "吊销令牌");
        command.Arguments.Add(id);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var tokenId = parse.GetValue(id);
            if (!await scope.ServiceProvider.GetRequiredService<IAccessTokenService>().RevokeAsync(tokenId, null, cancellationToken))
            {
                await runtime.Error.WriteLineAsync($"令牌 #{tokenId} 不存在或已吊销");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"已吊销令牌 #{tokenId}");
            return CliApp.Ok;
        });
        return command;
    }
}
