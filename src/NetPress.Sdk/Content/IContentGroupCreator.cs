namespace NetPress.Contents;

/// <summary>识别以前已从相同来源导入的内容。旧数据可按类型、slug 与标题匹配。</summary>
public interface IContentImportLookup
{
    /// <summary>优先匹配来源键；没有来源记录时，只在未标记来源的内容中匹配 slug。标题可省略。</summary>
    Task<Content?> FindImportedAsync(string key, string type, string? slug, string? title, CancellationToken cancellationToken = default);
}

/// <summary>原子地新建互相引用的内容。调用者可用目标站保留的主键准备完整字段。</summary>
public interface IContentGroupCreator
{
    /// <summary>按输入顺序返回已提交的记录。每条草稿都经过正常的创建校验；任一条被拒绝则整组回滚。</summary>
    /// <param name="count">本组新建的记录数，至少一条。</param>
    /// <param name="prepareDrafts">使用已分配的目标 ID 填充关联并返回等量的新草稿。此回调仅负责构造草稿。</param>
    /// <param name="cancellationToken">提交前可取消整组。提交后的保存通知使用已提交结果。</param>
    Task<IReadOnlyList<Content>> CreateGroupAsync(int count, Func<IReadOnlyList<long>, IReadOnlyList<ContentDraft>> prepareDrafts, CancellationToken cancellationToken = default);
}
