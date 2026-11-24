using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Contents;
using NetPress.Documents;
using NetPress.Jobs;
using NetPress.Rendering;

namespace NetPress.Plugins.SeoTools;

/// <summary>保存评分、筛选索引与渲染依赖，供编辑器和后台列表共同读取。</summary>
internal sealed partial class SeoAssessmentStore(IDocumentStore<SeoAssessment> documents, IDocumentStore<SeoAssessmentDependency> dependencies,
    IContentStore contents, IContentImageRenderer images, IDistributedLock locks, IJobQueue jobs, ILogger<SeoAssessmentStore> logger)
{
    private const int ImmediateRefreshLimit = 8;
    private const string Collection = "content-assessment";
    private const string DependencyCollection = "assessment-dependency";
    private const string LockName = SeoToolsPlugin.Id + ":assessments";
    private readonly Dictionary<(long Id, int Version), SeoAssessment> _read = [];

    public static readonly string[] Levels = ["good", "ok", "bad", "unscored"];
    public static readonly string[] ImageCodes = ["alt-length", "alt-duplicate", "alt-redundant", "alt-description", "alt-stuffing"];

    public static void Indexes(DocumentIndexes<SeoAssessment> indexes)
    {
        indexes.Add("seo", score => Index(score, score.SeoLevel, "ready", score.SeoLevel is "ok" or "bad" ? "needs-attention" : ""))
            .Add("readability", score => Index(score, score.ReadabilityLevel))
            .Add("images", score => Index(score, [.. score.Images.Where(static check => check.Score < 9).Select(static check => check.Code)]));
    }

    public static void DependencyIndexes(DocumentIndexes<SeoAssessmentDependency> indexes) =>
        indexes.Add("tag", entry => entry.TagHash).Add("content", entry => Key(entry.ContentId));

    public static ContentQuery Filter(ContentQuery query, int slot, string value, bool exclude = false) =>
        query with { DocumentFilters = [.. query.DocumentFilters, new ContentDocumentFilter(SeoToolsPlugin.Id, Collection, slot, Token(SeoAssessmentRules.Revision, value), exclude)] };

    public async Task<SeoAssessment> GetAsync(Content content, CancellationToken cancellationToken)
    {
        var identity = (content.Id, content.Version);
        if (_read.TryGetValue(identity, out var cached))
            return cached;
        var key = Key(content.Id);
        var stored = await documents.GetAsync(Collection, key, cancellationToken);
        if (Current(stored, content.Version))
            return _read[identity] = stored!;

        // 依赖变更和新增反向记录走同一把锁，避免通知在记录写入前漏掉一篇正在分析的内容。
        await using var lease = await locks.AcquireAsync(LockName, cancellationToken);
        stored = await documents.GetAsync(Collection, key, cancellationToken);
        if (Current(stored, content.Version))
            return _read[identity] = stored!;

        return await RefreshAsync(content, cancellationToken);
    }

    public async Task<SeoAssessment> PreviewAsync(SeoAssessmentInput draft, Content snapshot, CancellationToken cancellationToken)
    {
        var output = await images.RenderAsync(snapshot, cancellationToken);
        return SeoAssessmentRules.Analyze(draft, output.Images, -1);
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken)
    {
        var key = Key(id);
        await using var lease = await locks.AcquireAsync(LockName, cancellationToken);
        _ = await documents.DeleteAsync(Collection, key, cancellationToken);
        DropRead(id);
        await ReplaceDependenciesAsync(id, [], cancellationToken);
    }

    public async Task InvalidateAsync(IEnumerable<string> tags, long? except, CancellationToken cancellationToken, bool immediate = true)
    {
        var queueBackfill = false;
        await using (await locks.AcquireAsync(LockName, cancellationToken))
        {
            var affected = new HashSet<long>();
            foreach (var tag in tags.Distinct(StringComparer.Ordinal))
            {
                await foreach (var dependency in FindAsync("tag", Hash(tag), cancellationToken))
                {
                    if (dependency.Document.ContentId != except)
                        affected.Add(dependency.Document.ContentId);
                }
            }

            // 先移除全部旧索引。即使随后某个模板渲染失败，筛选也不会使用旧分数。
            foreach (var id in affected)
            {
                _ = await documents.DeleteAsync(Collection, Key(id), cancellationToken);
                DropRead(id);
            }

            if (affected.Count == 0)
                return;

            if (!immediate || affected.Count > ImmediateRefreshLimit)
            {
                queueBackfill = true;
            }
            else
            {
                foreach (var id in affected)
                {
                    if (await contents.GetAsync(id, cancellationToken) is not { } content)
                    {
                        await ReplaceDependenciesAsync(id, [], cancellationToken);
                        continue;
                    }
                    try
                    {
                        _ = await RefreshAsync(content, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        RefreshFailed(logger, id, ex);
                    }
                }
            }
        }

        if (queueBackfill)
            _ = await SeoAssessmentBackfill.QueueAsync(jobs, cancellationToken);
    }

    private async Task<SeoAssessment> RefreshAsync(Content content, CancellationToken cancellationToken)
    {
        var output = await images.RenderAsync(content, cancellationToken);
        var result = SeoAssessmentRules.Analyze(SeoAssessmentInput.From(content), output.Images, content.Version);
        // 并发保存或删除可能已提交，旧快照不能覆盖新内容的依赖和评分。
        if ((await contents.GetAsync(content.Id, cancellationToken))?.Version == content.Version)
        {
            await ReplaceDependenciesAsync(content.Id, output.CacheTags, cancellationToken);
            await documents.SaveAsync(Collection, Key(content.Id), result, cancellationToken);
        }
        return _read[(content.Id, content.Version)] = result;
    }

    private async Task ReplaceDependenciesAsync(long id, IReadOnlyList<string> tags, CancellationToken cancellationToken)
    {
        var missing = tags.Select(Hash).ToHashSet(StringComparer.Ordinal);
        var removed = new List<string>();
        await foreach (var entry in FindAsync("content", Key(id), cancellationToken))
        {
            if (!missing.Remove(entry.Document.TagHash))
                removed.Add(entry.Key);
        }

        foreach (var tag in missing)
            await dependencies.SaveAsync(DependencyCollection, Key(id) + "-" + tag, new SeoAssessmentDependency { ContentId = id, TagHash = tag }, cancellationToken);
        foreach (var key in removed)
            _ = await dependencies.DeleteAsync(DependencyCollection, key, cancellationToken);
    }

    private async IAsyncEnumerable<DocumentEntry<SeoAssessmentDependency>> FindAsync(string field, string value,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var query = new DocumentQuery { Field = field, EqualTo = value, OrderByKey = true, PageSize = 200 };
        while (true)
        {
            var page = await dependencies.QueryAsync(DependencyCollection, query, cancellationToken);
            foreach (var entry in page)
                yield return entry;
            if (page.Count < query.PageSize)
                yield break;
            query.Page++;
        }
    }

    private void DropRead(long id)
    {
        foreach (var key in _read.Keys.Where(key => key.Id == id).ToArray())
            _read.Remove(key);
    }

    private static bool Current(SeoAssessment? score, int version) =>
        score is not null && score.Algorithm == SeoAssessmentRules.Revision && score.ContentVersion == version;

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static string Hash(string tag) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tag)));
    private static string Token(int revision, string mark) => string.Create(CultureInfo.InvariantCulture, $"v{revision}.{mark}");

    private static string Index(SeoAssessment score, params string[] marks)
    {
        var version = score.ContentVersion.ToString(CultureInfo.InvariantCulture);
        return version + ":" + string.Join(':', marks.Where(static mark => mark.Length > 0).Select(mark => Token(score.Algorithm, mark))) + ":";
    }

    [LoggerMessage(1, LogLevel.Warning, "无法重算内容 {ContentId} 的渲染评分，将由回填任务重试。")]
    private static partial void RefreshFailed(ILogger logger, long contentId, Exception exception);
}

