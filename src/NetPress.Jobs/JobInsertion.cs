using Microsoft.EntityFrameworkCore;
using NetPress.Data;
using NetPress.Data.Entities;

namespace NetPress.Jobs;

/// <summary>数据库唯一约束裁决并发入队；失败的候选必须解除跟踪，不能影响同一作用域之后的保存。</summary>
internal static class JobInsertion
{
    internal static async Task<JobRecord> SaveAsync(NetPressDbContext db, IDatabaseProvider provider, JobRecord row, CancellationToken cancellationToken)
    {
        db.Jobs.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return row;
        }
        catch (DbUpdateException ex) when (provider.IsUniqueViolation(ex) && (row.ActiveKey is not null || row.ScheduleKey is not null))
        {
            // 胜者可能已执行完成并释放活动占位；公开键仍在，恢复时也要能找到这个终态实例。
            var existing = await db.Jobs.AsNoTracking()
                .Where(j => (row.ActiveKey != null && j.UniqueKey == row.ActiveKey) || (row.ScheduleKey != null && j.ScheduleKey == row.ScheduleKey))
                .OrderByDescending(static j => j.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existing is null)
            {
                throw;
            }

            return existing;
        }
        finally
        {
            db.Entry(row).State = EntityState.Detached;
        }
    }
}
