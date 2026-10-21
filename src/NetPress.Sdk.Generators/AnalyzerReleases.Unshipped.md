; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
NP0001 | NetPress | Error | 插件引用了 NetPress 内部程序集
NP0002 | NetPress | Warning | 插件里有可变静态状态
NP0003 | NetPress | Error | 插件程序集里有多个入口类
