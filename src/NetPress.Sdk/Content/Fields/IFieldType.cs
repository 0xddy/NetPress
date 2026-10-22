using System.Text.Json;

namespace NetPress.Contents.Fields;

/// <summary>校验一个字段值时的上下文。</summary>
/// <param name="Definition">字段定义。</param>
/// <param name="ContentType">所属内容类型。</param>
public readonly record struct FieldContext(FieldDefinition Definition, string ContentType);

/// <summary>
/// 字段类型：校验、归一化（清洗、补默认值后的存储形状）、索引值提取。核心预置一组（<see cref="FieldTypes"/>），
/// 插件可以注册新类型（地图坐标、价格、评分……）。后台编辑组件与 JSON schema 随后续阶段加入。
/// </summary>
public interface IFieldType
{
    /// <summary>类型名。</summary>
    string Name { get; }

    /// <summary>索引落到哪一列；<see cref="FieldIndexKind.None"/> 表示不可索引。</summary>
    FieldIndexKind IndexKind { get; }

    /// <summary>校验并归一化。返回归一化后的值，或把问题写进 <paramref name="errors"/>。空值（JSON null）由存储层处理必填，不会传到这里。</summary>
    /// <param name="value">提交的值。</param>
    /// <param name="context">上下文。</param>
    /// <param name="errors">问题写到这里（已含字段名的完整句子）。</param>
    /// <returns>归一化后的值；有问题时返回原值。</returns>
    JsonElement Normalize(JsonElement value, FieldContext context, ICollection<string> errors);

    /// <summary>从归一化后的值提取索引值；不可索引的类型返回空序列。多值字段每个值一项。</summary>
    /// <param name="value">归一化后的值。</param>
    /// <param name="context">上下文。</param>
    /// <returns>索引值。</returns>
    IEnumerable<FieldIndexValue> IndexValues(JsonElement value, FieldContext context);
}

/// <summary>字段类型注册表。核心类型由内容子系统注册，插件在 <see cref="Plugin.Configure"/> 里加自己的。</summary>
public interface IFieldTypeRegistry : IRegistry
{
    /// <summary>全部类型。</summary>
    IReadOnlyList<IFieldType> All { get; }

    /// <summary>注册一个字段类型；同名已存在则失败。</summary>
    /// <param name="fieldType">字段类型。</param>
    void Add(IFieldType fieldType);

    /// <summary>按名查找。</summary>
    /// <param name="name">类型名。</param>
    /// <returns>字段类型；没有为 <see langword="null"/>。</returns>
    IFieldType? Find(string name);
}
