namespace NetPress.Launcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new LauncherForm(autoStart: args.Contains("--start", StringComparer.OrdinalIgnoreCase)));
    }
}
