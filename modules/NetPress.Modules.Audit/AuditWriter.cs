using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using NetPress.Audit;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Documents;
using NetPress.Hooks;
using NetPress.Media;
using NetPress.Settings;
using NetPress.Shells;
using NetPress.Users;

namespace NetPress.Modules.Audit;

/// <summary>一次作用域里已经记过「新建」的内容 ID：<c>Saved</c> → <c>StatusChanged</c> → <c>Published</c> 依次触发，后两个据此不再重复记一行。</summary>
internal sealed class AuditTrail
{
    private readonly HashSet<long> _created = [];

    public void MarkCreated(long contentId) => _created.Add(contentId);

    public bool WasCreated(long contentId) => _created.Contains(contentId);
}

/// <summary>把各子系统的 Action 钩子翻成审计记录。写入失败只记日志：钩子处理器抛异常会算进插件熔断。</summary>
internal static class AuditWriter
{
    public static ValueTask ContentSavedAsync(ContentSaved e, HookContext context)
    {
        if (e.Content.Type == MediaContentType.Name)
        {
            // 媒体由 Media.Uploaded / Media.Deleted 记，免得上传一次记两行
            return ValueTask.CompletedTask;
        }

        var translator = Translator(context);
        var content = e.Content;
        var before = e.Before;
        var changes = new JsonObject();
        Change(changes, "title", before?.Title, content.Title);
        Change(changes, "slug", before?.Slug, content.Slug);
        Change(changes, "excerpt", before?.Excerpt, content.Excerpt);
        Change(changes, "template", before?.Template, content.Template);
        Change(changes, "locale", before?.Locale, content.Locale);
        Change(changes, "authorId", Text(before?.AuthorId), Text(content.AuthorId));
        Change(changes, "parentId", Text(before?.ParentId), Text(content.ParentId));
        Change(changes, "featuredMediaId", Text(before?.FeaturedMediaId), Text(content.FeaturedMediaId));
        Change(changes, "featuredImageUrl", before?.FeaturedImageUrl, content.FeaturedImageUrl);
        Change(changes, "featuredImageAlt", before?.FeaturedImageAlt, content.FeaturedImageAlt);
        Change(changes, "sortOrder", before is null ? null : Text(before.SortOrder), Text(content.SortOrder));
        if (before is null || before.Body.Blocks.Count != content.Body.Blocks.Count || !BodyHash(before.Body).SequenceEqual(BodyHash(content.Body)))
        {
            changes["body"] = Pair(before is null ? null : Text(before.Body.Blocks.Count), Text(content.Body.Blocks.Count));
        }
        foreach (var taxonomy in content.Terms.Keys.Union(before?.Terms.Keys ?? [], StringComparer.Ordinal))
        {
            Change(changes, "terms." + taxonomy, Ids(before?.Terms, taxonomy), Ids(content.Terms, taxonomy));
        }

        string? redacted = null;
        List<string?>? fieldPath = null;
        foreach (var field in content.Fields.Keys.Union(before?.Fields.Keys ?? [], StringComparer.Ordinal))
        {
            var beforeElement = RawElement(before?.Fields, field);
            var afterElement = RawElement(content.Fields, field);
            var beforeRaw = RawText(beforeElement);
            var afterRaw = RawText(afterElement);
            if (string.Equals(beforeRaw, afterRaw, StringComparison.Ordinal))
            {
                continue;
            }

            if (AuditSettingRedactionPolicy.IsBuiltInSecret(field))
            {
                redacted ??= translator["AuditWriter.Redacted"].Value;
                changes["fields." + field] = Pair(redacted, translator["Audit.ChangedAnnotation"].Value);
            }
            else if (beforeElement is { ValueKind: JsonValueKind.Object or JsonValueKind.Array }
                || afterElement is { ValueKind: JsonValueKind.Object or JsonValueKind.Array })
            {
                redacted ??= translator["AuditWriter.Redacted"].Value;
                fieldPath ??= new List<string?>(4);
                changes["fields." + field] = Pair(
                    RedactJson(beforeElement, redacted, null, fieldPath),
                    RedactJson(afterElement, redacted, null, fieldPath));
            }
            else
            {
                changes["fields." + field] = Pair(beforeRaw, afterRaw);
            }
        }

        var statusChanged = before is not null && before.Status != content.Status;
        if (e.IsNew)
        {
            Trail(context)?.MarkCreated(content.Id);
            return WriteAsync(context, new AuditEntryDraft
            {
                Action = AuditActions.Create,
                ObjectType = AuditObjectTypes.Content(content.Type),
                ObjectId = Text(content.Id),
                ObjectTitle = Title(content.Title),
                Summary = translator["AuditWriter.Status", StatusLabel(content.Status, translator)].Value,
                Details = Json(changes),
            });
        }

        if (statusChanged && changes.Count == 0)
        {
            // 只改了状态：由 StatusChanged / Published 记一行，这里不重复
            return ValueTask.CompletedTask;
        }

        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Update,
            ObjectType = AuditObjectTypes.Content(content.Type),
            ObjectId = Text(content.Id),
            ObjectTitle = Title(content.Title),
            Summary = changes.Count == 0 ? translator["Common.Save"].Value : translator["AuditWriter.Changed", Labels(changes, translator)].Value,
            Details = Json(changes),
        });
    }

    public static ValueTask ContentStatusAsync(ContentStatusChanged e, HookContext context)
    {
        // 新建（From 为空）由 Saved 记；变成已发布由 Published 记
        if (e.From is null || e.To == ContentStatus.Published || e.Content.Type == MediaContentType.Name)
        {
            return ValueTask.CompletedTask;
        }

        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Status,
            ObjectType = AuditObjectTypes.Content(e.Content.Type),
            ObjectId = Text(e.Content.Id),
            ObjectTitle = Title(e.Content.Title),
            Summary = translator["Audit.StatusTransition", StatusLabel(e.From, translator), StatusLabel(e.To, translator)].Value,
            Details = Json(new JsonObject { ["status"] = Pair(e.From, e.To) }),
        });
    }

    public static ValueTask ContentPublishedAsync(ContentPublished e, HookContext context)
    {
        if (e.Content.Type == MediaContentType.Name || Trail(context)?.WasCreated(e.Content.Id) == true)
        {
            return ValueTask.CompletedTask;
        }

        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Publish,
            ObjectType = AuditObjectTypes.Content(e.Content.Type),
            ObjectId = Text(e.Content.Id),
            ObjectTitle = Title(e.Content.Title),
            Summary = translator["PublishPanel.Published"].Value,
            Details = Json(new JsonObject { ["publishedAt"] = JsonValue.Create(e.Content.PublishedAt?.ToString("O", CultureInfo.InvariantCulture)) }),
        });
    }

    public static ValueTask ContentDeletedAsync(ContentRef e, HookContext context)
    {
        if (e.Type == MediaContentType.Name)
        {
            return ValueTask.CompletedTask;
        }

        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Delete,
            ObjectType = AuditObjectTypes.Content(e.Type),
            ObjectId = Text(e.Id),
            Summary = translator["AuditWriter.PermanentlyDeleted"].Value,
        });
    }

    public static ValueTask ContentRestoredAsync(ContentRestored e, HookContext context)
    {
        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Restore,
            ObjectType = AuditObjectTypes.Content(e.Content.Type),
            ObjectId = Text(e.Content.Id),
            ObjectTitle = Title(e.Content.Title),
            Summary = translator["AuditWriter.RestoredFromRevision", e.Revision.Id.ToString(CultureInfo.InvariantCulture)].Value,
            Details = Json(new JsonObject
            {
                ["revisionId"] = JsonValue.Create(e.Revision.Id),
                ["revisionCreatedAt"] = JsonValue.Create(e.Revision.CreatedAt.ToString("O", CultureInfo.InvariantCulture)),
            }),
        });
    }

    public static ValueTask TermSavedAsync(TermSaved e, HookContext context)
    {
        var translator = Translator(context);
        var changes = new JsonObject();
        Change(changes, "name", e.Before?.Name, e.Term.Name);
        Change(changes, "slug", e.Before?.Slug, e.Term.Slug);
        Change(changes, "description", e.Before?.Description, e.Term.Description);
        Change(changes, "parentId", Text(e.Before?.ParentId), Text(e.Term.ParentId));
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = e.IsNew ? AuditActions.Create : AuditActions.Update,
            ObjectType = AuditObjectTypes.Term(e.Term.Taxonomy),
            ObjectId = Text(e.Term.Id),
            ObjectTitle = e.Term.Name,
            Summary = e.IsNew ? translator["AuditWriter.CreatedTerm", e.Term.Slug].Value : changes.Count == 0 ? translator["Common.Save"].Value : translator["AuditWriter.Changed", Labels(changes, translator)].Value,
            Details = Json(changes),
        });
    }

    public static ValueTask TermDeletedAsync(TermRef e, HookContext context)
    {
        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Delete,
            ObjectType = AuditObjectTypes.Term(e.Taxonomy),
            ObjectId = Text(e.Id),
            Summary = translator["RevisionsApp.Deleted"].Value,
        });
    }

    public static ValueTask UserSavedAsync(UserSaved e, HookContext context)
    {
        var translator = Translator(context);
        var changes = new JsonObject();
        Change(changes, "userName", e.Before?.UserName, e.User.UserName);
        Change(changes, "email", e.Before?.Email, e.User.Email);
        Change(changes, "displayName", e.Before?.DisplayName, e.User.DisplayName);
        Change(changes, "slug", e.Before?.Slug, e.User.Slug);
        Change(changes, "bio", e.Before?.Bio, e.User.Bio);
        Change(changes, "avatarMediaId", Text(e.Before?.AvatarMediaId), Text(e.User.AvatarMediaId));
        Change(changes, "isLockedOut", e.Before is null ? null : Text(e.Before.IsLockedOut), Text(e.User.IsLockedOut));
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = e.IsNew ? AuditActions.Create : AuditActions.Update,
            ObjectType = AuditObjectTypes.User,
            ObjectId = Text(e.User.Id),
            ObjectTitle = translator["Supports.Label", e.User.DisplayName, e.User.UserName].Value,
            Summary = e.IsNew
                ? translator["AuditWriter.Role", e.User.Roles.Count == 0 ? translator["ColorControl.None"].Value : Join(e.User.Roles)].Value
                : changes.Count == 0 ? translator["Common.Save"].Value : translator["AuditWriter.Changed", Labels(changes, translator)].Value,
            Details = Json(changes),
        });
    }

    public static ValueTask UserRolesAsync(UserRolesChanged e, HookContext context)
    {
        var translator = Translator(context);
        var added = e.User.Roles.Except(e.Before, StringComparer.Ordinal).ToList();
        var removed = e.Before.Except(e.User.Roles, StringComparer.Ordinal).ToList();
        var parts = new List<string>(2);
        if (added.Count > 0)
        {
            parts.Add(translator["AuditWriter.Increase", Join(added)].Value);
        }

        if (removed.Count > 0)
        {
            parts.Add(translator["AuditWriter.To", Join(removed)].Value);
        }

        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Roles,
            ObjectType = AuditObjectTypes.User,
            ObjectId = Text(e.User.Id),
            ObjectTitle = translator["Supports.Label", e.User.DisplayName, e.User.UserName].Value,
            Summary = parts.Count == 0 ? translator["AuditWriter.RoleUnchanged"].Value : translator["AuditWriter.Role", JoinComma(parts)].Value,
            Details = Json(new JsonObject
            {
                ["before"] = new JsonArray([.. e.Before.Select(static r => (JsonNode?)JsonValue.Create(r))]),
                ["after"] = new JsonArray([.. e.User.Roles.Select(static r => (JsonNode?)JsonValue.Create(r))]),
            }),
        });
    }

    public static ValueTask UserDeletedAsync(UserDeleted e, HookContext context)
    {
        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Delete,
            ObjectType = AuditObjectTypes.User,
            ObjectId = Text(e.User.Id),
            ObjectTitle = translator["Supports.Label", e.User.DisplayName, e.User.UserName].Value,
            Summary = e.ReassignedTo is { } to ? translator["AuditWriter.ContentReassignedToUser", to.ToString(CultureInfo.InvariantCulture)].Value : translator["AuditWriter.ContentDeletedAsWell"].Value,
        });
    }

    public static ValueTask SignedInAsync(UserSignedIn e, HookContext context)
    {
        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Login,
            ObjectType = AuditObjectTypes.User,
            ObjectId = Text(e.UserId),
            ObjectTitle = e.UserName,
            Summary = translator["AuditWriter.Login", MethodLabel(e.Method, translator)].Value,
            Details = Json(new JsonObject { ["method"] = JsonValue.Create(e.Method) }),
            // 登录那一刻票据刚签发，当前请求的身份还是匿名，所以动作人直接取钩子参数
            UserId = e.UserId,
            UserName = e.UserName,
            Ip = e.Ip,
        });
    }

    public static ValueTask MediaUploadedAsync(MediaUploaded e, HookContext context) =>
        WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Create,
            ObjectType = AuditObjectTypes.Media,
            ObjectId = Text(e.Item.Id),
            ObjectTitle = e.Item.FileName,
            Summary = $"{e.Item.MimeType} · {Size(e.Item.Size)}",
            Details = Json(new JsonObject
            {
                ["fileName"] = JsonValue.Create(e.Item.FileName),
                ["mimeType"] = JsonValue.Create(e.Item.MimeType),
                ["size"] = JsonValue.Create(e.Item.Size),
            }),
        });

    public static ValueTask MediaDeletedAsync(MediaItem e, HookContext context) =>
        WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Delete,
            ObjectType = AuditObjectTypes.Media,
            ObjectId = Text(e.Id),
            ObjectTitle = e.FileName,
            Summary = $"{e.MimeType} · {Size(e.Size)}",
        });

    public static ValueTask CommentSavedAsync(CommentSaved e, HookContext context)
    {
        var translator = Translator(context);
        var changes = new JsonObject();
        Change(changes, "body", Truncate(e.Before?.Body, 500), Truncate(e.Comment.Body, 500));
        Change(changes, "authorName", e.Before?.AuthorName, e.Comment.AuthorName);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = e.IsNew ? AuditActions.Create : AuditActions.Update,
            ObjectType = AuditObjectTypes.Comment,
            ObjectId = Text(e.Comment.Id),
            ObjectTitle = e.Comment.AuthorName,
            Summary = e.IsNew
                ? translator["AuditWriter.NewCommentOnContent", e.Comment.ContentId.ToString(CultureInfo.InvariantCulture)].Value
                : changes.Count == 0 ? translator["Common.Save"].Value : translator["AuditWriter.Changed", Labels(changes, translator)].Value,
            Details = Json(changes),
        });
    }

    public static ValueTask CommentStatusAsync(CommentStatusChanged e, HookContext context)
    {
        if (e.From is null)
        {
            return ValueTask.CompletedTask;
        }

        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Status,
            ObjectType = AuditObjectTypes.Comment,
            ObjectId = Text(e.Comment.Id),
            ObjectTitle = e.Comment.AuthorName,
            Summary = translator["Audit.StatusTransition", e.From, e.To].Value,
            Details = Json(new JsonObject { ["status"] = Pair(e.From, e.To) }),
        });
    }

    public static ValueTask CommentDeletedAsync(CommentRef e, HookContext context)
    {
        var translator = Translator(context);
        return WriteAsync(context, new AuditEntryDraft
        {
            Action = AuditActions.Delete,
            ObjectType = AuditObjectTypes.Comment,
            ObjectId = Text(e.Id),
            Summary = translator["AuditWriter.PermanentlyDeleted"].Value,
        });
    }

    public static ValueTask SettingsChangedAsync(SettingChanged e, HookContext context)
    {
        var translator = Translator(context);
        var metadataSummary = e.After is null ? translator["RevisionsApp.Deleted"].Value : translator["Common.Save"].Value;
        try
        {
            var policy = context.Services.GetService<AuditSettingRedactionPolicy>() ?? AuditSettingRedactionPolicy.Default;
            if (policy.IsWholeSettingSensitive(e.Key))
            {
                return WriteAsync(context, new AuditEntryDraft
                {
                    Action = AuditActions.Settings,
                    ObjectType = AuditObjectTypes.Settings,
                    ObjectId = e.Key,
                    ObjectTitle = e.Key,
                    Summary = metadataSummary,
                    Details = null,
                });
            }

            var changes = new JsonObject();
            var redacted = translator["AuditWriter.Redacted"].Value;
            var rule = policy.RuleFor(e.Key);
            var path = new List<string?>(4);
            foreach (var name in Names(e.Before).Union(Names(e.After), StringComparer.Ordinal).OrderBy(static n => n, StringComparer.Ordinal))
            {
                var beforeElement = PropertyElement(e.Before, name);
                var afterElement = PropertyElement(e.After, name);
                var beforeRaw = RawText(beforeElement);
                var afterRaw = RawText(afterElement);
                if (beforeRaw == afterRaw)
                {
                    continue;
                }

                path.Add(name);
                try
                {
                    changes[name] = IsSensitive(name, path, rule)
                        ? Pair(redacted, translator["Audit.ChangedAnnotation"].Value)
                        : Pair(RedactJson(beforeElement, redacted, rule, path), RedactJson(afterElement, redacted, rule, path));
                }
                finally
                {
                    path.RemoveAt(path.Count - 1);
                }
            }

            var summary = e.After is null
                ? translator["RevisionsApp.Deleted"].Value
                : changes.Count == 0 ? translator["Common.Save"].Value : translator["AuditWriter.Changed", Join(changes.Select(static c => c.Key))].Value;
            return WriteAsync(context, new AuditEntryDraft
            {
                Action = AuditActions.Settings,
                ObjectType = AuditObjectTypes.Settings,
                ObjectId = e.Key,
                ObjectTitle = e.Key,
                Summary = summary,
                Details = Json(changes),
            });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 失效闭塞：脱敏流程异常时绝不回退写明文，仅记录事件元数据。
            Log(context, exception);
            return WriteAsync(context, new AuditEntryDraft
            {
                Action = AuditActions.Settings,
                ObjectType = AuditObjectTypes.Settings,
                ObjectId = e.Key,
                ObjectTitle = e.Key,
                Summary = metadataSummary,
                Details = null,
            });
        }
    }

    /// <summary>Shell 激活：和上次见过的描述比对，记启用 / 停用的插件与主题切换。</summary>
    public static async ValueTask ShellActivatedAsync(ShellLifecycleArgs e, HookContext context)
    {
        try
        {
            var translator = Translator(context);
            var documents = context.Services.GetService<IDocumentStore<AuditShellSnapshot>>();
            if (documents is null)
            {
                return;
            }

            var plugins = e.Descriptor.Plugins.Select(static p => p.Id).ToArray();
            var locks = context.Services.GetService<NetPress.Plugins.IDistributedLock>();
            await using var lease = locks is null ? null : await locks.AcquireAsync("netpress.audit.shell-snapshot", context.CancellationToken);
            var previous = await documents.GetAsync(AuditShellSnapshot.Collection, AuditShellSnapshot.Key, context.CancellationToken);
            // 同一描述可因查询命令或节点重启重新激活，保持相同或更旧版本的快照无需写入。
            if (previous is not null && (previous.Version > e.Descriptor.Version
                || (previous.Version == e.Descriptor.Version && previous.Theme == e.Descriptor.Theme
                    && previous.Plugins.SequenceEqual(plugins, StringComparer.Ordinal))))
            {
                return;
            }

            await documents.SaveAsync(
                AuditShellSnapshot.Collection,
                AuditShellSnapshot.Key,
                new AuditShellSnapshot { Version = e.Descriptor.Version, Theme = e.Descriptor.Theme, Plugins = plugins },
                context.CancellationToken);
            if (previous is null || previous.Version == e.Descriptor.Version)
            {
                // 第一次见（刚装好）或只是进程重启：没有可比的变化
                return;
            }

            foreach (var id in plugins.Except(previous.Plugins, StringComparer.Ordinal))
            {
                await WriteAsync(context, new AuditEntryDraft
                {
                    Action = AuditActions.Enable,
                    ObjectType = AuditObjectTypes.Plugin,
                    ObjectId = id,
                    ObjectTitle = id,
                    Summary = translator["AuditWriter.RuntimeRebuilt", Versions(previous.Version, e.Descriptor.Version)].Value,
                });
            }

            foreach (var id in previous.Plugins.Except(plugins, StringComparer.Ordinal))
            {
                await WriteAsync(context, new AuditEntryDraft
                {
                    Action = AuditActions.Disable,
                    ObjectType = AuditObjectTypes.Plugin,
                    ObjectId = id,
                    ObjectTitle = id,
                    Summary = translator["AuditWriter.RuntimeRebuilt", Versions(previous.Version, e.Descriptor.Version)].Value,
                });
            }

            if (previous.Theme != e.Descriptor.Theme)
            {
                await WriteAsync(context, new AuditEntryDraft
                {
                    Action = AuditActions.Theme,
                    ObjectType = AuditObjectTypes.Theme,
                    ObjectId = e.Descriptor.Theme,
                    ObjectTitle = e.Descriptor.Theme ?? translator["AuditWriter.NoTheme"].Value,
                    Summary = translator["AuditWriter.Theme", previous.Theme ?? translator["ColorControl.None"].Value, e.Descriptor.Theme ?? translator["ColorControl.None"].Value].Value,
                    Details = Json(new JsonObject { ["theme"] = Pair(previous.Theme, e.Descriptor.Theme) }),
                });
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log(context, exception);
        }
    }

    private static async ValueTask WriteAsync(HookContext context, AuditEntryDraft draft)
    {
        try
        {
            if (context.Services.GetService<IAuditLog>() is not { } audit)
            {
                return;
            }

            if (draft.UserId is null && draft.UserName is null)
            {
                var (id, name) = Actor(context);
                draft = draft with { UserId = id, UserName = name, Ip = draft.Ip ?? Ip(context) };
            }

            await audit.AppendAsync(draft, context.CancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 审计写不进去不能让业务失败，更不能把插件计进熔断
            Log(context, exception);
        }
    }

    private static (long? Id, string? Name) Actor(HookContext context)
    {
        if (context.Services.GetService<ICurrentUser>() is not { } current || current.Id is not { } id)
        {
            return (null, "");
        }

        return (id, current.Principal.FindFirst(NetPressClaims.UserName)?.Value ?? "");
    }

    private static string? Ip(HookContext context) =>
        context.Services.GetService<IHttpContextAccessor>()?.HttpContext?.Connection.RemoteIpAddress?.ToString();

    private static void Log(HookContext context, Exception exception) =>
        context.Services.GetService<ILoggerFactory>()?.CreateLogger("NetPress.Audit").LogWarning(exception, "审计日志写入失败：{Message}", exception.Message);  // i18n: ignore

    private static AuditTrail? Trail(HookContext context) => context.Services.GetService<AuditTrail>();

    /// <summary>本次请求的翻译器：记下的那句话按写入时的语言存。</summary>
    private static IStringLocalizer Translator(HookContext context) => context.Services.GetRequiredService<IStringLocalizer>();

    /// <summary>用顿号把几项连起来（分隔符，不是文案）。</summary>
    private static string Join(IEnumerable<string> parts) => string.Join("、", parts);  // i18n: ignore

    /// <summary>用逗号把几段连起来（分隔符，不是文案）。</summary>
    private static string JoinComma(IEnumerable<string> parts) => string.Join("，", parts);  // i18n: ignore

    private static void Change(JsonObject into, string field, string? before, string? after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal))
        {
            return;
        }

        into[field] = Pair(before, after);
    }

    private static JsonObject Pair(string? before, string? after) => new()
    {
        ["before"] = before is null ? null : JsonValue.Create(before),
        ["after"] = after is null ? null : JsonValue.Create(after),
    };

    private static JsonElement? Json(JsonObject changes)
    {
        if (changes.Count == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(changes.ToJsonString());
        return document.RootElement.Clone();
    }

    private static string Labels(JsonObject changes, IStringLocalizer translator) =>
        Join(changes.Select(c => FieldLabel(c.Key, translator)).Distinct(StringComparer.Ordinal).Take(8));

    private static string FieldLabel(string field, IStringLocalizer translator) => field switch
    {
        "title" => translator["Decorations.Title"].Value,
        "slug" => translator["AuditWriter.Permalinks"].Value,
        "excerpt" => translator["PostSummary.Excerpt"].Value,
        "body" => translator["Create.Content"].Value,
        "status" => translator["Rows.Status"].Value,
        "template" => translator["Rows.Templates"].Value,
        "locale" => translator["Common.Language"].Value,
        "authorId" => translator["Rows.Author"].Value,
        "parentId" => translator["Rows.Parent"].Value,
        "featuredMediaId" => translator["AuditWriter.FeaturedImage"].Value,
        "featuredImageUrl" => translator["AuditWriter.FeaturedImageUrl"].Value,
        "featuredImageAlt" => translator["AuditWriter.FeaturedImageAlt"].Value,
        "sortOrder" => translator["Rows.Order"].Value,
        "name" => translator["AuditWriter.Name"].Value,
        "description" => translator["Common.Description"].Value,
        "userName" => translator["AuditWriter.LoginName"].Value,
        "email" => translator["AuditWriter.Email"].Value,
        "displayName" => translator["AuditWriter.DisplayName"].Value,
        "bio" => translator["AuditWriter.BiographicalInfo"].Value,
        "avatarMediaId" => translator["AuditWriter.Avatar"].Value,
        "isLockedOut" => translator["ListView.Locked"].Value,
        "authorName" => translator["AuditWriter.AuthorName"].Value,
        _ when field.StartsWith("terms.", StringComparison.Ordinal) => translator["CreatePatternDialog.Category"].Value,
        _ when field.StartsWith("fields.", StringComparison.Ordinal) => translator["AuditWriter.Field"].Value,
        _ => field,
    };

    private static string StatusLabel(string status, IStringLocalizer translator) => status switch
    {
        ContentStatus.Draft => translator["Format.Draft"].Value,
        ContentStatus.Pending => translator["AuditWriter.Pending"].Value,
        ContentStatus.Scheduled => translator["Classic.Schedule"].Value,
        ContentStatus.Published => translator["PublishPanel.Published"].Value,
        ContentStatus.Private => translator["Format.Private"].Value,
        ContentStatus.Trashed => translator["Format.Trash"].Value,
        _ => status,
    };

    private static string MethodLabel(string method, IStringLocalizer translator) => method switch
    {
        SignInMethods.Cookie => "cookie",
        SignInMethods.Token => translator["AuditWriter.Token"].Value,
        _ => method,
    };

    private static string Versions(long before, long after) =>
        before.ToString(CultureInfo.InvariantCulture) + " → " + after.ToString(CultureInfo.InvariantCulture);

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1024 * 1024 => (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / (1024d * 1024d)).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
    };

    private static string? Title(string title) => string.IsNullOrWhiteSpace(title) ? null : title;

    private static string? Text(long? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(bool value) => value ? "true" : "false";

    private static string? Ids(IReadOnlyDictionary<string, IReadOnlyList<long>>? terms, string taxonomy) =>
        terms is not null && terms.TryGetValue(taxonomy, out var ids) && ids.Count > 0
            ? string.Join(",", ids.Select(static id => id.ToString(CultureInfo.InvariantCulture)))
            : null;

    private static JsonElement? RawElement(IReadOnlyDictionary<string, JsonElement>? fields, string field) =>
        fields is not null && fields.TryGetValue(field, out var value) && value.ValueKind != JsonValueKind.Undefined ? value : null;

    private static IEnumerable<string> Names(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } obj ? obj.EnumerateObject().Select(static p => p.Name) : [];

    private static JsonElement? PropertyElement(JsonElement? value, string name) =>
        value is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Undefined
            ? property
            : null;

    private static string? RawText(JsonElement? element) =>
        element is { } value && value.ValueKind != JsonValueKind.Undefined ? value.GetRawText() : null;

    private static string? RedactJson(JsonElement? element, string redacted, AuditSettingRedactionPolicy.SettingRule? rule, List<string?> path)
    {
        if (element is not { } value || value.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            return value.GetRawText();
        }

        var node = RedactNode(value, redacted, rule, path);
        return node?.ToJsonString() ?? "null";
    }

    private static JsonNode? RedactNode(JsonElement element, string redacted, AuditSettingRedactionPolicy.SettingRule? rule, List<string?> path) => element.ValueKind switch
    {
        JsonValueKind.Object => RedactObject(element, redacted, rule, path),
        JsonValueKind.Array => RedactArray(element, redacted, rule, path),
        _ => JsonValue.Create(element),
    };

    private static JsonArray RedactArray(JsonElement element, string redacted, AuditSettingRedactionPolicy.SettingRule? rule, List<string?> path)
    {
        var array = new JsonArray();
        foreach (var item in element.EnumerateArray())
        {
            path.Add(null);
            try
            {
                array.Add(IsSensitive(null, path, rule)
                    ? JsonValue.Create(redacted)
                    : RedactNode(item, redacted, rule, path));
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
            }
        }

        return array;
    }

    private static JsonObject RedactObject(JsonElement element, string redacted, AuditSettingRedactionPolicy.SettingRule? rule, List<string?> path)
    {
        var obj = new JsonObject();
        foreach (var property in element.EnumerateObject())
        {
            path.Add(property.Name);
            try
            {
                obj[property.Name] = IsSensitive(property.Name, path, rule)
                    ? JsonValue.Create(redacted)
                    : RedactNode(property.Value, redacted, rule, path);
            }
            finally
            {
                path.RemoveAt(path.Count - 1);
            }
        }

        return obj;
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;

    private static byte[] BodyHash(Blocks.BlockTree tree) =>
        global::System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(tree, Blocks.BlockTreeJsonContext.Default.BlockTree));

    private static bool IsSensitive(string? propertyName, List<string?> path, AuditSettingRedactionPolicy.SettingRule? rule) =>
        rule is not null
            ? rule.IsSensitive(propertyName, path)
            : propertyName is not null && AuditSettingRedactionPolicy.IsBuiltInSecret(propertyName);
}
