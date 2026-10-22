namespace NetPress.Data.Entities;

/// <summary>带乐观并发版本号的实体：每次保存自动加一，后保存者得到冲突而不是静默覆盖。</summary>
public interface IVersioned
{
    /// <summary>版本号。</summary>
    int Version { get; set; }
}

/// <summary>带创建 / 更新时间的实体：保存时由 <see cref="NetPressDbContext"/> 用 <see cref="TimeProvider"/> 填写，一律 UTC。</summary>
public interface ITimestamped
{
    /// <summary>创建时间（UTC）。</summary>
    DateTime CreatedAt { get; set; }

    /// <summary>最后更新时间（UTC）。</summary>
    DateTime UpdatedAt { get; set; }
}
