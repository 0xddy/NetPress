using System.Runtime.CompilerServices;

namespace NetPress.UI.Tests;

/// <summary>快照测试的设置：不弹差异工具，快照放 Snapshots/ 目录。</summary>
internal static class VerifyConfiguration
{
    [ModuleInitializer]
    public static void Initialize()
    {
        DiffEngine.DiffRunner.Disabled = true;
        VerifierSettings.UseStrictJson();
        Verifier.DerivePathInfo(static (sourceFile, projectDirectory, type, method) =>
            new PathInfo(Path.Combine(projectDirectory, "Snapshots"), type.Name, method.Name));
    }
}
