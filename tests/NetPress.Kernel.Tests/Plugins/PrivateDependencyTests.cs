using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Kernel.Plugins;
using NetPress.Kernel.Tests.Shells;
using NetPress.Shells;
using NetPress.Testing;
using NuGet.Versioning;

namespace NetPress.Kernel.Tests.Plugins;

/// <summary>
/// 测试时用 Roslyn 现编两个插件，各带一份同名私有依赖 <c>Acme.Shared</c> 的不同版本（1.0.0.0 与 2.0.0.0）。
/// 整个测试类只编一次：类夹具在第一个用例前构造、最后一个用例后释放，编译产物目录随之删掉。
/// </summary>
public sealed class PrivateDependencyPlugins : IDisposable
{
    private const string RuntimeTarget = ".NETCoreApp,Version=v10.0";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "netpress-tests", "private-deps-" + Guid.NewGuid().ToString("N"));

    public PrivateDependencyPlugins()
    {
        var platform = PlatformReferences();

        // 两个插件的私有依赖同名不同版本：A 看到 "1"，B 看到 "2"
        DirectoryA = Build(platform, "A", "a", "acme.plugin-a", "1.0.0.0", "1");
        DirectoryB = Build(platform, "B", "b", "acme.plugin-b", "2.0.0.0", "2");
    }

    /// <summary>插件 A 的开发目录（plugin.json + 主程序集 + 私有依赖 + deps.json）。</summary>
    public string DirectoryA { get; }

    /// <summary>插件 B 的开发目录。</summary>
    public string DirectoryB { get; }

    /// <summary>删掉编译产物；影子副本在另一个目录下，这里不会被上下文锁住。</summary>
    public void Dispose() => DeleteDirectory(_root);

    /// <summary>尽力删一个临时目录：影子副本在上下文回收前仍被锁定，删不掉就留给系统临时目录清理。</summary>
    internal static void DeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 程序集文件还被映射着，下次再清
        }
    }

    /// <summary>编译一个插件及它的私有依赖，按开发目录的样子摆好文件。</summary>
    private string Build(IReadOnlyList<MetadataReference> platform, string letter, string hookId, string pluginId, string sharedAssemblyVersion, string sharedMarker)
    {
        var directory = Path.Combine(_root, "plugin" + hookId);
        Directory.CreateDirectory(directory);

        // 私有依赖先编出镜像：用 CreateFromImage 而不是 CreateFromFile，免得 Roslyn 一直映射着这个文件
        var sharedImage = Emit("Acme.Shared", SharedSource(sharedAssemblyVersion, sharedMarker), platform);
        File.WriteAllBytes(Path.Combine(directory, "Acme.Shared.dll"), sharedImage);

        var references = new List<MetadataReference>(platform) { MetadataReference.CreateFromImage(sharedImage) };
        var assemblyName = "Acme.Plugin" + letter;
        File.WriteAllBytes(Path.Combine(directory, assemblyName + ".dll"), Emit(assemblyName, PluginSource(letter, hookId), references));

        // AssemblyDependencyResolver 只认 deps.json：没有它，插件上下文解析不到自己目录里的私有依赖
        File.WriteAllText(Path.Combine(directory, assemblyName + ".deps.json"), DepsJson(assemblyName));
        File.WriteAllText(Path.Combine(directory, "plugin.json"), ManifestJson(pluginId, letter, assemblyName));
        return directory;
    }

    /// <summary>编译一份源码为程序集镜像；失败就把错误诊断原样报出来。</summary>
    internal static byte[] Emit(string assemblyName, string source, IReadOnlyList<MetadataReference> references)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var buffer = new MemoryStream();
        var result = compilation.Emit(buffer);
        if (!result.Success)
        {
            var errors = result.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Select(static d => d.ToString());
            Assert.Fail($"编译 {assemblyName} 失败：{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        }

        return buffer.ToArray();
    }

    /// <summary>编译用的元数据引用：运行时的全部可信程序集（BCL 与 ASP.NET Core）再加上宿主的 SDK。</summary>
    internal static IReadOnlyList<MetadataReference> PlatformReferences()
    {
        var trusted = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        Assert.False(string.IsNullOrEmpty(trusted), "测试宿主没有 TRUSTED_PLATFORM_ASSEMBLIES，拿不到编译用的引用");

        // 按文件名去重：同一个程序集身份出现两次会让 Roslyn 报 CS1703
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in trusted!.Split(Path.PathSeparator))
        {
            if (path.Length > 0)
            {
                paths[Path.GetFileName(path)] = path;
            }
        }

        var sdk = typeof(Plugin).Assembly.Location;
        paths.TryAdd(Path.GetFileName(sdk), sdk);
        return [.. paths.Values.Select(static p => MetadataReference.CreateFromFile(p))];
    }

    /// <summary>私有依赖的源码：同一个类型，版本标记与程序集版本随参数变。</summary>
    private static string SharedSource(string assemblyVersion, string marker) =>
        $$"""
        [assembly: global::System.Reflection.AssemblyVersion("{{assemblyVersion}}")]

        namespace Acme.Shared
        {
            public static class SharedInfo
            {
                public static string Version => "{{marker}}";
            }
        }
        """;

    /// <summary>插件的源码：Filter 钩子里读自己那份私有依赖的版本标记。</summary>
    private static string PluginSource(string letter, string hookId) =>
        $$"""
        [assembly: global::NetPress.Plugins.PluginEntry(typeof(global::Acme.Plugin{{letter}}.{{letter}}Plugin))]

        namespace Acme.Plugin{{letter}};

        public sealed class {{letter}}Plugin : global::NetPress.Plugin
        {
            public override void Configure(global::NetPress.IShellBuilder shell)
                => shell.Hooks.Filter(
                    global::NetPress.Contents.ContentHooks.Title,
                    static (title, _) => title + "[{{letter}}" + global::Acme.Shared.SharedInfo.Version + "]",
                    id: "{{hookId}}");
        }
        """;

    /// <summary>最小可用的 deps.json：主程序集依赖私有的 Acme.Shared，两者都按「项目」解析（相对插件目录）。</summary>
    private static string DepsJson(string assemblyName) =>
        $$"""
        {
          "runtimeTarget": { "name": "{{RuntimeTarget}}", "signature": "" },
          "compilationOptions": { },
          "targets": {
            "{{RuntimeTarget}}": {
              "{{assemblyName}}/1.0.0": {
                "dependencies": { "Acme.Shared": "1.0.0" },
                "runtime": { "{{assemblyName}}.dll": { } }
              },
              "Acme.Shared/1.0.0": {
                "runtime": { "Acme.Shared.dll": { } }
              }
            }
          },
          "libraries": {
            "{{assemblyName}}/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
            "Acme.Shared/1.0.0": { "type": "project", "serviceable": false, "sha512": "" }
          }
        }
        """;

    /// <summary>插件清单。</summary>
    private static string ManifestJson(string pluginId, string letter, string assemblyName) =>
        $$"""
        {
          "id": "{{pluginId}}",
          "name": "{{letter}}",
          "version": "1.0.0",
          "assembly": "{{assemblyName}}.dll",
          "requires": { "netpress": ">=0.1.0" }
        }
        """;
}

