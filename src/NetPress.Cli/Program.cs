using System.Text;
using NetPress.Cli;

// Windows 终端默认代码页会把中文输出成乱码
Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

using var shutdown = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    shutdown.Cancel();
};

return await CliApp.RunAsync(args, Console.Out, Console.Error, cancellationToken: shutdown.Token);
