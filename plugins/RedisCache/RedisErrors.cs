using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using NetPress.Caching;
using StackExchange.Redis;

namespace NetPress.Plugins.RedisCache;

internal sealed record RedisErrorInfo(string ErrorCode, string MessageKey, bool RequiresCommandCheckOnRecovery);

/// <summary>识别并分类 Redis 传输、认证、权限及游标聚合并发异常，避免底层异常直接漏出。</summary>
internal static class RedisErrors
{
    public static bool IsConnectionError(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error is OperationCanceledException)
        {
            return false;
        }

        if (error is RedisException or SocketException or TimeoutException or IOException)
        {
            return true;
        }

        if (error is AggregateException aggregate)
        {
            var inner = aggregate.Flatten().InnerExceptions;
            return inner.Count > 0 && inner.All(IsConnectionError);
        }

        if (error is not CryptographicException and not ArgumentException && error.InnerException is { } nested)
        {
            return IsConnectionError(nested);
        }

        return false;
    }

    public static RedisErrorInfo Classify(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var leaf = Unwrap(error);

        if (leaf is CryptographicException)
        {
            return new("redis.decrypt_failed", "Saved Redis credentials cannot be decrypted. Check the data protection key ring.", false);
        }

        if (HasException<AuthenticationException>(error) || ContainsTlsFailure(leaf))
        {
            return new("redis.tls_failed", "TLS handshake with Redis failed. Check TLS settings and certificates.", false);
        }

        if (leaf is RedisServerException server)
        {
            var msg = server.Message;
            if (msg.Contains("NOAUTH", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("WRONGPASS", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("UNAUTH", StringComparison.OrdinalIgnoreCase))
            {
                return new("redis.auth_failed", "Redis authentication failed. Check the ACL username and password.", true);
            }

            if (msg.Contains("NOPERM", StringComparison.OrdinalIgnoreCase))
            {
                return new("redis.permission_denied", "Redis rejected the command due to insufficient ACL permissions.", true);
            }

            if (msg.Contains("READONLY", StringComparison.OrdinalIgnoreCase))
            {
                return new("redis.readonly", "The target Redis node is read-only.", true);
            }

            return new("redis.server_error", "Redis rejected the operation.", false);
        }

        if (FindException<SocketException>(error) is { } socket)
        {
            return socket.SocketErrorCode switch
            {
                SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain =>
                    new("redis.dns_failed", "The Redis hostname could not be resolved.", false),
                SocketError.ConnectionRefused =>
                    new("redis.connection_refused", "Connection to Redis was refused. Check whether the Redis service is running.", false),
                SocketError.TimedOut =>
                    new("redis.timeout", "The Redis request timed out.", false),
                _ => new("redis.connection_failed", "Unable to reach the Redis server.", false),
            };
        }

        if (leaf is TimeoutException or RedisTimeoutException || HasException<TimeoutException>(error) || HasException<RedisTimeoutException>(error))
        {
            return new("redis.timeout", "The Redis request timed out.", false);
        }

        if (leaf is RedisConnectionException or IOException)
        {
            return new("redis.connection_failed", "Unable to reach the Redis server.", false);
        }

        return new("redis.operation_failed", "The Redis operation failed.", false);
    }

    public static string SummarizeForLog(Exception error)
    {
        var info = Classify(error);
        var leaf = Unwrap(error);
        return leaf is SocketException socket
            ? $"{leaf.GetType().Name}({socket.SocketErrorCode}) [{info.ErrorCode}]"
            : $"{leaf.GetType().Name} [{info.ErrorCode}]";
    }

    internal static Exception CreateConnectionErrorForTest(SocketError errorCode = SocketError.ConnectionRefused) =>
        new AggregateException(
            "One or more errors occurred.",
            new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Connection refused", new SocketException((int)errorCode)));

    public static Exception WrapForPipeline(string operation, Exception error, bool strictMode)
    {
        var info = Classify(error);
        var message = $"Redis {operation} 失败（{info.ErrorCode}）。";
        return strictMode
            ? new CacheStoreStrictException(message, error) { ErrorCode = info.ErrorCode }
            : new CacheStoreUnavailableException(message, error) { ErrorCode = info.ErrorCode, IsCircuitOpen = false };
    }

    private static Exception Unwrap(Exception error)
    {
        var current = error;
        for (var depth = 0; depth < 8; depth++)
        {
            if (current is AggregateException aggregate)
            {
                var flattened = aggregate.Flatten().InnerExceptions;
                if (flattened.Count > 0)
                {
                    current = flattened[0];
                    continue;
                }
            }

            if (current is CacheStoreUnavailableException or CacheStoreStrictException && current.InnerException is { } wrapped)
            {
                current = wrapped;
                continue;
            }

            break;
        }

        return current;
    }

    private static TException? FindException<TException>(Exception error) where TException : Exception
    {
        var current = error;
        for (var depth = 0; depth < 8 && current is not null; depth++)
        {
            if (current is TException typed)
            {
                return typed;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.Flatten().InnerExceptions)
                {
                    if (FindException<TException>(inner) is { } matched)
                    {
                        return matched;
                    }
                }

                return null;
            }

            current = current.InnerException;
        }

        return null;
    }

    private static bool HasException<TException>(Exception error) where TException : Exception =>
        FindException<TException>(error) is not null;

    private static bool ContainsTlsFailure(Exception leaf)
    {
        if (leaf is RedisConnectionException rce && rce.FailureType == ConnectionFailureType.AuthenticationFailure)
        {
            return true;
        }

        var message = leaf.Message;
        return message.Contains("SSL", StringComparison.OrdinalIgnoreCase)
            || message.Contains("TLS", StringComparison.OrdinalIgnoreCase)
            || message.Contains("certificate", StringComparison.OrdinalIgnoreCase);
    }
}
