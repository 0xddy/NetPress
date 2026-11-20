using Microsoft.Playwright;

namespace NetPress.E2E.Tests;

/// <summary>为需要经典整页的用例启用内置模块，结束后将其停用。</summary>
internal sealed class ClassicEditorScope(IPage settingsPage) : IAsyncDisposable
{
    private const string Id = "netpress.classic-editor";
    private const string BuiltInPluginsPath = "/admin/plugins?filter=builtin";
    private const string PluginRow = "tbody tr[data-plugin='" + Id + "']";

    public static async Task<ClassicEditorScope> OpenAsync(IBrowserContext context, bool defaultToClassic, bool allowSwitching)
    {
        var page = await context.NewPageAsync();
        var scope = new ClassicEditorScope(page);
        try
        {
            await page.GotoAsync(BuiltInPluginsPath);
            var row = page.Locator(PluginRow).First;
            await Assertions.Expect(row).ToContainTextAsync("内置");
            await row.Locator($"button[value='enable:{Id}']").ClickAsync();
            await Assertions.Expect(row.Locator($"button[value='disable:{Id}']")).ToBeVisibleAsync();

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
            await settingsPage.GotoAsync(BuiltInPluginsPath);
            var row = settingsPage.Locator(PluginRow).First;
            if (await row.CountAsync() == 0)
                return;

            var disable = row.Locator($"button[value='disable:{Id}']");
            if (await disable.CountAsync() > 0)
            {
                await disable.ClickAsync();
                await Assertions.Expect(row.Locator($"button[value='enable:{Id}']")).ToBeVisibleAsync();
            }
        }
        finally
        {
            await settingsPage.CloseAsync();
        }
    }
}
