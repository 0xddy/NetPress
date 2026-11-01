using System.Reflection;
using Microsoft.AspNetCore.Components;

namespace NetPress.Admin.Services;

/// <summary>
/// 插件里的后台 Razor 页面：扫每个插件主程序集，带 <see cref="RouteAttribute"/> 的组件所在的程序集交给 Blazor 路由（<c>AddAdditionalAssemblies</c>）。
/// 插件页面的路由必须在 <c>/admin/</c> 下，否则不映射（会记一条告警，不让插件接管前台路径）。每个 Shell 一份。
/// </summary>
public sealed class AdminPageCatalog
{
    /// <summary>扫描结果。</summary>
    /// <param name="assemblies">插件主程序集。</param>
    public AdminPageCatalog(IReadOnlyList<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        var routable = new List<Assembly>();
        var pages = new List<AdminPluginPage>();
        var rejected = new List<AdminPluginPage>();
        // 多个插件可共享程序集，路由组件只扫描和注册一次。
        foreach (var assembly in assemblies.Distinct())
        {
            if (!ReferencesComponents(assembly))
            {
                continue;
            }

            var found = false;
            foreach (var type in SafeTypes(assembly))
            {
                if (!typeof(IComponent).IsAssignableFrom(type) || type.IsAbstract)
                {
                    continue;
                }

                foreach (var route in type.GetCustomAttributes<RouteAttribute>(inherit: false))
                {
                    var page = new AdminPluginPage(type, route.Template);
                    if (route.Template.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase))
                    {
                        pages.Add(page);
                        found = true;
                    }
                    else
                    {
                        rejected.Add(page);
                    }
                }
            }

            if (found)
            {
                routable.Add(assembly);
            }
        }

        Assemblies = routable;
        Pages = pages;
        Rejected = rejected;
    }

    /// <summary>含后台页面的插件程序集。</summary>
    public IReadOnlyList<Assembly> Assemblies { get; }

    /// <summary>接受的插件页面。</summary>
    public IReadOnlyList<AdminPluginPage> Pages { get; }

    /// <summary>路由不在 <c>/admin/</c> 下而被拒绝的插件页面（诊断页列出）。</summary>
    public IReadOnlyList<AdminPluginPage> Rejected { get; }

    /// <summary>某个组件类型是不是被拒绝的插件页面。</summary>
    /// <param name="componentType">组件类型。</param>
    /// <param name="route">路由模板。</param>
    /// <returns>被拒绝为 <see langword="true"/>。</returns>
    public bool IsRejected(Type componentType, string? route)
    {
        foreach (var page in Rejected)
        {
            if (page.ComponentType == componentType && (route is null || string.Equals(page.Route, route, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReferencesComponents(Assembly assembly)
    {
        foreach (var reference in assembly.GetReferencedAssemblies())
        {
            if (string.Equals(reference.Name, "Microsoft.AspNetCore.Components", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(static t => t is not null)!;
        }
    }
}

/// <summary>插件里的一个后台页面。</summary>
/// <param name="ComponentType">组件类型。</param>
/// <param name="Route">路由模板。</param>
public sealed record AdminPluginPage(Type ComponentType, string Route);
