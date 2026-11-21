using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

/// <summary>一个站点串联正式保存的非破坏性属性检查、编辑修正、自动保存和修订恢复。</summary>
public sealed class BlockSaveReviewTests
{
    private const string ReviewType = "tests/save-review";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 正式保存只标记问题且编辑修正和恢复重新检查工作副本()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync([typeof(PostsPlugin), typeof(ReviewPlugin)], cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var raw = BlockTree.Parse("""
            {"v":1,"blocks":[
              {"id":"parent","type":"tests/save-review","v":2,"name":"保留名称",
               "attrs":{"title":"父区块","extra":{"keep":[1,"原值"]}},
               "children":[{"id":"invalid-child","type":"tests/save-review","v":2,
                 "attrs":{"title":42,"align":"diagonal","count":99,"labels":[true],"extra":"保留"}}]},
              {"id":"missing","type":"tests/save-review","v":2,"attrs":{"extra":true}},
              {"id":"non-object","type":"tests/save-review","v":2,"attrs":["原始数组",42]},
              {"id":"legacy","type":"tests/save-review","attrs":{"oldTitle":"可迁移的标题","extra":"不写回迁移"}},
              {"id":"defaults","type":"tests/save-review","v":2,"needsReview":true,"attrs":{"title":"缺省值通过检查"}},
              {"id":"bound","type":"tests/save-review","v":2,"attrs":{"extra":"等待绑定"},
               "bindings":{"title":{"source":"tests/unavailable","args":{"key":"title"}}}},
              {"id":"bad-fallback","type":"tests/save-review","v":2,"attrs":{"title":false},
               "bindings":{"title":{"source":"tests/unavailable"}}},
              {"id":"unknown","type":"disabled/review","needsReview":true,"attrs":{"raw":[false,7]}},
              {"id":"unknown-clean","type":"disabled/review","attrs":"原样往返"},
              {"id":"future","type":"tests/save-review","v":99,"needsReview":true,"attrs":{"title":false,"future":7}},
              {"id":"future-clean","type":"tests/save-review","v":99,"attrs":{"title":false}},
              {"id":"bad-migration","type":"tests/save-review","attrs":{"oldTitle":17,"extra":"迁移失败仍保留"}},
              {"id":"portfolio-query","type":"core/query","needsReview":true,
               "attrs":{"offset":"7","perPage":"3","pages":"0","query":{"offset":"7","perPage":3,"pages":0}}},
              {"id":"query-negative","type":"core/query","attrs":{"offset":"-1"}},
              {"id":"query-size","type":"core/query","attrs":{"perPage":"101"}},
              {"id":"query-fraction","type":"core/query","attrs":{"pages":"1.5"}},
              {"id":"query-overflow","type":"core/query","attrs":{"offset":"2147483648"}},
              {"id":"audio-placeholder","type":"core/audio","attrs":{"src":"#"}},
              {"id":"audio-placeholder-old","type":"core/audio","needsReview":true,"attrs":{"src":"#"}},
              {"id":"audio-fragment","type":"core/audio","attrs":{"src":"#section"}},
              {"id":"audio-unsafe","type":"core/audio","attrs":{"src":"javascript:alert(1)"}},
              {"id":"image-fragment","type":"core/image","attrs":{"src":"#"}}
            ]}
            """);
        var rawJson = raw.ToJson();
        var expected = BlockTree.Parse(rawJson);
        foreach (var block in expected.Flatten())
        {
            block.NeedsReview = block.Id is "invalid-child" or "missing" or "non-object" or "bad-fallback"
                or "unknown" or "future" or "bad-migration" or "query-negative" or "query-size" or "query-fraction" or "query-overflow"
                or "audio-fragment" or "audio-unsafe" or "image-fragment";
        }

        // SDK 正式保存仅改诊断位；迁移和缺省值只用于检查，不覆盖编辑器原始数据。
        long id;
        long revisionId;
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var result = await store.SaveAsync(new ContentDraft("post")
            {
                Title = "区块属性检查",
                Slug = "block-save-review",
                Body = raw,
            }, Ct);
            Assert.False(result.Vetoed, string.Join("；", result.Messages));
            Assert.Equal(expected.ToJson(), result.Content!.Body.ToJson());
            id = result.Content.Id;
            var revision = Assert.Single(await store.RevisionsAsync(id, cancellationToken: Ct));
            revisionId = revision.Id;
            Assert.Equal(expected.ToJson(), revision.Body.ToJson());
        }

        Assert.Equal(rawJson, raw.ToJson());
        var path = $"/api/v1/content/post/{id}";
        AssertBody(expected, await RequestAsync(site, "GET", path, users.Admin));
        AssertBody(expected, await RequestAsync(site, "GET", $"{path}/revisions/{revisionId}", users.Admin));
        await AssertStoredAsync(site, id, expected);

        // REST 接受同一份未检查的正文，并且序列化只为问题区块写 bool true。
        var updated = await RequestAsync(site, "PUT", path, users.Admin, new { body = raw });
        AssertBody(expected, updated);
        var exported = updated.GetProperty("body").GetProperty("blocks");
        Assert.False(exported[0].TryGetProperty("needsReview", out _));
        Assert.Equal(JsonValueKind.True, exported[0].GetProperty("children")[0].GetProperty("needsReview").ValueKind);
        Assert.False(exported[4].TryGetProperty("needsReview", out _));

