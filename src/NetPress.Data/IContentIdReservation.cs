namespace NetPress.Data;

/// <summary>在已打开的写事务中为一组新内容保留真实主键，其他写入不能取得这些 ID。</summary>
public interface IContentIdReservation
{
    /// <summary>返回与待建内容逐项对应的 ID。</summary>
    Task<long[]> ReserveContentIdsAsync(NetPressDbContext database, int count, CancellationToken cancellationToken);
}
