using System.IO.Compression;
using System.Text.Json;
using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>为需要经典整页的用例安装插件，结束后从共用测试站点移除。</summary>
internal sealed class ClassicEditorScope(IPage settingsPage) : IAsyncDisposable
{
    private const string Id = "netpress.classic-editor";
    private const string PluginRow = "tbody tr[data-plugin='" + Id + "']";

    public static async Task<ClassicEditorScope> OpenAsync(IBrowserContext context, bool defaultToClassic, bool allowSwitching)
    {
        var page = await context.NewPageAsync();
        var scope = new ClassicEditorScope(page);
        try
        {
            await page.GotoAsync("/admin/plugins/add?tab=upload");
            var form = page.Locator("#np-install-upload");
            await form.Locator("input[type=file]").SetInputFilesAsync(BuildPackage());
            await form.Locator("input[name=enable]").CheckAsync();
            await form.Locator("input[name=audit]").UncheckAsync();
            await form.Locator("button[type=submit]").ClickAsync();
            await Assertions.Expect(page.Locator("#np-install-done")).ToContainTextAsync("已生效");

            await page.GotoAsync("/admin/settings/writing");
            var defaultValue = defaultToClassic ? "classic" : "block";
            var switchValue = allowSwitching ? "true" : "false";
            var editor = page.Locator($"input[name=editor-default][value={defaultValue}]");
            var switching = page.Locator($"input[name=editor-switch][value={switchValue}]");
            if (!await editor.IsCheckedAsync() || !await switching.IsCheckedAsync())
            {
                await editor.CheckAsync();
                await switching.CheckAsync();
                await page.Locator("form.pg-writing button[type=submit]").ClickAsync();
                await Assertions.Expect(page.Locator("#np-flash")).ToContainTextAsync("已保存");
            }

            await Assertions.Expect(editor).ToBeCheckedAsync();
            await Assertions.Expect(switching).ToBeCheckedAsync();
            return scope;
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await settingsPage.GotoAsync("/admin/plugins");
            var row = settingsPage.Locator(PluginRow).First;
            if (await row.CountAsync() == 0)
                return;

            var disable = row.Locator($"button[value='disable:{Id}']");
            if (await disable.CountAsync() > 0)
            {
                await disable.ClickAsync();
                await Assertions.Expect(row.Locator($"button[value='enable:{Id}']")).ToBeVisibleAsync();
            }

            await settingsPage.GotoAsync($"/admin/plugins?uninstall={Id}");
            var dialog = settingsPage.Locator("#np-plugin-uninstall");
            await dialog.Locator("input[name=deleteData]").CheckAsync();
            await dialog.Locator("input[name=confirm]").CheckAsync();
            await dialog.Locator("button[type=submit]").ClickAsync();
            await Assertions.Expect(settingsPage.Locator(PluginRow)).ToHaveCountAsync(0);
        }
        finally
        {
            await settingsPage.CloseAsync();
        }
    }

    private static FilePayload BuildPackage()
    {
        var bin = RepoPaths.Bin("NetPress.Modules.ClassicEditor");
        var manifest = Path.Combine(bin, "plugin.json");
        using var metadata = JsonDocument.Parse(File.ReadAllText(manifest));
        var version = metadata.RootElement.GetProperty("version").GetString();
        var assembly = metadata.RootElement.GetProperty("assembly").GetString()!;
        var nuspec = $"""
            <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
              <metadata>
                <id>{Id}</id>
                <version>{version}</version>
                <description>经典编辑器端到端测试插件</description>
                <authors>NetPress</authors>
              </metadata>
            </package>
            """;
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntryFromFile(manifest, "plugin.json");
            zip.CreateEntryFromFile(Path.Combine(bin, assembly), $"lib/net10.0/{assembly}");
            using var writer = new StreamWriter(zip.CreateEntry(Id + ".nuspec").Open());
            writer.Write(nuspec);
        }

        return new FilePayload { Name = $"{Id}.{version}.nupkg", MimeType = "application/octet-stream", Buffer = buffer.ToArray() };
    }
}
