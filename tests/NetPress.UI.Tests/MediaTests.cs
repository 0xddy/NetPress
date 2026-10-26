namespace NetPress.UI.Tests;

/// <summary>媒体字段（规范 P05 特色图、字段类型 media）：还没选 / 宽版特色图 / 必填带错误 / 禁用 / 限定类型并透传属性五种样子合成一个场景。</summary>
public sealed class MediaTests : ComponentTest
{
    [Fact]
    public async Task 媒体字段()
    {
        // —— 步骤：还没选的媒体字段 ——
        await Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "iconMediaId")
            .Add(x => x.Label, "图标"), "还没选");

        // —— 步骤：特色图是宽版缩略 ——
        await Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "featuredMediaId")
            .Add(x => x.Label, "特色图")
            .Add(x => x.Help, "列表与分享卡片用这张。")
            .Add(x => x.Wide, true)
            .Add(x => x.Value, 12L)
            .Add(x => x.Url, "/media/2026/10/cover.webp")
            .Add(x => x.FileName, "cover.webp"), "特色图宽版");

        // —— 步骤：必填带错误 ——
        await Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "avatarMediaId")
            .Add(x => x.Label, "头像")
            .Add(x => x.Required, true)
            .Add(x => x.Error, "要选一张图片。"), "必填带错误");

        // —— 步骤：禁用时两个按钮都不能点 ——
        await Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "featuredMediaId")
            .Add(x => x.Label, "特色图")
            .Add(x => x.Disabled, true)
            .Add(x => x.Value, 12L)
            .Add(x => x.Url, "/media/2026/10/cover.webp")
            .Add(x => x.FileName, "cover.webp"), "禁用");

        // —— 步骤：限定视频并透传属性 ——
        await Snapshot<NpMediaField>(p => p
            .Add(x => x.Name, "trailerMediaId")
            .Add(x => x.Label, "预告片")
            .Add(x => x.Mime, "video/")
            .AddUnmatched("data-np-dirty", "")
            .AddUnmatched("class", "pg-x"), "限定视频并透传");
    }
}
