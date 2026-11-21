using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Blocks;
using NetPress.Modules.Posts;
using NetPress.Plugins.TotalCache;
using NetPress.Themes;

namespace NetPress.Contents.Tests;

/// <summary>从实际主题模板和区块验证片段复用、局部清理和私有输出。</summary>
public sealed class TotalCacheFragmentTests
{
    private const string Settings = "/api/netpress.total-cache/v1/read-cache";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Liquid片段按标签位置和区块隔离_命中仍渲染页面_有副作用时透传()
    {
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(
            [typeof(PostsPlugin), typeof(TotalCachePlugin), typeof(FragmentProbePlugin)], cancellationToken: Ct);
        var admin = (await TestUsers.CreateAsync(site, Ct)).Admin;
        const string template = """
            {% layout 'base' %}
            <s id="outside">{{ 'outside' | fragment_probe }}</s>
            {% cache 'sidebar:identical' %}<s id="first">{{ 'first' | fragment_probe }}</s>{% endcache %}
            {% cache 'sidebar:identical' %}<s id="second">{{ 'second' | fragment_probe }}</s>{% endcache %}
            {% cache 'default-key' %}<s id="default">{{ 'default' | fragment_probe }}</s>{% endcache %}
            {% cache 'outer:key' %}<s id="outer">{{ 'outer' | fragment_probe }}</s>
              {% cache 'inner:key' %}<s id="inner">{{ 'inner' | fragment_probe }}</s>{% endcache %}
            {% endcache %}
            {% cache 'partial-wrapper' %}{% render 'parts/fragment-test.liquid' %}{% endcache %}
            {% for n in (1..3) %}
              {% cache n %}{% if n == 2 %}{% continue %}{% endif %}<b>{{ n }}</b>{% endcache %}<i>{{ n }}</i>
            {% endfor %}
            {% if content.slug == 'fragment-effects' %}
              {% cache 'nonce' %}<s id="nonce">{{ csp_nonce }}</s>{% endcache %}
              {% cache 'asset' %}{% asset 'fragment-test' %}<s id="asset">{{ 'asset' | fragment_probe }}</s>{% endcache %}
              {% assign captured = 'none' %}
              {% cache 'capture' %}{% capture captured %}new-value{% endcapture %}<s id="capture">{{ 'capture' | fragment_probe }}</s>{% endcache %}
              <s id="assigned">{{ captured }}</s>
            {% endif %}
            {% if content.slug == 'fragment-csrf' %}
              {% cache 'csrf' %}<s id="csrf">{{ csrf_token }}</s>{% endcache %}
            {% endif %}
            {{ content.body }}
            """;

        await SaveTemplateAsync("templates/single.liquid", template);
        await SaveTemplateAsync("parts/fragment-test.liquid", """
            {% cache 'partial' %}<s id="partial">{{ 'partial' | fragment_probe }}</s>{% endcache %}
            """);
        await SaveTemplateAsync("blocks/core/paragraph.liquid", """
            {% cache 'block' %}<s id="{{ block.id }}">{{ block.id | fragment_probe }}</s>{% endcache %}
            """);
        await SaveContentAsync("fragment-main", blocks: [new Block { Id = "block-a", Type = "core/paragraph" }, new Block { Id = "block-b", Type = "core/paragraph" }]);
        await SaveContentAsync("fragment-effects");
        await SaveContentAsync("fragment-csrf");
        await SaveContentAsync("fragment-protected", password: "fixture-pass");

        var unselected = await PageAsync("/fragment-main");
        Assert.NotEqual(Marker("first", unselected), Marker("first", await PageAsync("/fragment-main")));
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Settings,
            new { fragmentEnabled = true, lifetimeSeconds = 90, storage = "memory" }, admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", "/api/netpress.total-cache/v1/settings",
            new { enabled = true, lifetimeSeconds = 90 }, admin, cancellationToken: Ct)).StatusCode);

        var cold = await PageAsync("/fragment-main");
        var warm = await PageAsync("/fragment-main");
        Assert.NotEqual(Marker("outside", cold), Marker("outside", warm));
        Assert.NotEqual(Marker("outer", cold), Marker("outer", warm));
        foreach (var id in new[] { "first", "second", "default", "block-a", "block-b", "partial", "inner" })
            Assert.Equal(Marker(id, cold), Marker(id, warm));
        Assert.NotEqual(Marker("first", warm), Marker("second", warm));
        Assert.NotEqual(Marker("block-a", warm), Marker("block-b", warm));
        Assert.Contains("<b>1</b><i>1</i>", warm, StringComparison.Ordinal);
        Assert.Contains("<b>3</b><i>3</i>", warm, StringComparison.Ordinal);
        Assert.DoesNotContain("<i>2</i>", warm, StringComparison.Ordinal);

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", Settings + "/fragments/sidebar/purge",
            user: admin, cancellationToken: Ct)).StatusCode);
        var purged = await PageAsync("/fragment-main");
        Assert.NotEqual(Marker("first", warm), Marker("first", purged));
        Assert.NotEqual(Marker("second", warm), Marker("second", purged));
        Assert.Equal(Marker("default", warm), Marker("default", purged));
        Assert.Equal(Marker("inner", warm), Marker("inner", purged));

        Assert.Equal(StatusCodes.Status204NoContent, (await ApiClient.SendAsync(site, "POST", Settings + "/fragments/inner/purge",
            user: admin, cancellationToken: Ct)).StatusCode);
        var refilled = await PageAsync("/fragment-main");
        Assert.NotEqual(Marker("inner", purged), Marker("inner", refilled));
        Assert.Equal(Marker("default", purged), Marker("default", refilled));
        Assert.Equal(Marker("first", purged), Marker("first", refilled));
        Assert.Equal(Marker("inner", refilled), Marker("inner", await PageAsync("/fragment-main")));

        var effectsA = await PageAsync("/fragment-effects");
        var effectsB = await PageAsync("/fragment-effects");
        foreach (var id in new[] { "nonce", "asset", "capture" })
            Assert.NotEqual(Marker(id, effectsA), Marker(id, effectsB));
        Assert.Contains("/fragment-test.css", effectsB, StringComparison.Ordinal);
        Assert.Equal("new-value", Marker("assigned", effectsB));
        Assert.NotEqual(Marker("csrf", await PageAsync("/fragment-csrf")), Marker("csrf", await PageAsync("/fragment-csrf")));
        Assert.NotEqual(Marker("first", await PageAsync("/fragment-protected")), Marker("first", await PageAsync("/fragment-protected")));

        await SaveTemplateAsync("templates/single.liquid", template.Replace("'first' | fragment_probe", "'changed' | fragment_probe", StringComparison.Ordinal));
        Assert.StartsWith("changed-", Marker("first", await PageAsync("/fragment-main")), StringComparison.Ordinal);

        async Task SaveTemplateAsync(string path, string text)
        {
            await using var scope = site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<ITemplateOverrideStore>().SaveAsync("aurora", path, text, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        async Task SaveContentAsync(string slug, string? password = null, Block[]? blocks = null)
        {
            await using var scope = site.CreateScope();
            var saved = await scope.ServiceProvider.GetRequiredService<IContentStore>().SaveAsync(new ContentDraft("post")
            {
                Status = ContentStatus.Published,
                Title = slug,
                Slug = slug,
                Password = password,
                Body = new BlockTree { Blocks = blocks ?? [] },
            }, Ct);
            Assert.False(saved.Vetoed, string.Join("；", saved.Messages));
        }

        async Task<string> PageAsync(string path)
        {
            var response = await site.SendAsync(path, Ct);
            Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
            return response.Body;
        }
    }

    private static string Marker(string id, string html) =>
        html.Split($"<s id=\"{id}\">", 2, StringSplitOptions.None)[1].Split("</s>", 2, StringSplitOptions.None)[0];

    public sealed class FragmentProbePlugin : Plugin
    {
        public override void Configure(IShellBuilder shell)
        {
            var sequence = 0;
            shell.Assets.Style("fragment-test", "/fragment-test.css");
            shell.Liquid.Filter("fragment_probe", (input, _, _) => ValueTask.FromResult<object?>(
                $"{input}-{Interlocked.Increment(ref sequence)}"));
        }
    }
}
