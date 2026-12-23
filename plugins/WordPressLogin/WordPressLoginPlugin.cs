using NetPress.Users;

namespace NetPress.Plugins.WordPressLogin;

/// <summary>WordPress 登录兼容插件：向基座外部历史密码校验注册表登记 <c>$P$</c> 与 <c>$wp$2y$</c> 格式核验器。</summary>
public sealed class WordPressLoginPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
        var verifiers = shell.Registry<IPasswordHashVerifierRegistry>();
        verifiers.Add("$P$", WordPressPasswordVerifier.VerifyPhpass);
        verifiers.Add("$wp$2y$", WordPressPasswordVerifier.VerifyWpBcrypt);
    }
}
