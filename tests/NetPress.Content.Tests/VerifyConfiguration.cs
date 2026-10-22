using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace NetPress.Contents.Tests;

/// <summary>快照测试的设置：不弹差异工具；防伪令牌与 CSP 随机数每次不同，替换成占位。</summary>
internal static class VerifyConfiguration
{
    [ModuleInitializer]
    public static void Initialize()
    {
        DiffEngine.DiffRunner.Disabled = true;
        VerifierSettings.ScrubLinesWithReplace(static line => Regex.Replace(line, "name=\"__RequestVerificationToken\" value=\"[^\"]+\"", "name=\"__RequestVerificationToken\" value=\"{csrf}\""));
        VerifierSettings.ScrubLinesWithReplace(static line => Regex.Replace(line, "nonce=\"[A-Za-z0-9+/=]+\"", "nonce=\"{nonce}\""));
    }
}
