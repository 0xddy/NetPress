using System.Reflection;

namespace NetPress.Kernel.Reflection;

/// <summary>把类型写成 C# 里看到的样子（<c>IReadOnlyList&lt;string&gt;</c>、<c>long?</c>、<c>Html</c>），钩子目录与开发者参考用。</summary>
public static class TypeNames
{
    private static readonly Dictionary<Type, string> Keywords = new()
    {
        [typeof(string)] = "string",
        [typeof(bool)] = "bool",
        [typeof(int)] = "int",
        [typeof(long)] = "long",
        [typeof(short)] = "short",
        [typeof(byte)] = "byte",
        [typeof(double)] = "double",
        [typeof(float)] = "float",
        [typeof(decimal)] = "decimal",
        [typeof(object)] = "object",
        [typeof(void)] = "void",
        [typeof(char)] = "char",
        [typeof(uint)] = "uint",
        [typeof(ulong)] = "ulong",
    };

    /// <summary>C# 写法（不带命名空间）。</summary>
    /// <param name="type">类型。</param>
    /// <returns>名字。</returns>
    public static string Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (Keywords.TryGetValue(type, out var keyword))
        {
            return keyword;
        }

        if (type.IsByRef)
        {
            return Of(type.GetElementType()!);
        }

        if (type.IsArray)
        {
            return Of(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        }

        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return Of(underlying) + "?";
        }

        if (type.IsGenericType)
        {
            var name = type.Name;
            var tick = name.IndexOf('`', StringComparison.Ordinal);
            if (tick > 0)
            {
                name = name[..tick];
            }

            if (type.IsNested && type.DeclaringType is { } outer && !outer.IsGenericType)
            {
                name = outer.Name + "." + name;
            }

            return name + "<" + string.Join(", ", type.GetGenericArguments().Select(Of)) + ">";
        }

        return type.IsNested && type.DeclaringType is { } declaring && !type.IsGenericParameter ? Of(declaring) + "." + type.Name : type.Name;
    }

    /// <summary>参数的 C# 写法，引用类型按可空注解加 <c>?</c>。</summary>
    /// <param name="parameter">参数。</param>
    /// <returns>名字。</returns>
    public static string Of(ParameterInfo parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        var name = Of(parameter.ParameterType);
        if (!parameter.ParameterType.IsValueType && !name.EndsWith('?'))
        {
            var nullability = new NullabilityInfoContext().Create(parameter);
            if (nullability.ReadState == NullabilityState.Nullable)
            {
                name += "?";
            }
        }

        return name;
    }

    /// <summary>属性的 C# 写法，引用类型按可空注解加 <c>?</c>。</summary>
    /// <param name="property">属性。</param>
    /// <returns>名字。</returns>
    public static string Of(PropertyInfo property)
    {
        ArgumentNullException.ThrowIfNull(property);
        var name = Of(property.PropertyType);
        if (!property.PropertyType.IsValueType && !name.EndsWith('?'))
        {
            var nullability = new NullabilityInfoContext().Create(property);
            if (nullability.ReadState == NullabilityState.Nullable)
            {
                name += "?";
            }
        }

        return name;
    }

    /// <summary>方法返回值的 C# 写法，引用类型按可空注解加 <c>?</c>。</summary>
    /// <param name="method">方法。</param>
    /// <returns>名字。</returns>
    public static string Returns(MethodInfo method)
    {
        ArgumentNullException.ThrowIfNull(method);
        return Of(method.ReturnParameter);
    }
}
