using NetPress.Localization;

namespace NetPress.Admin.Services;

/// <summary>登记全文检索后台模块页（<c>search-index.js</c>）使用的核心稳定翻译键，确保提取与编译覆盖全部浏览器端文案。</summary>
internal static class SearchIndexMessages
{
    internal static readonly string[] All =
    [
        I18n.Mark("SearchIndex.OverviewTitle"),
        I18n.Mark("SearchIndex.OverviewHint"),
        I18n.Mark("SearchIndex.ActiveEngine"),
        I18n.Mark("SearchIndex.HealthStatus"),
        I18n.Mark("SearchIndex.IndexedDocs"),
        I18n.Mark("SearchIndex.LastRebuild"),
        I18n.Mark("SearchIndex.Healthy"),
        I18n.Mark("SearchIndex.Unhealthy"),
        I18n.Mark("SearchIndex.Never"),
        I18n.Mark("SearchIndex.Unknown"),
        I18n.Mark("SearchIndex.RebuildNow"),
        I18n.Mark("SearchIndex.Rebuilding"),
        I18n.Mark("SearchIndex.EnqueueRebuild"),
        I18n.Mark("SearchIndex.Refresh"),
        I18n.Mark("SearchIndex.CapTransactional"),
        I18n.Mark("SearchIndex.CapAsyncJobs"),
        I18n.Mark("SearchIndex.CapSnippets"),
        I18n.Mark("SearchIndex.CapSuggestions"),
        I18n.Mark("SearchIndex.CapTypo"),
        I18n.Mark("SearchIndex.SandboxTitle"),
        I18n.Mark("SearchIndex.SandboxHint"),
        I18n.Mark("SearchIndex.QueryPlaceholder"),
        I18n.Mark("SearchIndex.RunSearch"),
        I18n.Mark("SearchIndex.Searching"),
        I18n.Mark("SearchIndex.EmptyHits"),
        I18n.Mark("SearchIndex.SummaryHits"),
        I18n.Mark("SearchIndex.RebuiltOk"),
        I18n.Mark("SearchIndex.QueuedOk"),
        I18n.Mark("SearchIndex.LoadFailed"),
        I18n.Mark("SearchIndex.ActionFailed"),
        I18n.Mark("SearchIndex.ScoreLabel"),
    ];
}
