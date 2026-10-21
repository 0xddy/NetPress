using DotNet.Testcontainers.Configurations;

namespace NetPress.Integration.Tests;

/// <summary>Docker 是否可用。不可用时 PostgreSQL 用例跳过而不是失败；CI 上 Docker 始终存在。</summary>
internal static class DockerProbe
{
    public static bool IsAvailable { get; } = Probe();

    private static bool Probe()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("NETPRESS_SKIP_DOCKER_TESTS"), "1", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            return TestcontainersSettings.OS.DockerEndpointAuthConfig is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
