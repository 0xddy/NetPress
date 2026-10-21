using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace NetPress.Generators;

/// <summary>
/// 插件只能引用 NetPress.Sdk、NetPress.Sdk.Data、NetPress.Testing 和其他插件公开的契约程序集（*.Contracts）。
/// 引用内核或子系统程序集直接报错。宿主项目可用 MSBuild 属性 <c>NetPressAllowInternalReferences=true</c> 关闭。
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ForbiddenReferenceAnalyzer : DiagnosticAnalyzer
{
    private static readonly ImmutableHashSet<string> Allowed = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "NetPress.Sdk",
        "NetPress.Sdk.Data",
        "NetPress.Sdk.Generators",
        "NetPress.Testing");

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.ForbiddenReference);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationAction(static compilationContext =>
        {
            if (compilationContext.Options.AnalyzerConfigOptionsProvider.GlobalOptions.TryGetValue("build_property.NetPressAllowInternalReferences", out var allow)
                && string.Equals(allow, "true", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // 测试项目需要 NetPress.Testing 及其依赖
            if (compilationContext.Compilation.AssemblyName is { } assemblyName && assemblyName.EndsWith(".Tests", StringComparison.Ordinal))
            {
                return;
            }

            foreach (var reference in compilationContext.Compilation.ReferencedAssemblyNames)
            {
                var name = reference.Name;
                if (!name.StartsWith("NetPress.", StringComparison.Ordinal) || Allowed.Contains(name) || name.EndsWith(".Contracts", StringComparison.Ordinal))
                {
                    continue;
                }

                compilationContext.ReportDiagnostic(Diagnostic.Create(Descriptors.ForbiddenReference, Location.None, name));
            }
        });
    }
}
