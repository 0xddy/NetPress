namespace NetPress.Contents;

/// <summary>
/// 内容事务的参与者，以作用域服务注册。内容及关联行写入后、事务提交前调用。
/// 参与者失败时，内容存储回滚自己开启的事务；已有事务由其调用方负责回滚。
/// 用于经同一作用域的 <see cref="Jobs.IJobQueue"/> 保存待投递任务等数据库操作，不在这里发送网络请求。
/// 普通保存后通知仍使用 <see cref="ContentHooks"/>。
/// </summary>
public interface IContentCommitParticipant
{
    /// <summary>为本次保存写入需要一同提交的数据。</summary>
    /// <param name="change">保存后的内容及修改前快照。</param>
    /// <param name="cancellationToken">事务取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask PrepareSaveAsync(ContentSaved change, CancellationToken cancellationToken);

    /// <summary>为本次彻底删除写入需要一同提交的数据。</summary>
    /// <param name="content">被删除内容的引用。</param>
    /// <param name="cancellationToken">事务取消令牌。</param>
    /// <returns>完成任务。</returns>
    ValueTask PrepareDeleteAsync(ContentRef content, CancellationToken cancellationToken);
}
