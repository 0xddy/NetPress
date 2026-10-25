using System.Text.Json;

namespace NetPress.Launcher;

/// <summary>启动器的本地设置，存在 %APPDATA%\NetPress\launcher.json。</summary>
internal sealed class LauncherSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetPress", "launcher.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string? RepoPath { get; set; }

    public int Port { get; set; } = 5080;

    public bool BuildBackend { get; set; } = true;

    public bool BuildFrontend { get; set; }

    public bool OpenAdminWhenReady { get; set; }

    public static LauncherSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 设置坏了就用缺省值
        }

        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 存不下不影响使用
        }
    }

    /// <summary>仓库根：含 NetPress.slnx 的目录。</summary>
    public static bool IsRepoRoot(string? path) =>
        !string.IsNullOrWhiteSpace(path) && File.Exists(Path.Combine(path, "NetPress.slnx"));

    /// <summary>从 exe 所在目录与当前目录往上找仓库根。</summary>
    public static string? FindRepoRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (IsRepoRoot(dir.FullName))
                {
                    return dir.FullName;
                }
            }
        }

        return null;
    }
}
