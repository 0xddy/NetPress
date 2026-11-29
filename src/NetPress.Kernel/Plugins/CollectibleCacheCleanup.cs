using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json.Serialization.Metadata;

namespace NetPress.Kernel.Plugins;

/// <summary>
/// 清理进程级框架静态缓存中指向正在卸载的可回收插件 <see cref="AssemblyLoadContext"/> 的类型条目。
/// 覆盖四类已知滞留点：
/// <list type="bullet">
/// <item><c>Microsoft.AspNetCore.Http.ParameterBindingMethodCache</c>（同时存在于 <c>Http.Extensions</c>、<c>Mvc.Abstractions</c> 与延迟加载的 <c>OpenApi</c> 等程序集中）；</item>
/// <item><c>Microsoft.Extensions.Internal.PropertyHelper</c> 静态属性反射缓存；</item>
/// <item><c>System.ComponentModel.TypeDescriptor</c> 与 <c>ReflectTypeDescriptionProvider</c>（OpenAPI / ApiExplorer 触发的类型描述符缓存）；</item>
/// <item><c>System.Text.Json</c> 的 <c>DefaultJsonTypeInfoResolver.s_memberAccessor</c> 滑窗反射缓存。</item>
/// </list>
/// 每次卸载时按当前已加载的非可回收框架程序集动态发现，并仅驱逐属于目标上下文的条目；
/// 全部反射访问均为防御性可选路径，框架未来改用弱引用表或调整内部结构时将静默跳过而不影响正常卸载。
/// </summary>
internal static class CollectibleCacheCleanup
{
    private const BindingFlags StaticAll = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceAll = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags InstanceNonPublic = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string BindingCacheTypeName = "Microsoft.AspNetCore.Http.ParameterBindingMethodCache";
    private const string PropertyHelperTypeName = "Microsoft.Extensions.Internal.PropertyHelper";
    private const string ReflectProviderTypeName = "System.ComponentModel.ReflectTypeDescriptionProvider";

    private static readonly string[] SingletonFields = ["_instance", "_nonThrowingInstance", "Instance", "NonThrowingInstance"];
    private static readonly string[] CacheDictionaryFields = ["_stringMethodCallCache", "_bindAsyncMethodCallCache", "_constructorCache"];
    private static readonly string[] PropertyHelperCacheFields = ["PropertiesCache", "VisiblePropertiesCache"];
    private static readonly string[] TypeDescriptorStaticCacheFields = ["s_defaultProviderInitialized", "s_providerTypeTable"];
    private static readonly string[] ReflectProviderStaticCacheFields = ["s_attributeCache", "s_propertyCache", "s_eventCache", "s_extendedPropertyCache"];

    /// <summary>驱逐与正在卸载的 <paramref name="context"/> 关联的框架静态缓存条目。</summary>
    /// <param name="context">正在卸载的可回收加载上下文。</param>
    public static void Evict(AssemblyLoadContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!context.IsCollectible)
        {
            return;
        }

