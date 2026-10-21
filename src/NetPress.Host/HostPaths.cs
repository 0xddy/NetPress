namespace NetPress.Host;

/// <summary>宿主路径约定。</summary>
internal static class HostPaths
{
    /// <summary>
    /// 解析数据目录：配置项 <c>DataDirectory</c>（环境变量 <c>DataDirectory</c>）优先，否则是内容根下的 <c>data/</c>。
    /// 目录不存在时尝试创建；创建失败不阻止启动（Hello 页和健康检查不依赖它），由后续访问数据库时报错。
    /// </summary>
    /// <param name="configuration">配置。</param>
    /// <param name="environment">宿主环境。</param>
    /// <returns>数据目录的绝对路径。</returns>
    public static string ResolveDataDirectory(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration["DataDirectory"];
        var directory = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(environment.ContentRootPath, "data")
            : Path.GetFullPath(configured);

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 留给数据库初始化时报错，这里不中断启动
        }

        return directory;
    }
}
