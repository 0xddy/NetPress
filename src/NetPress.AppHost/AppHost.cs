var builder = DistributedApplication.CreateBuilder(args);

var redis = builder.AddRedis("redis");

// 收测试邮件
var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "latest")
    .WithHttpEndpoint(targetPort: 8025, name: "http")
    .WithEndpoint(targetPort: 1025, name: "smtp", scheme: "tcp");

var host = builder.AddProject<Projects.NetPress_Host>("host")
    .WithReference(redis)
    .WithEnvironment("Mail__Host", mailpit.GetEndpoint("smtp"))
    .WithExternalHttpEndpoints();

switch ((builder.Configuration["Database:Provider"] ?? "postgresql").ToLowerInvariant())
{
    case "postgresql" or "postgres" or "npgsql":
        var postgres = builder.AddPostgres("postgres").WithDataVolume(builder.Configuration["Postgres:DataVolume"]);
        var database = postgres.AddDatabase("netpress");
        host.WithReference(database).WaitFor(database).WithEnvironment("Database__Provider", "postgresql");
        break;
    case "mysql":
        // MySQL 连接复用外部容器，数据盘由开发环境配置绑定。
        host.WithReference(builder.AddConnectionString("netpress")).WithEnvironment("Database__Provider", "mysql");
        break;
    case "sqlite":
        host.WithEnvironment("Database__Provider", "sqlite");
        break;
    default:
        throw new InvalidOperationException("数据库提供者必须是 sqlite、postgresql 或 mysql。");
}

if (builder.Configuration["NetPress:DataDirectory"] is { Length: > 0 } directory)
{
    host.WithEnvironment("DataDirectory", directory);
}

builder.Build().Run();