/// <summary>
/// 依赖冲突共存：两个插件各带一份同名私有依赖的不同版本，同时加载、各看自己那一份；停用后两个上下文都卸载。
/// 路线图阶段 5 第 3 周的验收用例。
/// </summary>
public sealed class PrivateDependencyTests : IClassFixture<PrivateDependencyPlugins>, IDisposable
{
    private const string IdA = "acme.plugin-a";
    private const string IdB = "acme.plugin-b";

    private readonly PrivateDependencyPlugins _plugins;
    private readonly string _shadow = Path.Combine(Path.GetTempPath(), "netpress-tests", Guid.NewGuid().ToString("N"));

    public PrivateDependencyTests(PrivateDependencyPlugins plugins)
    {
        ArgumentNullException.ThrowIfNull(plugins);
        _plugins = plugins;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 两个插件各带不同版本的同名私有依赖可以共存()
    {
        await using var fixture = new ShellFixture();
        await using var site = await CreateSiteAsync(fixture);

        await site.Catalog.RefreshAsync(Ct);
        Assert.Equal("1.0.0", Assert.Single(site.Catalog.Find(IdA)).Version.ToString());
        Assert.Equal("1.0.0", Assert.Single(site.Catalog.Find(IdB)).Version.ToString());

        var result = await site.ShellHost.ReloadAsync(EnabledDescriptor(site), Ct);
        Assert.True(result.Succeeded, result.Error?.Message);

        // 实测顺序：同优先级按插件 ID，acme.plugin-a 在 acme.plugin-b 之前；两个标记来自各自那份私有依赖
        await using (var scope = site.CreateScope())
        {
            var hooks = scope.ServiceProvider.GetRequiredService<IHooks>();
            Assert.Equal("t[A1][B2]", hooks.Apply(ContentHooks.Title, "t", new ContentRef(1, "post")));
        }

        // 钩子跑过之后私有依赖才真正被加载，这时再看两个上下文里各有哪一份 Acme.Shared
        var dynamicPlugins = site.Shell.Plugins.Where(static p => !p.Context.IsBuiltIn).ToArray();
        Assert.Equal([IdA, IdB], dynamicPlugins.Select(static p => p.Context.Id));
        Assert.All(dynamicPlugins, static p => Assert.True(p.Loaded.IsCollectible));

        var contextA = dynamicPlugins[0].Loaded.Context!;
        var contextB = dynamicPlugins[1].Loaded.Context!;
        Assert.NotSame(contextA, contextB);
        Assert.Equal(new Version(1, 0, 0, 0), SharedVersionIn(contextA));
        Assert.Equal(new Version(2, 0, 0, 0), SharedVersionIn(contextB));

        var loader = site.HostServices.GetRequiredService<PluginLoader>();
        Assert.Equal([$"{IdA}@1.0.0", $"{IdB}@1.0.0"], loader.Diagnostics().Loaded.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task 停用后两个上下文都卸载()
    {
        await using var fixture = new ShellFixture();
        await using var site = await CreateSiteAsync(fixture);

        await EnableAsync(site);
        await DisableAsync(site);

        // 换到干净的栈上再判断：await 的续体在完成方的状态机帧里同步执行，那一帧还引用着旧 Shell
        await Task.Yield();

        var loader = site.HostServices.GetRequiredService<PluginLoader>();
        Assert.Equal([$"plugin:{IdA}@1.0.0", $"plugin:{IdB}@1.0.0"], loader.Diagnostics().Unloaded.Select(static u => u.Name).Order(StringComparer.Ordinal));

        // 与原型 S1 相同的回收循环：卸载后要先回收插件对象、跑完 LoaderAllocator 的终结器，再回收上下文本身
        var alive = true;
        for (var i = 0; i < 10 && alive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            alive = loader.Diagnostics().Unloaded.Any(static u => u.IsAlive);
        }

        Assert.False(alive, "两个插件的加载上下文在 10 轮 GC 后仍未回收");
        Assert.Empty(loader.Diagnostics().Loaded);
    }

    public void Dispose() => PrivateDependencyPlugins.DeleteDirectory(_shadow);

    /// <summary>某个加载上下文里的 Acme.Shared 只能有一份，返回它的程序集版本。</summary>
    private static Version SharedVersionIn(AssemblyLoadContext context) =>
        Assert.Single(context.Assemblies, static a => string.Equals(a.GetName().Name, "Acme.Shared", StringComparison.Ordinal)).GetName().Version!;

    /// <summary>启用 AlphaPlugin（内置模块的占位）加上两个开发目录里的插件。</summary>
    private static ShellDescriptor EnabledDescriptor(TestSite site) =>
        site.DescriptorFor([typeof(AlphaPlugin)]) with
        {
            Plugins =
            [
                new PluginRef(TestPlugin.IdOf<AlphaPlugin>(), SemanticVersion.Parse("1.0.0")),
                new PluginRef(IdA, SemanticVersion.Parse("1.0.0")),
                new PluginRef(IdB, SemanticVersion.Parse("1.0.0")),
            ],
        };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task EnableAsync(TestSite site)
    {
        var result = await site.ShellHost.ReloadAsync(EnabledDescriptor(site), Ct);
        Assert.True(result.Succeeded, result.Error?.Message);

        // 先跑一次钩子，把两份私有依赖都真正加载进各自的上下文，再测卸载
        await using var scope = site.CreateScope();
        Assert.Equal("t[A1][B2]", scope.ServiceProvider.GetRequiredService<IHooks>().Apply(ContentHooks.Title, "t", new ContentRef(1, "post")));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task DisableAsync(TestSite site)
    {
        var result = await site.ReloadAsync([typeof(AlphaPlugin)], Ct);
        Assert.True(result.Succeeded, result.Error?.Message);
        await result.Retirement!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.DoesNotContain(site.Shell.Plugins, static p => !p.Context.IsBuiltIn);
    }

    private Task<TestSite> CreateSiteAsync(ShellFixture fixture) => fixture.CreateSiteAsync(
        plugins: [typeof(AlphaPlugin)],
        configure: k => k.ConfigurePlugins(o =>
        {
            o.DevPaths.Add(_plugins.DirectoryA);
            o.DevPaths.Add(_plugins.DirectoryB);
            o.ShadowCopyDirectory = _shadow;
        }),
        cancellationToken: Ct);
}
