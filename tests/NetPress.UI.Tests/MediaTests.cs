namespace NetPress.UI.Tests;

/// <summary>媒体字段（规范 P05 特色图、字段类型 media）：选择器弹窗的入口与 hidden 值。</summary>
public sealed class MediaTests : ComponentTest
{
    [Fact]
    public Task 还没选的媒体字段() =>
        Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "iconMediaId")
            .Add(x => x.Label, "图标"));

    [Fact]
    public Task 特色图是宽版缩略() =>
        Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "featuredMediaId")
            .Add(x => x.Label, "特色图")
            .Add(x => x.Help, "列表与分享卡片用这张。")
            .Add(x => x.Wide, true)
            .Add(x => x.Value, 12L)
            .Add(x => x.Url, "/media/2026/10/cover.webp")
            .Add(x => x.FileName, "cover.webp"));

    [Fact]
    public Task 必填带错误() =>
        Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "avatarMediaId")
            .Add(x => x.Label, "头像")
            .Add(x => x.Required, true)
            .Add(x => x.Error, "要选一张图片。"));

    [Fact]
    public Task 禁用时两个按钮都不能点() =>
        Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "featuredMediaId")
            .Add(x => x.Label, "特色图")
            .Add(x => x.Disabled, true)
            .Add(x => x.Value, 12L)
            .Add(x => x.Url, "/media/2026/10/cover.webp")
            .Add(x => x.FileName, "cover.webp"));

    [Fact]
    public Task 限定视频并透传属性() =>
        Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "trailerMediaId")
            .Add(x => x.Label, "预告片")
            .Add(x => x.Mime, "video/")
            .AddUnmatched("data-np-dirty", "")
            .AddUnmatched("class", "pg-x"));
}
