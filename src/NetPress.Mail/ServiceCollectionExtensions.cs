using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetPress.Jobs;
using NetPress.Kernel.Shells;

namespace NetPress.Mail;

/// <summary>把邮件子系统接进宿主。</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册邮件子系统：按 <see cref="MailOptions"/> 挑传输（投递目录 → SMTP → 不发），<see cref="IMailer"/> 走任务队列，任务 <c>mail.send</c> 登记进任务注册表。
    /// 要在 <c>AddNetPressJobs</c> 之后调用。
    /// </summary>
    /// <param name="services">宿主服务。</param>
    /// <param name="configure">改配置。</param>
    /// <returns>宿主服务。</returns>
    public static IServiceCollection AddNetPressMail(this IServiceCollection services, Action<MailOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = new MailOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);
        services.AddSingleton<IShellRegistryContributor, MailRegistryContributor>();
        services.AddSingleton<IShellServiceContributor>(static host => new DelegateShellServiceContributor((shell, _) =>
        {
            var options = host.GetRequiredService<MailOptions>();
            shell.AddSingleton(options);
            shell.AddSingleton<IHostMailTransport>(sp => options.TransportName switch
            {
                "pickup" => new PickupDirectoryMailTransport(options, sp.GetRequiredService<ILogger<PickupDirectoryMailTransport>>(), sp.GetRequiredService<TimeProvider>()),
                "smtp" => new SmtpMailTransport(options, sp.GetRequiredService<ILogger<SmtpMailTransport>>()),
                _ => new NullMailTransport(),
            });
            shell.AddSingleton<IMailTransport>(static sp => sp.GetRequiredService<IHostMailTransport>());
            shell.AddScoped<IMailer, QueuedMailer>();
        }));
        return services;
    }

    private sealed class MailRegistryContributor : IShellRegistryContributor
    {
        public void AddRegistries(RegistrySet registries, ShellBuildContext context) =>
            registries.Get<IJobRegistry>().Add<SendMailHandler, MailMessage>(MailJobs.Send, maxAttempts: MailJobs.MaxAttempts);
    }
}
