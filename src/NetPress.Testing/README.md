# NetPress.Testing

插件测试夹具，随 SDK 发布。一行起一个完整站点（SQLite 临时库，内容、路由、主题、区块、用户、媒体、任务、API 全部就位），然后断言钩子、渲染、API 的行为：

```csharp
public sealed class EventsPluginTests : IAsyncLifetime
{
    private readonly ShellFixture _fixture = new();

    [Fact]
    public async Task 结束时间早于开始时间时拒绝保存()
    {
        await using var site = await _fixture.CreateSiteAsync(new TestSiteOptions(), plugins: [typeof(EventsPlugin)]);
        var result = await site.Content.SaveAsync(new ContentDraft("event") { Title = "读书会", /* … */ });
        Assert.True(result.Vetoed);

        var page = await site.SendAsync("/events/reading-club");
        Assert.Equal(200, page.StatusCode);
    }
}
```

- `TestSiteOptions`：`DatabasePath`（空则临时文件）、`ThemesPath` 与 `Theme`（空则没有主题，页面由核心兜底模板渲染）、`UploadsDirectory`、`RunJobsWorker`。
- `TestSite`：`Content`、`Terms`、`Users`、`Menus`、`Settings`、`Media`、`Hooks`（一个长期作用域里的核心服务，Shell 重建后自动换新）、`SendAsync(path)` / `SendAsync(TestRequest)`（把请求送进 Shell 管线，拿状态码、正文、响应头）、`CreateScope()`、`ReloadAsync(plugins)`、`ShellHost`、`Shell`。
- `ShellFixture.Clock` 是 `FakeTimeProvider`（初始 2026-01-01T00:00:00Z），定时发布之类的测试用它拨时间。
- 只测内核与钩子、不需要数据库时，用不带 `TestSiteOptions` 的 `CreateSiteAsync(plugins)`。

`dotnet new netpress-plugin` 生成的项目自带一个用它写的测试项目。
