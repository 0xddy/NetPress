using System.Globalization;
using System.Text.Json.Nodes;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents.Taxonomies;
using NetPress.Data;
using NetPress.Kernel.Plugins;
using NetPress.Modules.Posts;
using NetPress.Modules.Seo;
using NetPress.Plugins.SeoTools;
using NetPress.Testing;

namespace NetPress.Contents.Tests;

public sealed class SeoToolsTermScenarioTests
{
    private const string Api = "/api/netpress.seo-tools/v1";
    private const string SiteUrl = "https://term-seo.example.test";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 术语预览用原生表单保存并共用前台模板与列表评分()
    {
        TypePluginSource.Entry[] plugins = [typeof(PostsPlugin), typeof(SeoPlugin), new(typeof(SeoToolsPlugin), Origin: PluginOrigin.Development)];
        await using var factory = new SiteFactory();
        await using var site = await factory.CreateAsync(plugins, cancellationToken: Ct);
        await site.HostServices.GetRequiredService<SiteStore>().SaveAsync("Term Workshop", SiteUrl, "en-US", "UTC", cancellationToken: Ct);
        var users = await TestUsers.CreateAsync(site, Ct);
        var category = Assert.IsType<Term>((await site.Terms.SaveAsync(new TermDraft("category") { Name = "Gear", Slug = "gear" }, Ct)).Term);
        var id = category.Id.ToString(CultureInfo.InvariantCulture);
        var edit = $"/admin/terms/category?edit={id}";
        var endpoint = $"{Api}/terms/category/{id}/assessment";
        var draft = new
        {
            Name = "Camping gear",
            Slug = "camping-gear",
            Description = "Camping gear for a comfortable night in the woods. Bring a tent and light clothing.",
            SeoTitle = "%%term_title%% %%sep%% %%sitename%%",
            SeoDescription = "%%term_description%%",
            Keyphrase = "camping gear",
        };
        Assert.Equal(StatusCodes.Status401Unauthorized, (await ApiClient.SendAsync(site, "POST", endpoint, draft, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, (await ApiClient.SendAsync(site, "POST", endpoint, draft, users.Author, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", $"{Api}/terms/tag/{id}/assessment", draft, users.Admin, cancellationToken: Ct)).StatusCode);

        var editResponse = await ApiClient.GetAsync(site, edit, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, editResponse.StatusCode);
        var parser = new HtmlParser();
        using var editor = await parser.ParseDocumentAsync(editResponse.Body, Ct);
        var form = Assert.Single(editor.QuerySelectorAll("form.pg-term-edit"));
        Assert.Equal("/admin/_actions/terms", form.GetAttribute("action"));
        var panel = Assert.Single(form.QuerySelectorAll("[data-np-term-panel]"));
        Assert.Single(panel.QuerySelectorAll("[data-np-term-panel-fields] [name='field.seo_title']"));
        Assert.Single(panel.QuerySelectorAll("[data-np-term-panel-fields] [name='field.seo_index']"));
        var token = Assert.Single(form.QuerySelectorAll("[name='__RequestVerificationToken']")).GetAttribute("value")!;

        var preview = await ApiClient.SendAsync(site, "POST", endpoint, draft, users.Admin, cancellationToken: Ct);
        Assert.Equal(StatusCodes.Status200OK, preview.StatusCode);
        var result = ApiClient.Json(preview);
        Assert.Equal("Camping gear - Term Workshop", result.GetProperty("title").GetString());
        Assert.Equal(draft.Description, result.GetProperty("description").GetString());
        Assert.Equal(SiteUrl + "/category/camping-gear", result.GetProperty("url").GetString());
        var assessment = result.GetProperty("assessment");
        Assert.Equal("good", assessment.GetProperty("seoLevel").GetString());
        Assert.Equal("good", assessment.GetProperty("readabilityLevel").GetString());
        Assert.Contains(assessment.GetProperty("seo").EnumerateArray(), static check => check.GetProperty("code").GetString() == "term-description-keyphrase");
        Assert.Empty(assessment.GetProperty("images").EnumerateArray());
        Assert.Equal(category, await site.Terms.GetAsync(category.Id, Ct));

        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["taxonomy"] = "category",
            ["action"] = "save",
            ["id"] = id,
            ["version"] = category.Version.ToString(CultureInfo.InvariantCulture),
            ["returnUrl"] = edit,
            ["name"] = draft.Name,
            ["slug"] = draft.Slug,
            ["description"] = draft.Description,
            ["field.seo_title"] = draft.SeoTitle,
            ["field.seo_description"] = draft.SeoDescription,
            ["field.seo_focus_keyphrase"] = draft.Keyphrase,
            ["__RequestVerificationToken"] = token,
        };
        var save = await site.SendAsync(new TestRequest("/admin/_actions/terms")
        {
            Method = "POST",
            User = users.Admin,
            ContentType = "application/x-www-form-urlencoded",
            Headers = ApiClient.Headers(("Cookie", ApiClient.Cookie(editResponse, "np_csrf"))),
            Body = string.Join('&', fields.Select(static item => Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value))),
        }, Ct);
        Assert.Equal(StatusCodes.Status302Found, save.StatusCode);
        Assert.Equal("/admin/terms/category", save.Headers.Location.ToString());

        var archiveResponse = await site.SendAsync("/category/camping-gear", Ct);
        Assert.Equal(StatusCodes.Status200OK, archiveResponse.StatusCode);
        using var archive = await parser.ParseDocumentAsync(archiveResponse.Body, Ct);
        Assert.Equal(result.GetProperty("title").GetString(), Assert.Single(archive.QuerySelectorAll("head title")).TextContent);
        Assert.Equal(result.GetProperty("description").GetString(), Assert.Single(archive.QuerySelectorAll("head meta[name='description']")).GetAttribute("content"));

        var listResponse = await ApiClient.GetAsync(site, "/admin/terms/category", users.Admin, cancellationToken: Ct);
        using var list = await parser.ParseDocumentAsync(listResponse.Body, Ct);
        Assert.Null(list.QuerySelector("[data-np-term-panel]"));
        var row = Assert.Single(list.QuerySelectorAll("tbody tr"), static row => row.TextContent.Contains("Camping gear", StringComparison.Ordinal));
        var scores = row.QuerySelectorAll(".pg-terms__col-extension");
        Assert.Equal(2, scores.Length);
        Assert.Contains(assessment.GetProperty("seoScore").GetInt32().ToString(CultureInfo.InvariantCulture), scores[0].TextContent, StringComparison.Ordinal);
        Assert.Contains(assessment.GetProperty("readabilityScore").GetInt32().ToString(CultureInfo.InvariantCulture), scores[1].TextContent, StringComparison.Ordinal);

        var bootstrap = ApiClient.Json(await ApiClient.GetAsync(site, Api + "/bootstrap", users.Admin, cancellationToken: Ct));
        var settings = JsonNode.Parse(bootstrap.GetProperty("settings").GetRawText())!;
        settings["taxonomies"]!["category"]!["controls"] = false;
        Assert.Equal(StatusCodes.Status200OK, (await ApiClient.SendAsync(site, "PUT", Api + "/settings", settings, users.Admin, cancellationToken: Ct)).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, (await ApiClient.SendAsync(site, "POST", endpoint, draft, users.Admin, cancellationToken: Ct)).StatusCode);
        var hidden = await ApiClient.GetAsync(site, edit, users.Admin, cancellationToken: Ct);
        Assert.DoesNotContain("data-np-term-panel", hidden.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"field.seo_title\"", hidden.Body, StringComparison.Ordinal);
        Assert.Equal(draft.SeoTitle, (await site.Terms.GetAsync(category.Id, Ct))?.Fields.GetText("seo_title"));
    }
}
