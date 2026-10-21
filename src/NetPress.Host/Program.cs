using NetPress.Admin;
using NetPress.Api;
using NetPress.Blocks;
using NetPress.Content;
using NetPress.Data;
using NetPress.Data.PostgreSql;
using NetPress.Data.Sqlite;
using NetPress.Host;
using NetPress.Identity;
using NetPress.Jobs;
using NetPress.Kernel;
using NetPress.Media;
using NetPress.Routing;
using NetPress.Theming;

var builder = WebApplication.CreateBuilder(args);

// 数据目录：SQLite 库、上传文件、插件包缓存、密钥。容器里挂到 /data。
var dataDirectory = HostPaths.ResolveDataDirectory(builder.Configuration, builder.Environment);

// 组合根：唯一知道「具体用哪个数据库」的地方。
IDatabaseProvider database = builder.Configuration["Database:Provider"]?.ToUpperInvariant() switch
{
    "POSTGRESQL" or "POSTGRES" or "NPGSQL" => new PostgreSqlDatabaseProvider(),
    _ => new SqliteDatabaseProvider(),
};
var connectionString = builder.Configuration.GetConnectionString("netpress")
    ?? $"Data Source={Path.Combine(dataDirectory, "netpress.db")}";

builder.Services
    .AddNetPressKernel()
    .AddNetPressData(database, connectionString)
    .AddNetPressContent()
    .AddNetPressRouting()
    .AddNetPressTheming()
    .AddNetPressBlocks()
    .AddNetPressIdentity()
    .AddNetPressMedia()
    .AddNetPressJobs()
    .AddNetPressApi()
    .AddNetPressAdmin();

builder.Services.AddHealthChecks();

var app = builder.Build();

app.MapHealthChecks("/health");
app.MapGet("/", (IDatabaseProvider provider) =>
    Results.Content(HelloPage.Render(provider.Name, dataDirectory), "text/html; charset=utf-8"));

app.Run();

/// <summary>供集成测试的 <c>WebApplicationFactory</c> 引用。</summary>
public partial class Program
{
}
