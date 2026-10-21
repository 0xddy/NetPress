# NetPress.Testing

插件测试夹具，随 SDK 发布。目标用法（阶段 2 起可用）：

```csharp
await using var site = await fixture.CreateSiteAsync(plugins: [typeof(EventsPlugin)]);
var result = await site.Content.SaveAsync(new ContentDraft("event") { Title = "读书会" });
Assert.True(result.Vetoed);
```

当前只提供 `ShellFixture.Clock`（`FakeTimeProvider`）。
