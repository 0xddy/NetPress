var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres").WithDataVolume(builder.Configuration["Postgres:DataVolume"]);
var database = postgres.AddDatabase("netpress");
var redis = builder.AddRedis("redis");

// 收测试邮件
var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "latest")
    .WithHttpEndpoint(targetPort: 8025, name: "http")
    .WithEndpoint(targetPort: 1025, name: "smtp", scheme: "tcp");

var host = builder.AddProject<Projects.NetPress_Host>("host")
    .WithReference(database)
    .WithReference(redis)
    .WaitFor(database)
    .WithEnvironment("Database__Provider", "postgresql")
    .WithEnvironment("Mail__Host", mailpit.GetEndpoint("smtp"))
    .WithExternalHttpEndpoints();

if (builder.Configuration["NetPress:DataDirectory"] is { Length: > 0 } directory)
{
    host.WithEnvironment("DataDirectory", directory);
}

builder.Build().Run();
