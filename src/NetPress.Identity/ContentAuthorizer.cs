using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using NetPress.Contents;
using NetPress.Hooks;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>「对这篇做这个操作」需要哪些能力：作者、状态、类型决定（19「对象级检查」，相当于 WordPress 的 <c>map_meta_cap</c>）。</summary>
public static class CapabilityMap
{
    /// <summary>算出需要的能力（未过钩子）。</summary>
    /// <param name="principal">身份。</param>
    /// <param name="operation">操作。</param>
    /// <param name="capabilityType">能力组名。</param>
    /// <param name="content">内容；新建时为 <see langword="null"/>。</param>
    /// <returns>能力名；空表示人人可做。</returns>
    public static IReadOnlyList<string> Required(ClaimsPrincipal principal, ContentOperation operation, string capabilityType, Content? content)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrWhiteSpace(capabilityType);
        var userId = principal.GetUserId();
        var own = content is null || (content.AuthorId is { } author && author == userId);
        var isPrivate = content?.Status == ContentStatus.Private;
        var requiresPublishedEdit = content?.Status is ContentStatus.Published or ContentStatus.Scheduled or ContentStatus.Private;
        var required = new List<string>(3);
        switch (operation)
        {
            case ContentOperation.Read:
                if (content is null || content.IsPublished)
                {
                    break;
                }

                if (isPrivate)
                {
                    if (!own)
                    {
                        required.Add(Capabilities.Content(capabilityType, Capabilities.ReadPrivate));
                    }
                }
                else
                {
                    required.Add(Capabilities.Content(capabilityType, own ? Capabilities.Edit : Capabilities.EditOthers));
                }

                break;
            case ContentOperation.Create:
                required.Add(Capabilities.Content(capabilityType, Capabilities.Create));
                break;
            case ContentOperation.Edit:
                required.Add(Capabilities.Content(capabilityType, own ? Capabilities.Edit : Capabilities.EditOthers));
                if (requiresPublishedEdit)
                {
                    required.Add(Capabilities.Content(capabilityType, Capabilities.EditPublished));
                }

                if (isPrivate && !own)
                {
                    required.Add(Capabilities.Content(capabilityType, Capabilities.ReadPrivate));
                }

                break;
            case ContentOperation.Publish:
                required.Add(Capabilities.Content(capabilityType, Capabilities.Publish));
                if (!own)
                {
                    required.Add(Capabilities.Content(capabilityType, Capabilities.EditOthers));
                }

                break;
            case ContentOperation.Delete:
                required.Add(Capabilities.Content(capabilityType, own ? Capabilities.Delete : Capabilities.DeleteOthers));
                if (requiresPublishedEdit)
                {
                    required.Add(Capabilities.Content(capabilityType, Capabilities.EditPublished));
                }

                if (isPrivate && !own)
                {
                    required.Add(Capabilities.Content(capabilityType, Capabilities.ReadPrivate));
                }

                break;
            default:
                break;
        }

        return required;
    }
}

/// <summary>ASP.NET Core 资源授权的要求：对内容做某个操作。</summary>
/// <param name="Operation">操作。</param>
public sealed record ContentOperationRequirement(ContentOperation Operation) : IAuthorizationRequirement;

/// <summary>核心的处理器：把「对这篇做这个操作」翻译成需要的能力（可经 <c>Auth.RequiredCapabilities</c> 改），再查身份是否都有。</summary>
public sealed class ContentOperationHandler : AuthorizationHandler<ContentOperationRequirement, Content>
{
    private readonly ICapabilityChecker _checker;
    private readonly IContentTypeRegistry _types;
    private readonly IHooks _hooks;

    /// <summary>创建处理器。</summary>
    /// <param name="checker">能力判定。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="hooks">钩子。</param>
    public ContentOperationHandler(ICapabilityChecker checker, IContentTypeRegistry types, IHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(checker);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(hooks);
        _checker = checker;
        _types = types;
        _hooks = hooks;
    }

    /// <inheritdoc />
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ContentOperationRequirement requirement, Content resource)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(requirement);
        ArgumentNullException.ThrowIfNull(resource);
        var required = ContentAuthorizer.Required(_hooks, _types, context.User, requirement.Operation, resource.Type, resource);
        if (await _checker.HasAllAsync(context.User, required))
        {
            context.Succeed(requirement);
        }
    }
}

/// <summary><see cref="IContentAuthorizer"/> 的实现：对已有内容走 ASP.NET Core 的资源授权（处理器可被插件补充），新建直接查能力。</summary>
public sealed class ContentAuthorizer : IContentAuthorizer
{
    private readonly IAuthorizationService _authorization;
    private readonly ICapabilityChecker _checker;
    private readonly IContentTypeRegistry _types;
    private readonly IHooks _hooks;

    /// <summary>创建。</summary>
    /// <param name="authorization">ASP.NET Core 授权服务。</param>
    /// <param name="checker">能力判定。</param>
    /// <param name="types">内容类型注册表。</param>
    /// <param name="hooks">钩子。</param>
    public ContentAuthorizer(IAuthorizationService authorization, ICapabilityChecker checker, IContentTypeRegistry types, IHooks hooks)
    {
        ArgumentNullException.ThrowIfNull(authorization);
        ArgumentNullException.ThrowIfNull(checker);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(hooks);
        _authorization = authorization;
        _checker = checker;
        _types = types;
        _hooks = hooks;
    }

    /// <inheritdoc />
    public async ValueTask<bool> CanAsync(ClaimsPrincipal principal, ContentOperation operation, Content content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(content);
        var result = await _authorization.AuthorizeAsync(principal, content, new ContentOperationRequirement(operation));
        return result.Succeeded;
    }

    /// <inheritdoc />
    public ValueTask<bool> CanCreateAsync(ClaimsPrincipal principal, string contentType, CancellationToken cancellationToken = default) =>
        _checker.HasAllAsync(principal, RequiredCapabilities(principal, ContentOperation.Create, contentType, null), cancellationToken);

    /// <inheritdoc />
    public IReadOnlyList<string> RequiredCapabilities(ClaimsPrincipal principal, ContentOperation operation, string contentType, Content? content) =>
        Required(_hooks, _types, principal, operation, contentType, content);

    internal static IReadOnlyList<string> Required(IHooks hooks, IContentTypeRegistry types, ClaimsPrincipal principal, ContentOperation operation, string contentType, Content? content)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        var group = types.Find(contentType)?.EffectiveCapabilityType ?? contentType;
        var required = CapabilityMap.Required(principal, operation, group, content);
        return hooks.Apply(AuthHooks.RequiredCapabilities, required, new RequiredCapabilitiesArgs(operation, contentType, content, principal));
    }
}
