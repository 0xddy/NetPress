using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using NetPress.Kernel.Shells;

namespace NetPress.Host;

/// <summary>宿主状态页（<c>/_np/hello</c>）：阶段 1 的占位首页，现在显示当前 Shell；首页已由前端控制器与主题接管。</summary>
internal static class HelloPage
{
    private static readonly string Version =
        typeof(HelloPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public static string Render(string databaseProvider, string dataDirectory, ShellHost shellHost)
    {
        var version = WebUtility.HtmlEncode(Version);
        var runtime = WebUtility.HtmlEncode(RuntimeInformation.FrameworkDescription);
        var database = WebUtility.HtmlEncode(databaseProvider);
        var data = WebUtility.HtmlEncode(dataDirectory);
        var shell = WebUtility.HtmlEncode(DescribeShell(shellHost));

        return $$"""
            <!doctype html>
            <html lang="zh-CN">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Hello · NetPress</title>
            <style>
              :root { color-scheme: light dark; --fg: #1f2328; --muted: #656d76; --bg: #fff; --card: #f6f8fa; --accent: #2f5fd0; }
              @media (prefers-color-scheme: dark) { :root { --fg: #e6edf3; --muted: #9da7b3; --bg: #0d1117; --card: #161b22; --accent: #7aa2ff; } }
              body { margin: 0; font: 16px/1.6 system-ui, "PingFang SC", "Microsoft YaHei", sans-serif; color: var(--fg); background: var(--bg); }
              main { max-width: 36rem; margin: 12vh auto; padding: 0 1.25rem; }
              h1 { font-size: 2.5rem; margin: 0 0 .5rem; }
              h1 small { font-size: 1rem; color: var(--muted); font-weight: 400; margin-left: .75rem; }
              p { margin: 0 0 1.25rem; color: var(--muted); }
              dl { display: grid; grid-template-columns: max-content 1fr; gap: .4rem 1.25rem; padding: 1rem 1.25rem; border-radius: .75rem; background: var(--card); }
              dt { color: var(--muted); }
              dd { margin: 0; font-family: ui-monospace, Consolas, monospace; font-size: .9rem; word-break: break-all; }
              a { color: var(--accent); }
            </style>
            </head>
            <body>
            <main>
              <h1>Hello<small>NetPress {{version}}</small></h1>
              <p>宿主已启动。这是状态页；<a href="/">首页</a>由前端控制器按当前主题渲染。</p>
              <dl>
                <dt>运行时</dt><dd>{{runtime}}</dd>
                <dt>数据库</dt><dd>{{database}}</dd>
                <dt>数据目录</dt><dd>{{data}}</dd>
                <dt>Shell</dt><dd>{{shell}}</dd>
                <dt>健康检查</dt><dd><a href="/health">/health</a></dd>
              </dl>
            </main>
            </body>
            </html>
            """;
    }

    private static string DescribeShell(ShellHost shellHost)
    {
        if (!shellHost.IsReady)
        {
            return "尚未就绪";
        }

        var shell = shellHost.Current;
        var plugins = string.Join(", ", shell.Plugins.Select(static p => p.Context.Id));
        var mode = shell.IsSafeMode ? "，安全模式" : "";
        return string.Create(CultureInfo.InvariantCulture, $"版本 {shell.Descriptor.Version}{mode}，构建 {shell.Report.Total.TotalMilliseconds:F1} ms，插件：{plugins}");
    }
}
