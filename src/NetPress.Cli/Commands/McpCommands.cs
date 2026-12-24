using System.CommandLine;
using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Modules.Mcp;
using NetPress.Users;

namespace NetPress.Cli.Commands;

/// <summary>本地 MCP 服务命令：<c>netpress mcp serve --user &lt;用户名&gt; [--scope &lt;能力&gt;...]</c>（STDIO 传输，对标 WP-CLI）。</summary>
internal static class McpCommands
{
    public static Command Create(CommandContext context)
    {
        var command = new Command("mcp", "通过 STDIO 向本地 AI 客户端暴露站点 MCP 服务");
        command.Subcommands.Add(Serve(context));
        return command;
    }

    private static Command Serve(CommandContext context)
    {
        var userOption = new Option<string>("--user") { Description = "以该站点用户身份执行 MCP 请求（必填，禁止以系统超级身份运行）", Required = true };
        var scopeOption = new Option<string[]>("--scope")
        {
            Description = "可选：限制本会话允许的业务能力范围（可重复）",
            AllowMultipleArgumentsPerToken = true,
            Arity = ArgumentArity.OneOrMore,
        };
        var command = new Command("serve", "以标准输入输出（STDIO）运行本地 MCP 服务，所有日志写往标准错误");
        command.Options.Add(userOption);
        command.Options.Add(scopeOption);
        command.SetAction((parse, ct) => ServeAsync(
            context.Settings(parse),
            context.Output,
            context.Error,
            parse.GetValue(userOption)!,
            parse.GetValue(scopeOption) ?? [],
            Console.OpenStandardInput(),
            Console.OpenStandardOutput(),
            ct));
        return command;
    }

    internal static async Task<int> ServeAsync(
        CliSettings settings,
        TextWriter outputText,
        TextWriter errorText,
        string userName,
        string[] scopes,
        Stream input,
        Stream output,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userName))
        {
            await errorText.WriteLineAsync("必须通过 --user 指定执行身份的用户名。");
            return CliApp.Failed;
        }

        if (scopes.Any(string.IsNullOrWhiteSpace))
        {
            await errorText.WriteLineAsync("能力范围不能为空；如需使用用户全部权限请省略 --scope，否则请传入有效的能力名称。");
            return CliApp.Failed;
        }

        var normalizedScopes = scopes
            .Select(static s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (normalizedScopes.Any(static s => s.Any(char.IsWhiteSpace)))
        {
            await errorText.WriteLineAsync("能力范围不能包含空白字符。");
            return CliApp.Failed;
        }

        // STDIO 为独立长驻 CLI 进程：禁用进程内身份快照缓存，确保跨进程降权/改角色对下一次请求实时生效。
        await using var runtime = CliRuntime.Create(settings, outputText, errorText, logToStandardError: true, disableAuthCache: true);
        if (!await runtime.EnsureShellAsync(cancellationToken))
        {
            return CliApp.Failed;
        }

        var shell = runtime.ShellHost.Current;
        var mcpPlugin = shell.Descriptor.Plugins.FirstOrDefault(static p => string.Equals(p.Id, "netpress.mcp", StringComparison.Ordinal));
        if (string.IsNullOrEmpty(mcpPlugin.Id))
        {
            await errorText.WriteLineAsync("当前站点未启用内置模块 netpress.mcp，请先执行 `netpress plugin enable netpress.mcp`。");
            return CliApp.Failed;
        }

        var trimmedUserName = userName.Trim();
        long userId;
        await using (var verifyScope = shell.Services.CreateAsyncScope())
        {
            var users = verifyScope.ServiceProvider.GetRequiredService<IUserDirectory>();
            var initialUser = await users.FindByNameAsync(trimmedUserName, cancellationToken);
            if (initialUser is null || initialUser.IsLockedOut)
            {
                await errorText.WriteLineAsync($"用户「{trimmedUserName}」不存在或已被锁定，无法启动本地 MCP 服务。");
                return CliApp.Failed;
            }

            userId = initialUser.Id;
        }

        try
        {
            await McpPlugin.RunStdioAsync(
                shell.Services,
                mcpPlugin.Version.ToString(),
                input,
                output,
                (services, ct) => ResolvePrincipalByIdAsync(services, userId, normalizedScopes, ct),
                cancellationToken);
            return CliApp.Ok;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return CliApp.Ok;
        }
        catch (Exception ex)
        {
            await errorText.WriteLineAsync($"MCP STDIO 服务异常终止：{ex.Message}");
            return CliApp.Failed;
        }
    }

    private static async ValueTask<ClaimsPrincipal?> ResolvePrincipalByIdAsync(
        IServiceProvider services,
        long userId,
        string[] scopes,
        CancellationToken cancellationToken)
    {
        // 启动时已锁定不可变 userId，每次请求按 ID 回查账户，避免用户改名/删除后被同名新账号接管长连接。
        var users = services.GetRequiredService<IUserDirectory>();
        var user = await users.GetAsync(userId, cancellationToken);
        if (user is null || user.IsLockedOut)
        {
            return null;
        }

        var claims = new List<Claim>(user.Roles.Count + 4)
        {
            new(NetPressClaims.UserId, user.Id.ToString(CultureInfo.InvariantCulture)),
            new(NetPressClaims.UserName, user.UserName),
        };
        foreach (var role in user.Roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        if (scopes.Length > 0)
        {
            claims.Add(new Claim(NetPressClaims.TokenScopes, string.Join(' ', scopes)));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "NetPressCliMcp", NetPressClaims.UserName, ClaimTypes.Role));
    }
}
