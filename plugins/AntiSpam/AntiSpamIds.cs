namespace NetPress.Plugins.AntiSpam;

/// <summary>反垃圾插件固定标识、权限、路由与枚举常量。</summary>
internal static class AntiSpamIds
{
    public const string Plugin = "netpress.antispam";
    public const string TablePrefix = "netpress_antispam_";
    public const string SettingsKey = "netpress.antispam";
    public const string SettingsLock = "netpress.antispam:settings";
    public const string ScanLock = "netpress.antispam:scan";
    public const string CleanupLock = "netpress.antispam:cleanup";
    public const string KeyProtectionPurpose = "NetPress.Plugins.AntiSpam.AkismetApiKey.v1";

    public const string View = "antispam:view";
    public const string Manage = "antispam:manage";

    public const string AdminPath = "/admin/antispam";

    public const string FeedbackJob = "antispam.feedback";
    public const string RecheckJob = "antispam.recheck";
    public const string ScanJob = "antispam.scan";
    public const string CleanupJob = "antispam.cleanup";

    /// <summary>运行模式。</summary>
    public static class Modes
    {
        public const string LocalOnly = "local_only";
        public const string AkismetOnly = "akismet_only";
        public const string Hybrid = "hybrid";
        public const string Disabled = "disabled";

        public static bool IsKnown(string? value) =>
            value is LocalOnly or AkismetOnly or Hybrid or Disabled;
    }

    /// <summary>本地评分灵敏度预设。</summary>
    public static class Presets
    {
        public const string Relaxed = "relaxed";
        public const string Balanced = "balanced";
        public const string Strict = "strict";
        public const string Custom = "custom";

        public static bool IsKnown(string? value) =>
            value is Relaxed or Balanced or Strict or Custom;
    }

    /// <summary>Akismet 故障降级策略。</summary>
    public static class Fallbacks
    {
        public const string HoldPending = "hold_pending";
        public const string FallbackLocal = "fallback_local";

        public static bool IsKnown(string? value) =>
            value is HoldPending or FallbackLocal;
    }

    /// <summary>评估裁决。</summary>
    public static class Verdicts
    {
        public const string Ham = "ham";
        public const string Suspect = "suspect";
        public const string Spam = "spam";
        public const string Discarded = "discarded";
        public const string Skipped = "skipped";
    }

    /// <summary>评估来源。</summary>
    public static class Sources
    {
        public const string Live = "live";
        public const string Scan = "scan";
        public const string Recheck = "recheck";
        public const string Sandbox = "sandbox";
    }

    /// <summary>判定引擎来源。</summary>
    public static class Engines
    {
        public const string Local = "local";
        public const string Akismet = "akismet";
        public const string Hybrid = "hybrid";
        public const string Blocklist = "blocklist";
        public const string Allowlist = "allowlist";
        public const string Fallback = "fallback";
    }

    /// <summary>本地评分五大正分维度及信任抵扣维度。</summary>
    public static class Dimensions
    {
        public const string Links = "links";
        public const string Obfuscation = "obfuscation";
        public const string Semantics = "semantics";
        public const string Metadata = "metadata";
        public const string Behavior = "behavior";
        public const string Trust = "trust";
    }

    /// <summary>来源信誉类别。</summary>
    public static class ReputationKinds
    {
        public const string Ip = "ip";
        public const string EmailDomain = "email_domain";
        public const string UrlDomain = "url_domain";
    }

    /// <summary>人工反馈状态。</summary>
    public static class FeedbackStatuses
    {
        public const string None = "none";
        public const string MarkedSpam = "marked_spam";
        public const string MarkedHam = "marked_ham";
    }
}