        // 编辑器修正后沿用旧的 true 标记提交，正式保存必须重新检查并移除标记。
        var fixedTree = BlockTree.Parse(expected.ToJson());
        foreach (var block in fixedTree.Flatten().Where(static block => block.Id is
                     "invalid-child" or "missing" or "non-object" or "bad-fallback" or "bad-migration"))
        {
            block.Attrs = JsonSerializer.SerializeToElement(new { title = "已修正", extra = block.Id });
            block.Version = 2;
        }

        var fixedExpected = BlockTree.Parse(fixedTree.ToJson());
        foreach (var block in fixedExpected.Flatten().Where(static block => block.Type == ReviewType && block.Version != 99))
        {
            block.NeedsReview = false;
        }

        AssertBody(fixedExpected, await RequestAsync(site, "PUT", path, users.Admin, new { body = fixedTree }));
        await AssertStoredAsync(site, id, fixedExpected);

        // 自动保存留下未检查的工作副本，既不替换正式正文，也不提前补标记或移除旧标记。
        var beforeAutosave = await RequestAsync(site, "GET", path, users.Admin);
        var autosave = await RequestAsync(site, "POST", path + "/autosave", users.Admin, new { body = raw });
        var autosaveId = autosave.GetProperty("id").GetInt64();
        AssertBody(raw, autosave);
        AssertBody(raw, await RequestAsync(site, "GET", $"{path}/revisions/{autosaveId}", users.Admin));
        var afterAutosave = await RequestAsync(site, "GET", path, users.Admin);
        AssertBody(fixedExpected, afterAutosave);
        Assert.Equal(beforeAutosave.GetProperty("version").GetInt32(), afterAutosave.GetProperty("version").GetInt32());
        await using (var scope = site.CreateScope())
        {
            var revision = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetRevisionAsync(autosaveId, Ct);
            Assert.NotNull(revision);
            Assert.Equal(rawJson, revision.Body.ToJson());
        }

        // 恢复自动保存经过正式保存，生成诊断后的正文和正式修订，并消费该作者的自动保存。
        AssertBody(expected, await RequestAsync(site, "POST", $"{path}/revisions/{autosaveId}/restore", users.Admin));
        AssertBody(expected, await RequestAsync(site, "GET", path, users.Admin));
        await AssertStoredAsync(site, id, expected);
        await using (var scope = site.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var revision = (await store.RevisionsAsync(id, cancellationToken: Ct))[0];
            Assert.Equal(expected.ToJson(), revision.Body.ToJson());
            Assert.Null(await store.GetRevisionAsync(autosaveId, Ct));
        }
    }

    private static async Task AssertStoredAsync(TestSite site, long id, BlockTree expected)
    {
        await using var scope = site.CreateScope();
        var content = await scope.ServiceProvider.GetRequiredService<IContentStore>().GetAsync(id, Ct);
        Assert.NotNull(content);
        Assert.Equal(expected.ToJson(), content.Body.ToJson());
    }

    private static void AssertBody(BlockTree expected, JsonElement response) =>
        Assert.Equal(expected.ToJson(), BlockTree.Parse(response.GetProperty("body").GetRawText()).ToJson());

    private static async Task<JsonElement> RequestAsync(TestSite site, string method, string path, ClaimsPrincipal user, object? body = null)
    {
        var response = await ApiClient.SendAsync(site, method, path, body, user, cancellationToken: Ct);
        Assert.True(response.StatusCode == StatusCodes.Status200OK, $"{method} {path} 应为 200，实际 {response.StatusCode}：{response.Body}");
        return ApiClient.Json(response);
    }

    /// <summary>仅经 SDK 注册可迁移、带必填和缺省属性的测试区块，不注册绑定源以验证保存不读取它。</summary>
    public sealed class ReviewPlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            ArgumentNullException.ThrowIfNull(shell);
            shell.Blocks.Add(ReviewType, block => block.Title("保存属性检查").Version(2)
                .Attribute(new BlockAttributeDefinition { Name = "title", Type = BlockAttributeType.Text, Required = true })
                .Attribute(new BlockAttributeDefinition
                {
                    Name = "align",
                    Type = BlockAttributeType.Enum,
                    Required = true,
                    Values = ["left", "right"],
                    Default = JsonSerializer.SerializeToElement("left"),
                })
                .Attribute(BlockAttributeDefinition.WholeNumber("count", min: 1, max: 5))
                .Attribute(BlockAttributeDefinition.List("labels", BlockAttributeType.Text))
                .Content(BlockContent.Blocks())
                .Migrate(static (attrs, _) =>
                {
                    if (attrs.TryGetPropertyValue("oldTitle", out var oldTitle))
                    {
                        attrs["title"] = oldTitle?.GetValue<string>();
                        attrs.Remove("oldTitle");
                    }

                    return attrs;
                }));
        }
    }
}
