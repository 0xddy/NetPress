using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Documents;
using NetPress.Jobs;

namespace NetPress.Plugins.SeoTools;

/// <summary>保存评分和可筛选索引，记录绑定到内容版本，旧结果不会用于新内容。</summary>
internal sealed class SeoAssessmentStore(IDocumentStore<SeoAssessment> documents, IContentStore contents, IDistributedLock locks)
{
    private const string Collection = "content-assessment";
    private readonly Dictionary<(long Id, int Version), SeoAssessment> _read = [];

    public static readonly string[] Levels = ["good", "ok", "bad", "unscored"];
    public static readonly string[] ImageCodes = ["alt-length", "alt-duplicate", "alt-redundant", "alt-description", "alt-stuffing"];

    public static void Indexes(DocumentIndexes<SeoAssessment> indexes)
    {
        indexes.Add("seo", score => Index(score, score.SeoLevel, "ready", score.SeoLevel is "ok" or "bad" ? "needs-attention" : ""))
            .Add("readability", score => Index(score, score.ReadabilityLevel))
            .Add("images", score => Index(score, [.. score.Images.Where(static check => check.Score < 9).Select(static check => check.Code)]));
    }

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

        await using var lease = await locks.AcquireAsync(SeoToolsPlugin.Id + ":assessment:" + key, cancellationToken);
        stored = await documents.GetAsync(Collection, key, cancellationToken);
        if (Current(stored, content.Version))
            return _read[identity] = stored!;

        var result = SeoAssessmentRules.Analyze(SeoAssessmentInput.From(content), content.Version);
        // 同一个内容的并发保存或删除可能已经提交，不能用旧快照覆盖新版本。
        if ((await contents.GetAsync(content.Id, cancellationToken))?.Version == content.Version)
            await documents.SaveAsync(Collection, key, result, cancellationToken);
        return _read[identity] = result;
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken)
    {
        var key = Key(id);
        await using var lease = await locks.AcquireAsync(SeoToolsPlugin.Id + ":assessment:" + key, cancellationToken);
        _ = await documents.DeleteAsync(Collection, key, cancellationToken);
    }

    private static bool Current(SeoAssessment? score, int version) =>
        score is not null && score.Algorithm == SeoAssessmentRules.Revision && score.ContentVersion == version;

    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);
    private static string Token(int revision, string mark) => string.Create(CultureInfo.InvariantCulture, $"v{revision}.{mark}");

    private static string Index(SeoAssessment score, params string[] marks)
    {
        var version = score.ContentVersion.ToString(CultureInfo.InvariantCulture);
        return version + ":" + string.Join(':', marks.Where(static mark => mark.Length > 0).Select(mark => Token(score.Algorithm, mark))) + ":";
    }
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

    public static Task<Job> QueueAsync(PluginLifecycleContext context) => context.Services.GetRequiredService<IJobQueue>()
        .EnqueueAsync(JobType, new JobEnqueueOptions { UniqueKey = JobType }, context.CancellationToken);
}