internal sealed class SeoAssessmentDependency
{
    public long ContentId { get; set; }
    public string TagHash { get; set; } = "";
}

/// <summary>让旧内容和期间未能建立索引的版本参与筛选，无须重新保存正文。</summary>
internal sealed class SeoAssessmentBackfill(IContentStore contents, IContentTypeRegistry types, SeoAssessmentStore store) : IJob
{
    public const string JobType = "seo-tools.assessment-backfill";

    public async Task RunAsync(JobContext context)
    {
        var cancellationToken = context.CancellationToken;
        var managed = types.All.Where(SeoToolsPlugin.IsManagedType).Select(static type => type.Name).ToArray();
        if (managed.Length == 0)
            return;
        var query = SeoAssessmentStore.Filter(new ContentQuery { Types = managed, PageSize = 100 }, 1, "ready", exclude: true);
        // 没有游标跳页，成功写入的记录会在下一批自动排除。
        for (var i = 0; i < 10; i++)
        {
            var pending = await contents.QueryAsync(query, cancellationToken);
            if (pending.Items.Count == 0)
                return;
            foreach (var content in pending.Items)
                _ = await store.GetAsync(content, cancellationToken);
        }
    }

    public static Task<Job> QueueAsync(IJobQueue jobs, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(JobType, new JobEnqueueOptions { UniqueKey = JobType }, cancellationToken);

    public static Task<Job> QueueAsync(PluginLifecycleContext context) =>
        QueueAsync(context.Services.GetRequiredService<IJobQueue>(), context.CancellationToken);
}
