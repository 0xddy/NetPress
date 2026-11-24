using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NetPress.Admin.Services;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Admin.Endpoints;

/// <summary>
/// 术语页（照 WordPress edit-tags.php）的表单动作：左栏的新建 / 编辑与行上的删除都提交到 <c>POST /admin/_actions/terms</c>，
/// 做完写闪存 cookie、302 回列表。字段：<c>taxonomy</c>、<c>action</c>（<c>save</c> / <c>delete:{id}</c> / 批量的 <c>delete</c> + <c>ids</c>）、
/// <c>id</c>、<c>version</c>、<c>name</c>、<c>slug</c>、<c>parentId</c>、<c>description</c>、<c>field.{名}</c>、<c>returnUrl</c>、防伪令牌。
/// 保存没通过时把原因拼进回跳地址的 <c>error</c>（多条用 <c>|</c> 分隔），页面用 <c>NpErrorSummary</c> 列出来。默认术语不能删（批量删除里跳过它）。
/// 另有编辑页「分类目录」框的快速添加（照 WordPress 的 add-category Ajax）：<c>POST /admin/_actions/terms/quick-add</c>，返回 JSON。
/// </summary>
public static class TermActionEndpoints
{
    /// <summary>术语动作的地址。</summary>
    public const string TermPath = "/admin/_actions/terms";

    /// <summary>编辑页快速添加分类的地址。</summary>
    public const string QuickAddPath = "/admin/_actions/terms/quick-add";

