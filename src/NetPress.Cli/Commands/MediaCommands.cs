using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Comments;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Media;
using NetPress.Menus;
using NetPress.Users;

namespace NetPress.Cli.Commands;

/// <summary><c>netpress media upload / list</c>。</summary>
internal static class MediaCommands
{
    public static Command Create(CommandContext context)
    {
        var media = new Command("media", "媒体库");
        media.Subcommands.Add(Upload(context));
        media.Subcommands.Add(List(context));
        return media;
    }

    private static Command Upload(CommandContext context)
    {
        var file = new Argument<FileInfo>("file") { Description = "要上传的文件" };
        var title = new Option<string?>("--title") { Description = "标题；缺省为文件名" };
        var alt = new Option<string?>("--alt") { Description = "替代文本" };
        var caption = new Option<string?>("--caption") { Description = "说明" };
        var command = new Command("upload", "上传文件到媒体库");
        command.Arguments.Add(file);
        command.Options.Add(title);
        command.Options.Add(alt);
        command.Options.Add(caption);
        command.SetAction(async (parse, cancellationToken) =>
        {
            var info = parse.GetValue(file)!;
            if (!info.Exists)
            {
                await context.Error.WriteLineAsync($"文件 {info.FullName} 不存在");
                return CliApp.Failed;
            }

            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var library = scope.ServiceProvider.GetRequiredService<IMediaLibrary>();
            await using var stream = info.OpenRead();
            var result = await library.UploadAsync(new MediaUpload { FileName = info.Name, Content = stream, Title = parse.GetValue(title), Alt = parse.GetValue(alt), Caption = parse.GetValue(caption) }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("上传被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var item = result.Item!;
            var dimensions = item.Width is { } w && item.Height is { } h ? $"，{w}×{h}" : "";
            await runtime.Output.WriteLineAsync($"已上传媒体 #{item.Id}「{item.Title}」：{item.MimeType}，{item.Size} 字节{dimensions}，地址 {item.Url}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command List(CommandContext context)
    {
        var command = new Command("list", "列出媒体");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMediaLibrary>().QueryAsync(new MediaQuery().Paged(1, MediaQuery.MaxPageSize), cancellationToken);
            await runtime.Output.WriteLineAsync($"媒体 {page.Total} 个");
            foreach (var item in page.Items)
            {
                await runtime.Output.WriteLineAsync($"  #{item.Id} {item.Title} ({item.FileName}, {item.MimeType}, {item.Size} 字节) {item.Url}");
            }

            return CliApp.Ok;
        });
        return command;
    }
}

/// <summary><c>netpress menu create / add / list / location</c>。</summary>
internal static class MenuCommands
{
    public static Command Create(CommandContext context)
    {
        var menu = new Command("menu", "导航菜单");
        menu.Subcommands.Add(CreateMenu(context));
        menu.Subcommands.Add(AddItem(context));
        menu.Subcommands.Add(List(context));
        menu.Subcommands.Add(Location(context));
        return menu;
    }

    /// <summary><c>menu location &lt;位置&gt; &lt;菜单 slug|ID|none&gt;</c>：「管理位置」的命令行版，只改这一个位置（原来挂着的菜单从它那里摘下）。</summary>
    private static Command Location(CommandContext context)
    {
        var location = new Argument<string>("location") { Description = "主题位置，如 primary" };
        var target = new Argument<string>("menu") { Description = "菜单 slug 或 ID；none 摘下" };
        var command = new Command("location", "把菜单挂到主题位置（或摘下）");
        command.Arguments.Add(location);
        command.Arguments.Add(target);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
            var key = parse.GetValue(location)!.Trim();
            var raw = parse.GetValue(target)!.Trim();
            Menu? menu = null;
            if (!string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase))
            {
                menu = await menus.FindAsync(raw, cancellationToken)
                    ?? (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? await menus.GetAsync(id, cancellationToken) : null);
                if (menu is null)
                {
                    await runtime.Error.WriteLineAsync($"菜单 {raw} 不存在");
                    return CliApp.Failed;
                }
            }

            try
            {
                await menus.AssignLocationsAsync(new Dictionary<string, long?>(StringComparer.Ordinal) { [key] = menu?.Id }, cancellationToken);
            }
            catch (ArgumentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }
            catch (ContentException ex)
            {
                // 查到之后才被删掉的菜单，或同时有人改了要动的菜单
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync(menu is null ? $"位置 {key} 已摘下菜单" : $"位置 {key} 现在挂着菜单 #{menu.Id}「{menu.Name}」");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command CreateMenu(CommandContext context)
    {
        var name = new Option<string>("--name") { Description = "名字", Required = true };
        var slug = new Option<string?>("--slug") { Description = "slug；缺省由名字生成" };
        var location = new Option<string[]>("--location") { Description = "挂到的主题位置，可重复，如 primary" };
        var command = new Command("create", "创建菜单");
        command.Options.Add(name);
        command.Options.Add(slug);
        command.Options.Add(location);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMenuStore>();
            var result = await store.SaveAsync(new MenuDraft { Name = parse.GetValue(name)!, Slug = parse.GetValue(slug), Locations = parse.GetValue(location) ?? [] }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var saved = result.Menu!;
            await runtime.Output.WriteLineAsync($"已创建菜单 #{saved.Id}「{saved.Name}」，slug {saved.Slug}，位置 {(saved.Locations.Count == 0 ? "（无）" : string.Join(", ", saved.Locations))}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command AddItem(CommandContext context)
    {
        var menuSlug = new Argument<string>("menu") { Description = "菜单 slug" };
        var label = new Option<string?>("--label") { Description = "标签；指向内容或术语时缺省用它们的标题" };
        var url = new Option<string?>("--url") { Description = "链接地址" };
        var content = new Option<string?>("--content") { Description = "指向内容：type:slug，如 page:about" };
        var term = new Option<string?>("--term") { Description = "指向术语归档：taxonomy:slug，如 category:tech" };
        var parent = new Option<long?>("--parent") { Description = "父菜单项 ID" };
        var titleAttr = new Option<string?>("--title-attr") { Description = "title 属性（和标签不同时前台输出到 <a title>）" };
        var newTab = new Option<bool>("--new-tab") { Description = "在新标签页中打开链接" };
        var classes = new Option<string?>("--classes") { Description = "CSS 类（可选），空格分隔" };
        var rel = new Option<string?>("--rel") { Description = "链接关系（XFN），空格分隔，如 nofollow" };
        var description = new Option<string?>("--description") { Description = "描述（主题支持时显示）" };
        var command = new Command("add", "往菜单末尾加一项");
        command.Arguments.Add(menuSlug);
        command.Options.Add(label);
        command.Options.Add(url);
        command.Options.Add(content);
        command.Options.Add(term);
        command.Options.Add(parent);
        command.Options.Add(titleAttr);
        command.Options.Add(newTab);
        command.Options.Add(classes);
        command.Options.Add(rel);
        command.Options.Add(description);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var menus = scope.ServiceProvider.GetRequiredService<IMenuStore>();
            var menu = await menus.FindAsync(parse.GetValue(menuSlug)!, cancellationToken);
            if (menu is null)
            {
                await runtime.Error.WriteLineAsync($"菜单 {parse.GetValue(menuSlug)} 不存在");
                return CliApp.Failed;
            }

            MenuItemDraft item;
            try
            {
                item = await ResolveItemAsync(scope.ServiceProvider, parse.GetValue(label), parse.GetValue(url), parse.GetValue(content), parse.GetValue(term), cancellationToken) with
                {
                    TitleAttribute = parse.GetValue(titleAttr),
                    OpenInNewTab = parse.GetValue(newTab),
                    CssClasses = parse.GetValue(classes),
                    Rel = parse.GetValue(rel),
                    Description = parse.GetValue(description),
                };
            }
            catch (ContentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }

            var draft = menu.ToDraft();
            var parentId = parse.GetValue(parent);
            var attached = true;
            List<MenuItemDraft> items = parentId is null ? [.. draft.Items, item] : Attach(draft.Items, parentId.Value, item, out attached);
            if (!attached)
            {
                await runtime.Error.WriteLineAsync($"菜单项 {parentId} 不在这个菜单里");
                return CliApp.Failed;
            }

            var result = await menus.SaveAsync(draft with { Items = items }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("保存被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            await runtime.Output.WriteLineAsync($"菜单「{result.Menu!.Name}」现有 {result.Menu.Items.Count} 项");
            return CliApp.Ok;
        });
        return command;

        static List<MenuItemDraft> Attach(IReadOnlyList<MenuItemDraft> items, long parentId, MenuItemDraft item, out bool attached)
        {
            var result = new List<MenuItemDraft>(items.Count);
            attached = false;
            foreach (var existing in items)
            {
                if (existing.Id == parentId)
                {
                    result.Add(existing with { Children = [.. existing.Children, item] });
                    attached = true;
                }
                else
                {
                    var children = Attach(existing.Children, parentId, item, out var inner);
                    attached |= inner;
                    result.Add(existing with { Children = children });
                }
            }

            return result;
        }
    }

    private static async Task<MenuItemDraft> ResolveItemAsync(IServiceProvider services, string? label, string? url, string? content, string? term, CancellationToken cancellationToken)
    {
        if (content is not null)
        {
            var (type, slug) = Split(content, "--content 要写成 type:slug");
            var found = await services.GetRequiredService<IContentStore>().FindAsync(type, slug, cancellationToken) ?? throw new ContentException($"没有 {type} 类型、slug 为 {slug} 的内容");
            return new MenuItemDraft(MenuItemKinds.Content) { TargetId = found.Id, Label = label };
        }

        if (term is not null)
        {
            var (taxonomy, slug) = Split(term, "--term 要写成 taxonomy:slug");
            var found = await services.GetRequiredService<ITermStore>().FindAsync(taxonomy, slug, cancellationToken) ?? throw new ContentException($"分类法 {taxonomy} 里没有 slug 为 {slug} 的术语");
            return new MenuItemDraft(MenuItemKinds.Term) { TargetId = found.Id, Label = label };
        }

        if (url is not null)
        {
            return new MenuItemDraft(MenuItemKinds.Url) { Url = url, Label = label };
        }

        return new MenuItemDraft(MenuItemKinds.Custom) { Label = label };

        static (string, string) Split(string value, string message)
        {
            var separator = value.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || separator == value.Length - 1)
            {
                throw new ContentException(message + "：" + value);
            }

            return (value[..separator].Trim(), value[(separator + 1)..].Trim());
        }
    }

    private static Command List(CommandContext context)
    {
        var command = new Command("list", "列出菜单与菜单项");
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var menus = await scope.ServiceProvider.GetRequiredService<IMenuStore>().AllAsync(cancellationToken);
            await runtime.Output.WriteLineAsync($"菜单 {menus.Count} 个");
            foreach (var menu in menus)
            {
                await runtime.Output.WriteLineAsync($"  #{menu.Id} {menu.Name} ({menu.Slug}) 位置 {(menu.Locations.Count == 0 ? "（无）" : string.Join(", ", menu.Locations))}，{menu.Items.Count} 项");
                foreach (var item in menu.Items.Where(static i => i.ParentId is null))
                {
                    await WriteItemAsync(runtime.Output, menu, item, 2);
                }
            }

            return CliApp.Ok;
        });
        return command;

        static async Task WriteItemAsync(TextWriter output, Menu menu, MenuItem item, int indent)
        {
            var target = item.Kind switch
            {
                MenuItemKinds.Url => item.Url,
                MenuItemKinds.Custom => "（自定义）",
                _ => $"{item.Kind} #{item.TargetId?.ToString(CultureInfo.InvariantCulture)}",
            };
            // 高级属性有就附在后面：title 属性、新标签页、CSS 类、XFN、描述
            var extras = new List<string>();
            if (item.TitleAttribute.Length > 0)
            {
                extras.Add($"title「{item.TitleAttribute}」");
            }

            if (item.OpenInNewTab)
            {
                extras.Add("新标签页");
            }

            if (item.CssClasses.Length > 0)
            {
                extras.Add("类 " + item.CssClasses);
            }

            if (item.Rel.Length > 0)
            {
                extras.Add("rel " + item.Rel);
            }

            if (item.Description.Length > 0)
            {
                extras.Add($"描述「{item.Description.ReplaceLineEndings(" ")}」");
            }

            var suffix = extras.Count == 0 ? "" : "（" + string.Join("，", extras) + "）";
            await output.WriteLineAsync($"{new string(' ', indent * 2)}#{item.Id} {(item.Label.Length > 0 ? item.Label : "（取目标标题）")} → {target}{suffix}");
            foreach (var child in menu.Items.Where(i => i.ParentId == item.Id))
            {
                await WriteItemAsync(output, menu, child, indent + 1);
            }
        }
    }
}

/// <summary><c>netpress comment create / list / status</c>。</summary>
internal static class CommentCommands
{
    public static Command Create(CommandContext context)
    {
        var comment = new Command("comment", "评论");
        comment.Subcommands.Add(CreateComment(context));
        comment.Subcommands.Add(List(context));
        comment.Subcommands.Add(SetStatus(context));
        return comment;
    }

    private static Command CreateComment(CommandContext context)
    {
        var content = new Option<string>("--content") { Description = "所属内容：ID 或 type:slug", Required = true };
        var name = new Option<string?>("--name") { Description = "访客名字" };
        var email = new Option<string?>("--email") { Description = "访客邮箱" };
        var user = new Option<string?>("--user") { Description = "以某个登录名的身份评论" };
        var body = new Option<string>("--body") { Description = "正文", Required = true };
        var parent = new Option<long?>("--parent") { Description = "回复哪条评论" };
        // 命令行没有请求来源：要记作者 IP 与浏览器用户代理（导入旧评论时）就自己给，同 wp comment create 的 comment_author_IP / comment_agent
        var ip = new Option<string?>("--ip") { Description = "作者 IP（导入时用；按评论的规则归一）" };
        var agent = new Option<string?>("--user-agent") { Description = "作者的浏览器用户代理（超过 254 个字符截断）" };
        var command = new Command("create", "发表评论（命令行是系统身份，直接通过）");
        command.Options.Add(content);
        command.Options.Add(name);
        command.Options.Add(email);
        command.Options.Add(user);
        command.Options.Add(body);
        command.Options.Add(parent);
        command.Options.Add(ip);
        command.Options.Add(agent);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var contents = scope.ServiceProvider.GetRequiredService<IContentStore>();
            var target = await ResolveContentAsync(contents, parse.GetValue(content)!, cancellationToken);
            if (target is null)
            {
                await runtime.Error.WriteLineAsync($"内容 {parse.GetValue(content)} 不存在");
                return CliApp.Failed;
            }

            long? userId = null;
            if (parse.GetValue(user) is { } userName)
            {
                var found = await scope.ServiceProvider.GetRequiredService<IUserDirectory>().FindByNameAsync(userName, cancellationToken);
                if (found is null)
                {
                    await runtime.Error.WriteLineAsync($"用户 {userName} 不存在");
                    return CliApp.Failed;
                }

                userId = found.Id;
            }

            var result = await scope.ServiceProvider.GetRequiredService<ICommentStore>().SaveAsync(new CommentDraft(target.Id)
            {
                AuthorName = parse.GetValue(name) ?? "",
                AuthorEmail = parse.GetValue(email),
                UserId = userId,
                Body = parse.GetValue(body)!,
                ParentId = parse.GetValue(parent),
                IpAddress = parse.GetValue(ip),
                UserAgent = parse.GetValue(agent),
            }, cancellationToken);
            if (result.Vetoed)
            {
                await runtime.Error.WriteLineAsync("评论被拒绝：" + string.Join("；", result.Messages));
                return CliApp.Failed;
            }

            var saved = result.Comment!;
            await runtime.Output.WriteLineAsync($"已发表评论 #{saved.Id}（内容 #{saved.ContentId}，{saved.AuthorName}），状态 {saved.Status}");
            return CliApp.Ok;
        });
        return command;
    }

    private static Command List(CommandContext context)
    {
        var content = new Option<string?>("--content") { Description = "只列某条内容的：ID 或 type:slug" };
        var status = new Option<string?>("--status") { Description = "只列某个状态的" };
        var command = new Command("list", "列出评论");
        command.Options.Add(content);
        command.Options.Add(status);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            var query = new CommentQuery { Order = CommentOrder.NewestFirst }.Paged(1, CommentQuery.MaxPageSize);
            if (parse.GetValue(content) is { } reference)
            {
                var target = await ResolveContentAsync(scope.ServiceProvider.GetRequiredService<IContentStore>(), reference, cancellationToken);
                if (target is null)
                {
                    await runtime.Error.WriteLineAsync($"内容 {reference} 不存在");
                    return CliApp.Failed;
                }

                query = query with { ContentId = target.Id };
            }

            if (parse.GetValue(status) is { } only)
            {
                query = query.WithStatus(only);
            }

            var page = await scope.ServiceProvider.GetRequiredService<ICommentStore>().QueryAsync(query, cancellationToken);
            await runtime.Output.WriteLineAsync($"评论 {page.Total} 条");
            foreach (var comment in page.Items)
            {
                var reply = comment.ParentId is { } parentId ? $"，回复 #{parentId.ToString(CultureInfo.InvariantCulture)}" : "";
                await runtime.Output.WriteLineAsync($"  #{comment.Id} [{comment.Status}] {comment.AuthorName}（内容 #{comment.ContentId}{reply}）：{comment.Body}");
            }

            return CliApp.Ok;
        });
        return command;
    }

    private static Command SetStatus(CommandContext context)
    {
        var id = new Argument<long>("id") { Description = "评论 ID" };
        var status = new Argument<string>("status") { Description = "approved / pending / spam / trashed" };
        var command = new Command("status", "改评论状态");
        command.Arguments.Add(id);
        command.Arguments.Add(status);
        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var runtime = context.CreateRuntime(parse);
            var (descriptor, _) = await runtime.CurrentDescriptorAsync(cancellationToken);
            if (!await runtime.ActivateAsync(descriptor, cancellationToken))
            {
                return CliApp.Failed;
            }

            await using var scope = runtime.ShellHost.Current.CreateScope();
            try
            {
                var comment = await scope.ServiceProvider.GetRequiredService<ICommentStore>().SetStatusAsync(parse.GetValue(id), parse.GetValue(status)!, cancellationToken);
                await runtime.Output.WriteLineAsync($"评论 #{comment.Id} 的状态：{comment.Status}");
                return CliApp.Ok;
            }
            catch (ContentException ex)
            {
                await runtime.Error.WriteLineAsync(ex.Message);
                return CliApp.Failed;
            }
        });
        return command;
    }

    private static async Task<Content?> ResolveContentAsync(IContentStore contents, string reference, CancellationToken cancellationToken)
    {
        if (long.TryParse(reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return await contents.GetAsync(id, cancellationToken);
        }

        var separator = reference.IndexOf(':', StringComparison.Ordinal);
        return separator > 0 && separator < reference.Length - 1 ? await contents.FindAsync(reference[..separator], reference[(separator + 1)..], cancellationToken) : null;
    }
}
