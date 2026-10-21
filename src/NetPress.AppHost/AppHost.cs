var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("postgres").WithDataVolume();
var database = postgres.AddDatabase("netpress");
var redis = builder.AddRedis("redis");

// 收测试邮件
var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "latest")
    .WithHttpEndpoint(targetPort: 8025, name: "http")
    .WithEndpoint(targetPort: 1025, name: "smtp", scheme: "tcp");

builder.AddProject<Projects.NetPress_Host>("host")
    .WithReference(database)
    .WithReference(redis)
    .WaitFor(database)
    .WithEnvironment("Database__Provider", "postgresql")
    .WithEnvironment("Mail__Host", mailpit.GetEndpoint("smtp"))
    .WithExternalHttpEndpoints();

builder.Build().Run();
