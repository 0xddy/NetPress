using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using NetPress.Benchmarks;

// 进程内工具链：不生成临时项目，不受仓库 Directory.Build.props（MinVer、禁用 API 分析器）影响。
// 用法：dotnet run -c Release --project benchmarks/NetPress.Benchmarks -- --filter '*Hook*'
var config = DefaultConfig.Instance.AddJob(Job.Default.WithToolchain(InProcessEmitToolchain.Instance).WithId("in-process"));
BenchmarkSwitcher.FromAssembly(typeof(HookBenchmarks).Assembly).Run(args, config);
