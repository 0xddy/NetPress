namespace NetPress.Plugins.Mailer;

/// <summary>邮件插件使用的固定标识、权限名、表前缀与任务键。</summary>
public static class MailerIds
{
    /// <summary>插件 ID。</summary>
    public const string Plugin = "netpress.mailer";

    /// <summary>后台根路径。</summary>
    public const string AdminPath = "/admin/mailer";

    /// <summary>独立表前缀（与 <see cref="NetPress.Data.PluginDbContext"/> 约定一致）。</summary>
    public const string TablePrefix = "netpress_mailer_";

    /// <summary>配置存储键。</summary>
    public const string SettingsKey = "netpress.mailer.settings";

    /// <summary>设置更新分布式锁键。</summary>
    public const string SettingsLock = "netpress.mailer:settings";

    /// <summary>日志清理分布式锁键。</summary>
    public const string CleanupLock = "netpress.mailer:cleanup";

    /// <summary>数据保护用途前缀。</summary>
    public const string SecretProtectionPurpose = "NetPress.Plugins.Mailer.Secrets.v1";

    /// <summary>定期清理过期邮件日志任务键。</summary>
    public const string CleanupJob = "mailer.cleanup";

    /// <summary>只读查看概览与发送日志权限。</summary>
    public const string View = "mailer:view";

    /// <summary>管理发信通道、设置、测试发信与重发权限。</summary>
    public const string Manage = "mailer:manage";

    /// <summary>内置支持的发信服务商类型。</summary>
    public static class Providers
    {
        public const string Smtp = "smtp";
        public const string Resend = "resend";
        public const string Postmark = "postmark";
        public const string Brevo = "brevo";
        public const string SendGrid = "sendgrid";
        public const string Mailgun = "mailgun";
        public const string AliyunDm = "aliyun_dm";
        public const string Host = "host";

        public static bool IsSupported(string? provider) => provider is Smtp or Resend or Postmark or Brevo or SendGrid or Mailgun or AliyunDm;
    }

    /// <summary>SMTP 加密方式。</summary>
    public static class SmtpSecurity
    {
        public const string Auto = "auto";
        public const string StartTls = "starttls";
        public const string Ssl = "ssl";
        public const string None = "none";

        public static bool IsSupported(string? mode) => mode is Auto or StartTls or Ssl or None;
    }

    /// <summary>邮件日志状态。</summary>
    public static class LogStatuses
    {
        public const string Queued = "queued";
        public const string Retrying = "retrying";
        public const string Sent = "sent";
        public const string Failed = "failed";
        public const string TestSent = "test_sent";
        public const string TestFailed = "test_failed";
    }
}