    /// <summary>映射。</summary>
    /// <param name="endpoints">Shell 的端点。</param>
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        endpoints.MapPost(TermPath, TermsAsync).DisableAntiforgery().ExcludeFromDescription();
        endpoints.MapPost(QuickAddPath, QuickAddAsync).DisableAntiforgery().ExcludeFromDescription();
    }

    private static async Task TermsAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ITaxonomyRegistry taxonomies,
        ITermStore terms,
        ICapabilityChecker checker,
        IAdminFieldEditorRegistry editors,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (await AdminFormGuard.ReadFormAsync(
                http,
                antiforgery,
                "/admin",
                cancellationToken,
                translator: translator,
                resolveDefaultReturnUrl: form => taxonomies.Find(form["taxonomy"].ToString()) is { ShowInAdmin: true } matched ? AdminPaths.Terms(matched.Name) : "/admin") is not { } submission)
        {
            return;
        }

        var (form, returnUrl, _) = submission;
        var name = form["taxonomy"].ToString();
        var taxonomy = taxonomies.Find(name) is { ShowInAdmin: true } matched ? matched : null;

        if (taxonomy is null)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!await checker.HasAsync(http.User, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken))
        {
            AdminFlash.Error(http.Response, translator["TermAction.YouDoNotHavePermissionToManageTheseTerms"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        var item = http.RequestServices.GetRequiredService<AdminContext>().Localize(taxonomy.PluginId, TermListService.Item(taxonomy));
        var action = form["action"].ToString();
        if (action == "delete")
        {
            // 列表底下的批量删除（同 WordPress edit-tags.php 的「批量操作 → 删除」）：勾选的 ids
            await DeleteManyAsync(http, taxonomy, terms, form["ids"], item, translator, cancellationToken);
            http.Response.Redirect(Done(returnUrl));
            return;
        }

        if (action.StartsWith("delete:", StringComparison.Ordinal))
        {
            await DeleteAsync(http, taxonomy, terms, action["delete:".Length..], item, translator, cancellationToken);
            http.Response.Redirect(Done(returnUrl));
            return;
        }

        if (action != "save")
        {
            AdminFlash.Error(http.Response, translator["AccountAction.UnrecognizedAction"].Value);
            http.Response.Redirect(returnUrl);
            return;
        }

        http.Response.Redirect(await SaveAsync(http, taxonomy, terms, editors, form, returnUrl, item, translator, cancellationToken));
    }

    private static async Task DeleteAsync(HttpContext http, TaxonomyDefinition taxonomy, ITermStore terms, string raw, string item, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            return;
        }

        try
        {
            if (await terms.GetAsync(id, cancellationToken) is { } existing && existing.Taxonomy == taxonomy.Name && await terms.DeleteAsync(id, cancellationToken))
            {
                AdminFlash.Success(http.Response, translator["TermAction.Deleted", item].Value);
            }
            else
            {
                AdminFlash.Error(http.Response, translator["MenuAction.ThisItemNoLongerExists"].Value);
            }
        }
        catch (ContentException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
        }
    }

    private static async Task DeleteManyAsync(HttpContext http, TaxonomyDefinition taxonomy, ITermStore terms, Microsoft.Extensions.Primitives.StringValues raw, string item, IStringLocalizer translator, CancellationToken cancellationToken)
    {
        var candidates = raw
            .Select(static v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(static id => id > 0)
            .Distinct()
            .ToList();

        // 默认术语在列表里没有勾选框；手拼的请求里带上了也跳过（同 WordPress：删默认分类什么都不做）
        if (taxonomy.DefaultTerm is not null && await terms.DefaultAsync(taxonomy.Name, cancellationToken) is { } fallback)
        {
            candidates.Remove(fallback.Id);
        }

        var ids = new List<long>(candidates.Count);
        foreach (var candidateId in candidates)
        {
            if (await terms.GetAsync(candidateId, cancellationToken) is { } existing && existing.Taxonomy == taxonomy.Name)
            {
                ids.Add(candidateId);
            }
        }

        if (ids.Count == 0)
        {
            AdminFlash.Error(http.Response, translator["AccountAction.NoItemsSelected"].Value);
            return;
        }

        try
        {
            foreach (var id in ids)
            {
                await terms.DeleteAsync(id, cancellationToken);
            }
        }
        catch (ContentException exception)
        {
            AdminFlash.Error(http.Response, exception.Message);
            return;
        }

        AdminFlash.Success(http.Response, translator["TermAction.HasBeenDeleted", item].Value);
    }

    private static async Task<string> SaveAsync(
        HttpContext http,
        TaxonomyDefinition taxonomy,
        ITermStore terms,
        IAdminFieldEditorRegistry editors,
        IFormCollection form,
        string returnUrl,
        string item,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var termName = form["name"].ToString().Trim();
        if (termName.Length == 0)
        {
            errors.Add(translator["TermAction.TheNameCannotBeEmpty"].Value);
        }

        // 自定义字段经编辑器注册表读（与内容编辑页、设置页同一套）
        var visible = await http.RequestServices.GetRequiredService<IHooks>()
            .ApplyAsync(TermHooks.AdminFields, taxonomy.Fields, taxonomy, cancellationToken);
        var read = AdminFieldForm.Read(visible, form, http.RequestServices, editors, pluginId: taxonomy.PluginId);
        errors.AddRange(read.Errors.Values);
        if (errors.Count > 0)
        {
            return Failed(returnUrl, errors);
        }

        var id = long.TryParse(form["id"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : (long?)null;
        var fields = new Dictionary<string, JsonElement>(read.Values, StringComparer.Ordinal);
        if (id is { } termId)
        {
            if (await terms.GetAsync(termId, cancellationToken) is not { } before || before.Taxonomy != taxonomy.Name)
            {
                return Failed(returnUrl, [translator["MenuAction.ThisItemNoLongerExists"].Value]);
            }

            var editable = visible.Select(static field => field.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var field in taxonomy.Fields.Where(field => !editable.Contains(field.Name)))
            {
                if (before.Fields.TryGetValue(field.Name, out var value))
                {
                    fields.TryAdd(field.Name, value);
                }
            }
        }
        var draft = new TermDraft(taxonomy.Name)
        {
            Id = id,
            Version = int.TryParse(form["version"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) ? version : 0,
            Name = termName,
            Slug = form["slug"].ToString().Trim() is { Length: > 0 } slug ? slug : null,
            Description = form["description"].ToString().Trim() is { Length: > 0 } description ? description : null,
            ParentId = taxonomy.Hierarchical && long.TryParse(form["parentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parent) && parent > 0 ? parent : null,
            Fields = fields,
        };

        try
        {
            var result = await terms.SaveAsync(draft, cancellationToken);
            if (result.Vetoed)
            {
                return Failed(returnUrl, result.Messages.Count > 0 ? result.Messages : [translator["TermAction.WasNotAdded", item].Value]);
            }

            AdminFlash.Success(http.Response, id is null ? translator["TermAction.Added", item].Value : translator["Notices.ItemUpdated", item].Value);
            return Done(returnUrl);
        }
        catch (ContentConflictException)
        {
            return Failed(returnUrl, [translator["TermAction.ThisItemWasJustChangedBySomeoneElseReopenIt"].Value]);
        }
        catch (ContentException exception)
        {
            return Failed(returnUrl, [exception.Message]);
        }
    }

    /// <summary>保存没通过：回原地址并把原因带上，左栏还停在刚填的那条。</summary>
    private static string Failed(string returnUrl, IReadOnlyList<string> errors) =>
        ListQuery.Parse(returnUrl).With("error", TermListService.Pack(errors), resetPage: false);

    /// <summary>做完了：回列表，去掉编辑态与上一次的错误（页码保留）。</summary>
    private static string Done(string returnUrl)
    {
        var cleared = ListQuery.Parse(returnUrl).With("edit", null, resetPage: false);
        return ListQuery.Parse(cleared).With("error", null, resetPage: false);
    }

    /// <summary>
    /// 编辑页「分类目录」框的快速添加（照 WordPress wp_ajax_add_category / _wp_ajax_add_hierarchical_term）：
    /// 字段 <c>taxonomy</c>、<c>name</c>（逗号分隔可一次加几个）、<c>parentId</c>、防伪令牌；要有这个分类法的管理能力（WordPress 的 edit_terms）。
    /// 同一父级下已有同名的不建。返回要插进勾选列表的子树（没有父级：新术语自己；有父级：它最上层祖先的整棵子树）与刷新后的父级下拉。
    /// </summary>
    private static async Task QuickAddAsync(
        HttpContext http,
        IAntiforgery antiforgery,
        ITaxonomyRegistry taxonomies,
        ITermStore terms,
        ICapabilityChecker checker,
        IStringLocalizer translator,
        CancellationToken cancellationToken)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            await WriteAsync(http, StatusCodes.Status401Unauthorized, TermQuickAddResponse.Failure(translator["TermAction.PleaseLogInFirst"].Value), cancellationToken);
            return;
        }

        var form = await http.Request.ReadFormAsync(cancellationToken);
        try
        {
            await antiforgery.ValidateRequestAsync(http);
        }
        catch (AntiforgeryValidationException)
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, TermQuickAddResponse.Failure(translator["AccountAction.TheFormHasExpiredPleaseRefreshThePage"].Value), cancellationToken);
            return;
        }

        if (taxonomies.Find(form["taxonomy"].ToString()) is not { Hierarchical: true, ShowInAdmin: true } taxonomy)
        {
            await WriteAsync(http, StatusCodes.Status404NotFound, TermQuickAddResponse.Failure(translator["TermAction.NoSuchTaxonomy"].Value), cancellationToken);
            return;
        }

        var item = http.RequestServices.GetRequiredService<AdminContext>().Localize(taxonomy.PluginId, TermListService.Item(taxonomy));
        if (!await checker.HasAsync(http.User, Capabilities.Terms(taxonomy.Name, Capabilities.Manage), cancellationToken))
        {
            await WriteAsync(http, StatusCodes.Status403Forbidden, TermQuickAddResponse.Failure(translator["TermAction.YouDoNotHavePermissionToAdd", item].Value), cancellationToken);
            return;
        }

        var all = (await terms.QueryAsync(new TermQuery { Taxonomy = taxonomy.Name, PageSize = TermQuery.MaxPageSize, Order = TermOrder.Name }, cancellationToken)).Items.ToList();
        long? parentId = long.TryParse(form["parentId"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedParent) && parsedParent > 0 ? parsedParent : null;
        if (parentId is { } requested && all.All(t => t.Id != requested))
        {
            await WriteAsync(http, StatusCodes.Status400BadRequest, TermQuickAddResponse.Failure(translator["TermAction.ParentDoesNotExist", item].Value), cancellationToken);
            return;
        }

        // 半角与全角逗号都认（全角的写成码位 \uFF0C）：这是拆分用户填的名字，不是界面文案
        var names = form["name"].ToString()
            .Split([',', '\uFF0C'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var added = new List<long>();
        string? error = null;
        foreach (var name in names)
        {
            // 同 WordPress wp_insert_term：同一父级下已有同名的不建
            if (all.Any(t => t.ParentId == parentId && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                error ??= translator["TermAction.AnItemWithTheSameNameAlreadyExistsUnderThis"].Value;
                continue;
            }

            try
            {
                var saved = await terms.SaveAsync(new TermDraft(taxonomy.Name) { Name = name, ParentId = parentId }, cancellationToken);
                if (saved.Term is { } term)
                {
                    added.Add(term.Id);
                    all.Add(term);
                }
                else
                {
                    error ??= saved.Messages.Count > 0 ? saved.Messages[0] : translator["TermAction.WasNotAdded", item].Value;
                }
            }
            catch (ContentException exception)
            {
                error ??= exception.Message;
            }
        }

        // 要插进列表的子树：有父级时是最上层祖先的整棵（WordPress 把它整棵换掉并挪到最上面），没有父级时每个新术语一棵
        var byId = all.ToDictionary(static t => t.Id);
        var trees = new List<TermQuickAddTree>();
        if (added.Count > 0)
        {
            if (parentId is { } parent)
            {
                var root = byId[parent];
                var guard = 0;
                while (root.ParentId is { } up && byId.TryGetValue(up, out var next) && guard++ < 1000)
                {
                    root = next;
                }

                trees.Add(Subtree(root, all));
            }
            else
            {
                trees.AddRange(added.Select(id => Subtree(byId[id], all)));
            }
        }

        var parents = TermListService.DropdownOptions(all).Select(static o => new TermQuickAddOption(long.Parse(o.Value, CultureInfo.InvariantCulture), o.Label, o.Depth)).ToList();
        await WriteAsync(http, StatusCodes.Status200OK, new TermQuickAddResponse(trees, added, parents, error), cancellationToken);
    }

    /// <summary>一棵子树：根与它的全部后代（按层级、同级按名称），带父级 ID 让脚本拼成嵌套列表。</summary>
    private static TermQuickAddTree Subtree(Term root, IReadOnlyList<Term> all)
    {
        var members = new HashSet<long> { root.Id };
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var term in all)
            {
                if (term.ParentId is { } parent && members.Contains(parent) && members.Add(term.Id))
                {
                    changed = true;
                }
            }
        }

        var ordered = TermListService.Arrange([.. all.Where(t => members.Contains(t.Id))], hierarchical: true);
        return new TermQuickAddTree(root.Id, [.. ordered.Select(static x => new TermQuickAddItem(x.Term.Id, x.Term.Name, x.Depth == 0 ? null : x.Term.ParentId))]);
    }

    private static Task WriteAsync(HttpContext http, int status, TermQuickAddResponse body, CancellationToken cancellationToken)
    {
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        return http.Response.WriteAsJsonAsync(body, TermQuickAddJsonContext.Default.TermQuickAddResponse, cancellationToken: cancellationToken);
    }
}

/// <summary>快速添加的响应。</summary>
/// <param name="Trees">要插进勾选列表的子树（每棵先删掉列表里同 ID 的旧项再放到最上面）。</param>
/// <param name="Added">新建的术语 ID（勾上并高亮）。</param>
/// <param name="Parents">刷新后的父级下拉（「— 父级分类 —」那一项由脚本保留）。</param>
/// <param name="Error">没建成的原因（同名、被否决）；全建成为 <see langword="null"/>。</param>
public sealed record TermQuickAddResponse(IReadOnlyList<TermQuickAddTree> Trees, IReadOnlyList<long> Added, IReadOnlyList<TermQuickAddOption> Parents, string? Error)
{
    /// <summary>整个请求不成（没登录、令牌过期、没权限）。</summary>
    /// <param name="error">原因。</param>
    /// <returns>响应。</returns>
    public static TermQuickAddResponse Failure(string error) => new([], [], [], error);
}

/// <summary>一棵子树。</summary>
/// <param name="RootId">根术语 ID。</param>
/// <param name="Terms">根与后代，按层级排（父在子前）。</param>
public sealed record TermQuickAddTree(long RootId, IReadOnlyList<TermQuickAddItem> Terms);

/// <summary>子树里的一个术语。</summary>
/// <param name="Id">术语 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="ParentId">在这棵子树里的父术语；根为 <see langword="null"/>。</param>
public sealed record TermQuickAddItem(long Id, string Name, long? ParentId);

/// <summary>父级下拉的一项。</summary>
/// <param name="Id">术语 ID。</param>
/// <param name="Label">显示文字（每深一层前面三个不换行空格）。</param>
/// <param name="Depth">深度。</param>
public sealed record TermQuickAddOption(long Id, string Label, int Depth);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TermQuickAddResponse))]
internal sealed partial class TermQuickAddJsonContext : JsonSerializerContext;
