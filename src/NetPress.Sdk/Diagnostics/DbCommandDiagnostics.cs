using System.Data;
using System.Data.Common;
using System.Diagnostics;

namespace NetPress.Diagnostics;

/// <summary>为直接执行的数据库命令发布进程内诊断。通过 ORM 执行的命令应使用 ORM 自身的诊断。</summary>
public static class DbCommandDiagnostics
{
    private static readonly DiagnosticListener Source = new(ListenerName);

    /// <summary>诊断监听器名称。</summary>
    public const string ListenerName = "NetPress.Database";

    /// <summary>命令开始事件，载荷为该次执行的 <see cref="Guid"/>。</summary>
    public const string CommandExecuting = "NetPress.Database.CommandExecuting";

    /// <summary>命令完成事件，载荷为 <see cref="DbCommandCompleted"/>。</summary>
    public const string CommandCompleted = "NetPress.Database.CommandCompleted";

    /// <summary>执行直接命令并返回受影响的行数。</summary>
    /// <param name="command">已按提供者要求配置的命令。</param>
    /// <returns>提供者返回的行数。</returns>
    public static int ExecuteObservedNonQuery(this DbCommand command) =>
        Execute(command, 0, static (value, _) => value.ExecuteNonQuery());

    /// <summary>异步执行直接命令并返回受影响的行数。</summary>
    /// <param name="command">已按提供者要求配置的命令。</param>
    /// <param name="cancellationToken">传给提供者的取消令牌。</param>
    /// <returns>提供者返回的行数。</returns>
    public static Task<int> ExecuteObservedNonQueryAsync(this DbCommand command, CancellationToken cancellationToken = default) =>
        ExecuteAsync(command, cancellationToken, static (value, token) => value.ExecuteNonQueryAsync(token));

    /// <summary>执行直接命令并返回首行首列。</summary>
    /// <param name="command">已按提供者要求配置的命令。</param>
    /// <returns>提供者返回的标量。</returns>
    public static object? ExecuteObservedScalar(this DbCommand command) =>
        Execute(command, 0, static (value, _) => value.ExecuteScalar());

    /// <summary>异步执行直接命令并返回首行首列。</summary>
    /// <param name="command">已按提供者要求配置的命令。</param>
    /// <param name="cancellationToken">传给提供者的取消令牌。</param>
    /// <returns>提供者返回的标量。</returns>
    public static Task<object?> ExecuteObservedScalarAsync(this DbCommand command, CancellationToken cancellationToken = default) =>
        ExecuteAsync(command, cancellationToken, static (value, token) => value.ExecuteScalarAsync(token));

    /// <summary>执行直接命令，计时到读取器返回为止。</summary>
    /// <param name="command">已按提供者要求配置的命令。</param>
    /// <param name="behavior">传给提供者的读取行为。</param>
    /// <returns>仍由调用方负责释放的读取器。</returns>
    public static DbDataReader ExecuteObservedReader(this DbCommand command, CommandBehavior behavior = CommandBehavior.Default) =>
        Execute(command, behavior, static (value, flags) => value.ExecuteReader(flags));

    /// <summary>异步执行直接命令，计时到读取器返回为止。</summary>
    /// <param name="command">已按提供者要求配置的命令。</param>
    /// <param name="behavior">传给提供者的读取行为。</param>
    /// <param name="cancellationToken">传给提供者的取消令牌。</param>
    /// <returns>仍由调用方负责释放的读取器。</returns>
    public static Task<DbDataReader> ExecuteObservedReaderAsync(this DbCommand command, CommandBehavior behavior = CommandBehavior.Default,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(command, (behavior, cancellationToken), static (value, state) => value.ExecuteReaderAsync(state.behavior, state.cancellationToken));

    private static T Execute<T, TState>(DbCommand command, TState state, Func<DbCommand, TState, T> execute)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Begin(command) is not { } capture)
            return execute(command, state);

        var failed = true;
        try
        {
            var result = execute(command, state);
            failed = false;
            return result;
        }
        finally
        {
            capture.Complete(failed);
        }
    }

    private static Task<T> ExecuteAsync<T, TState>(DbCommand command, TState state, Func<DbCommand, TState, Task<T>> execute)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (Begin(command) is not { } capture)
            return execute(command, state);
        Task<T> pending;
        try
        {
            pending = execute(command, state);
        }
        catch
        {
            capture.Complete(failed: true);
            throw;
        }

        return CompleteAsync(pending, capture);
    }

    private static async Task<T> CompleteAsync<T>(Task<T> pending, Capture capture)
    {
        var failed = true;
        try
        {
            var result = await pending.ConfigureAwait(false);
            failed = false;
            return result;
        }
        finally
        {
            capture.Complete(failed);
        }
    }

    private static Capture? Begin(DbCommand command)
    {
        try
        {
            if (!Source.IsEnabled(CommandCompleted))
                return null;
            var id = Guid.NewGuid();
            var type = command.CommandType;
            var text = command.CommandText;
            var provider = command.GetType().Assembly.GetName().Name ?? "";
            if (Source.IsEnabled(CommandExecuting))
                Source.Write(CommandExecuting, id);
            return new Capture(id, type, text, provider, Stopwatch.GetTimestamp());
        }
        catch (Exception)
        {
            // 观测订阅和诊断读取不能中断数据库命令。
            return null;
        }
    }

    private readonly record struct Capture(Guid Id, CommandType Type, string Text, string Provider, long StartedAt)
    {
        public void Complete(bool failed)
        {
            var duration = Stopwatch.GetElapsedTime(StartedAt);
            try
            {
                Source.Write(CommandCompleted, new DbCommandCompleted(Id, Type, Text, Provider, duration, failed));
            }
            catch (Exception)
            {
                // 即使订阅者失败，也保留原结果、异常和取消语义。
            }
        }
    }
}

/// <summary>本进程直接执行命令的诊断载荷。命令文本包含原始内容，显示或导出前须脱敏。</summary>
public sealed class DbCommandCompleted
{
    internal DbCommandCompleted(Guid id, CommandType commandType, string commandText, string provider, TimeSpan duration, bool failed)
    {
        Id = id;
        CommandType = commandType;
        CommandText = commandText;
        Provider = provider;
        Duration = duration;
        Failed = failed;
    }

    /// <summary>该次执行的诊断编号。</summary>
    public Guid Id { get; }

    /// <summary>命令种类。</summary>
    public CommandType CommandType { get; }

    /// <summary>执行前读取的命令文本。</summary>
    public string CommandText { get; }

    /// <summary>具体命令类所属的提供者程序集。</summary>
    public string Provider { get; }

    /// <summary>命令返回、失败或取消之前的时间。</summary>
    public TimeSpan Duration { get; }

    /// <summary>命令是否未成功返回。</summary>
    public bool Failed { get; }
}
