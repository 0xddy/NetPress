using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Jobs;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress job list / run / retry / enqueue</c>：起当前描述的 Shell，经 <see cref="IJobQueue"/> 与 <see cref="IJobRunner"/> 操作任务队列。命令行进程不跑工作者，<c>job run</c> 手动跑一轮。</summary>
internal static class JobCommands
{
    public static Command Create(CommandContext context)
    {
        var job = new Command("job", "后台任务：队列查看、手动执行、重放死信、入队");
        job.Subcommands.Add(ListCommand(context));
        job.Subcommands.Add(RunCommand(context));
        job.Subcommands.Add(RetryCommand(context));
        job.Subcommands.Add(EnqueueCommand(context));
        return job;
    }

    private static Command ListCommand(CommandContext context)
    {
        var status = new Option<string?>("--status") { Description = "只看某个状态：pending / running / succeeded / failed / dead" };
        var type = new Option<string?>("--type") { Description = "只看某个任务类型" };
        var page = new Option<int>("--page") { Description = "页码", DefaultValueFactory = static _ => 1 };

        var command = new Command("list", "列出任务（最新的在前）与各状态数量");
        command.Options.Add(status);
        command.Options.Add(type);
        command.Options.Add(page);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var statusValue = parse.GetValue(status);
            if (statusValue is not null && !JobStatus.All.Contains(statusValue, StringComparer.Ordinal))
            {
                await runtime.Error.WriteLineAsync($"状态 {statusValue} 不存在，可选：{string.Join(" / ", JobStatus.All)}");
                return CliApp.Failed;
            }

            var result = await queue.QueryAsync(new JobQuery { Statuses = statusValue is null ? [] : [statusValue], Type = parse.GetValue(type), Page = parse.GetValue(page) }, cancellationToken);
            var counts = await queue.CountsAsync(cancellationToken);
            await runtime.Output.WriteLineAsync($"任务 {result.Total} 条（第 {result.Page} 页）；" + string.Join("，", JobStatus.All.Select(s => $"{s} {counts.GetValueOrDefault(s)}")));
            foreach (var item in result.Items)
            {
                var error = item.LastError is { } lastError ? $"，错误：{lastError}" : "";
                await runtime.Output.WriteLineAsync($"  #{item.Id} {item.Type} {item.Status} 尝试 {item.Attempts}/{item.MaxAttempts} 计划 {item.RunAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}Z{error}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command RunCommand(CommandContext context)
    {
        var max = new Option<int>("--max") { Description = "最多执行几个", DefaultValueFactory = static _ => 10 };

        var command = new Command("run", "跑一轮：把到点的周期任务入队，再执行待执行的任务");
        command.Options.Add(max);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            var runner = runtime.ShellHost.Current.Services.GetRequiredService<IJobRunner>();
            var scheduled = await runner.ScheduleDueAsync(cancellationToken);
            var executed = await runner.RunPendingAsync(parse.GetValue(max), cancellationToken);
            await using var scope = runtime.ShellHost.Current.CreateScope();
            var counts = await scope.ServiceProvider.GetRequiredService<IJobQueue>().CountsAsync(cancellationToken);
            await runtime.Output.WriteLineAsync($"入队了 {scheduled} 个周期任务，执行了 {executed} 个任务；" + string.Join("，", JobStatus.All.Select(s => $"{s} {counts.GetValueOrDefault(s)}")));
            return CliApp.Ok;
        });
        return command;
    }

    private static Command RetryCommand(CommandContext context)
    {
        var id = new Argument<long>("id") { Description = "任务 ID" };

        var command = new Command("retry", "把失败或死信的任务重新排队");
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
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            var jobId = parse.GetValue(id);
            var job = await queue.RetryAsync(jobId, cancellationToken);
            if (job is null)
            {
                await runtime.Error.WriteLineAsync($"任务 #{jobId} 不存在");
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"任务 #{job.Id}（{job.Type}）状态：{job.Status}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command EnqueueCommand(CommandContext context)
    {
        var type = new Argument<string>("type") { Description = "任务类型，如 content.reindex-fields" };
        var payload = new Option<string?>("--payload") { Description = "负载 JSON，如 {\"type\":\"post\"}" };
        var runAt = new Option<DateTimeOffset?>("--run-at") { Description = "计划执行时间（ISO 8601）；缺省立即" };

        var command = new Command("enqueue", "入队一个任务（周期任务也可以立刻触发一次）");
        command.Arguments.Add(type);
        command.Options.Add(payload);
        command.Options.Add(runAt);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<IJobQueue>();
            try
            {
                using var document = JsonDocument.Parse(parse.GetValue(payload) ?? "{}");
                var job = await queue.EnqueueJsonAsync(parse.GetValue(type)!, document.RootElement, new JobEnqueueOptions { RunAt = parse.GetValue(runAt) }, cancellationToken);
                await runtime.Output.WriteLineAsync($"已入队任务 #{job.Id}（{job.Type}），计划 {job.RunAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}Z，状态 {job.Status}");
                return CliApp.Ok;
            }
            catch (JsonException ex)
            {
                await runtime.Error.WriteLineAsync("负载不是合法的 JSON：" + ex.Message);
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
}
