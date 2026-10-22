namespace NetPress.Users;

/// <summary>用户操作失败：用户不存在、角色不存在、版本号过时等。</summary>
public class UserException : Exception
{
    /// <summary>创建异常。</summary>
    public UserException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public UserException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public UserException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>用户不存在。</summary>
public sealed class UserNotFoundException : UserException
{
    /// <summary>创建异常。</summary>
    public UserNotFoundException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public UserNotFoundException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public UserNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>创建异常并记下 ID。</summary>
    /// <param name="id">用户 ID。</param>
    public UserNotFoundException(long id)
        : base($"用户 {id} 不存在")
    {
        Id = id;
    }

    /// <summary>用户 ID。</summary>
    public long Id { get; }
}

/// <summary>乐观并发冲突：资料的版本号已过时。</summary>
public sealed class UserConflictException : UserException
{
    /// <summary>创建异常。</summary>
    public UserConflictException()
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    public UserConflictException(string message)
        : base(message)
    {
    }

    /// <summary>创建异常。</summary>
    /// <param name="message">说明。</param>
    /// <param name="innerException">内部异常。</param>
    public UserConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
