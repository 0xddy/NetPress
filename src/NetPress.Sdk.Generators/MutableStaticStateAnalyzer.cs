using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace NetPress.Generators;

/// <summary>
/// 插件里不允许可变静态状态：非只读静态字段、带 set 访问器的静态属性。
/// 一切状态通过 DI 以宿主、Shell 或请求作用域持有，这是插件程序集可回收的前提。
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MutableStaticStateAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Descriptors.MutableStaticState);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(AnalyzeField, SymbolKind.Field);
        context.RegisterSymbolAction(AnalyzeProperty, SymbolKind.Property);
    }

    private static void AnalyzeField(SymbolAnalysisContext context)
    {
        var field = (IFieldSymbol)context.Symbol;
        if (!field.IsStatic || field.IsReadOnly || field.IsConst || field.IsImplicitlyDeclared || field.ContainingType.TypeKind == TypeKind.Enum)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Descriptors.MutableStaticState, field.Locations.FirstOrDefault(), field.Name));
    }

    private static void AnalyzeProperty(SymbolAnalysisContext context)
    {
        var property = (IPropertySymbol)context.Symbol;
        if (!property.IsStatic || property.IsImplicitlyDeclared || property.SetMethod is null || property.SetMethod.IsInitOnly)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Descriptors.MutableStaticState, property.Locations.FirstOrDefault(), property.Name));
    }
}