        EvictAspNetCaches(context);
        EvictTypeDescriptorCaches(context);
        EvictJsonMemberAccessorCache(context);
    }

    private static void EvictAspNetCaches(AssemblyLoadContext context)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic || AssemblyLoadContext.GetLoadContext(assembly)?.IsCollectible == true)
            {
                continue;
            }

            var name = assembly.GetName().Name;
            if (name is null
                || (!name.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
                    && !name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)))
            {
                continue;
            }

            if (assembly.GetType(BindingCacheTypeName) is { } bindingCacheType)
            {
                EvictFromBindingCacheType(bindingCacheType, context);
            }

            if (assembly.GetType(PropertyHelperTypeName) is { } propertyHelperType)
            {
                EvictStaticDictionaries(propertyHelperType, PropertyHelperCacheFields, context);
            }
        }
    }

    private static void EvictTypeDescriptorCaches(AssemblyLoadContext context)
    {
        foreach (var assembly in context.Assemblies)
        {
            TypeDescriptor.Refresh(assembly);
        }

        var descriptorType = typeof(TypeDescriptor);
        EvictStaticDictionaries(descriptorType, TypeDescriptorStaticCacheFields, context);

        if (descriptorType.Assembly.GetType(ReflectProviderTypeName) is { } reflectProviderType)
        {
            EvictStaticDictionaries(reflectProviderType, ReflectProviderStaticCacheFields, context);
        }

        // TypeDescriptor.s_providerTable 持有按类型挂载的 TypeDescriptionNode 链表，其中默认 ReflectTypeDescriptionProvider 实例通过 _typeData 强引用被检视过的 DTO 类型。
        if (descriptorType.GetField("s_providerTable", StaticAll)?.GetValue(null) is not IDictionary providerTable)
        {
            return;
        }

        List<object> providers = [];
        lock (providerTable.SyncRoot)
        {
            foreach (DictionaryEntry entry in providerTable)
            {
                for (var node = entry.Value; node is not null; node = node.GetType().GetField("Next", InstanceAll)?.GetValue(node))
                {
                    var nodeType = node.GetType();
                    var provider = nodeType.GetField("Provider", InstanceAll)?.GetValue(node)
                        ?? nodeType.GetProperty("Provider", InstanceAll)?.GetValue(node);
                    if (provider is not null && !providers.Any(existing => ReferenceEquals(existing, provider)))
                    {
                        providers.Add(provider);
                    }
                }
            }
        }

        foreach (var provider in providers)
        {
            if (provider.GetType().GetField("_typeData", InstanceNonPublic)?.GetValue(provider) is IDictionary typeData)
            {
                RemoveContextEntries(typeData, context);
            }
        }
    }

    private static void EvictJsonMemberAccessorCache(AssemblyLoadContext context)
    {
        var accessor = typeof(DefaultJsonTypeInfoResolver).GetField("s_memberAccessor", StaticAll)?.GetValue(null);
        var cacheHolder = accessor?.GetType().GetField("_cache", InstanceNonPublic)?.GetValue(accessor);
        if (cacheHolder?.GetType().GetField("_cache", InstanceNonPublic)?.GetValue(cacheHolder) is IDictionary cache)
        {
            RemoveContextEntries(cache, context);
        }
    }

    private static void EvictFromBindingCacheType(Type cacheType, AssemblyLoadContext context)
    {
        List<object>? visited = null;
        foreach (var singletonField in SingletonFields)
        {
            var instance = ReadCreatedSingleton(cacheType, singletonField);
            if (instance is null || (visited is not null && visited.Any(existing => ReferenceEquals(existing, instance))))
            {
                continue;
            }

            visited ??= [];
            visited.Add(instance);

            foreach (var dictionaryField in CacheDictionaryFields)
            {
                if (cacheType.GetField(dictionaryField, InstanceNonPublic)?.GetValue(instance) is IDictionary cache)
                {
                    RemoveContextEntries(cache, context);
                }
            }
        }
    }

    private static void EvictStaticDictionaries(Type ownerType, string[] fieldNames, AssemblyLoadContext context)
    {
        foreach (var fieldName in fieldNames)
        {
            if (ownerType.GetField(fieldName, StaticAll)?.GetValue(null) is IDictionary cache)
            {
                RemoveContextEntries(cache, context);
            }
        }
    }

    private static object? ReadCreatedSingleton(Type cacheType, string lazyFieldName)
    {
        var field = cacheType.GetField(lazyFieldName, StaticAll);
        if (field?.GetValue(null) is not { } value)
        {
            return null;
        }

        var valueType = value.GetType();
        if (valueType.IsGenericType && valueType.GetGenericTypeDefinition() == typeof(Lazy<>))
        {
            // 未初始化过的延迟单例不必为清理而强行构造。
            if (valueType.GetProperty(nameof(Lazy<object>.IsValueCreated))?.GetValue(value) is not true)
            {
                return null;
            }

            return valueType.GetProperty(nameof(Lazy<object>.Value))?.GetValue(value);
        }

        return value;
    }

    private static void RemoveContextEntries(IDictionary cache, AssemblyLoadContext context)
    {
        var cacheType = cache.GetType();
        var isConcurrent = cacheType.IsGenericType && cacheType.GetGenericTypeDefinition() == typeof(ConcurrentDictionary<,>);
        if (isConcurrent)
        {
            RemoveMatchingKeys(cache, context);
            return;
        }

        lock (cache.SyncRoot)
        {
            RemoveMatchingKeys(cache, context);
        }
    }

    private static void RemoveMatchingKeys(IDictionary cache, AssemblyLoadContext context)
    {
        List<object>? staleKeys = null;
        foreach (DictionaryEntry entry in cache)
        {
            if (KeyReferencesContext(entry.Key, context))
            {
                staleKeys ??= [];
                staleKeys.Add(entry.Key);
            }
        }

        if (staleKeys is null)
        {
            return;
        }

        foreach (var key in staleKeys)
        {
            cache.Remove(key);
        }
    }

    private static bool KeyReferencesContext(object key, AssemblyLoadContext context) =>
        key switch
        {
            Type type => ReferencesContext(type, context),
            MemberInfo member => member.DeclaringType is { } declaring && ReferencesContext(declaring, context),
            ITuple tuple => TupleReferencesContext(tuple, context),
            _ => false,
        };

    private static bool TupleReferencesContext(ITuple tuple, AssemblyLoadContext context)
    {
        for (var i = 0; i < tuple.Length; i++)
        {
            if (tuple[i] is { } item && KeyReferencesContext(item, context))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReferencesContext(Type type, AssemblyLoadContext context)
    {
        if (AssemblyLoadContext.GetLoadContext(type.Assembly) == context)
        {
            return true;
        }

        if (type.HasElementType && type.GetElementType() is { } element && ReferencesContext(element, context))
        {
            return true;
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                if (ReferencesContext(argument, context))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
