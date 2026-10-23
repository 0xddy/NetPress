using System.Text;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;

namespace NetPress.UI.Tests;

/// <summary>组件快照测试的基类：bUnit 上下文 + 把渲染结果整理成稳定的 HTML 再快照。</summary>
public abstract class ComponentTest : BunitContext
{
    /// <summary>创建上下文并注册组件要的服务。</summary>
    protected ComponentTest()
    {
        Services.AddSingleton<NpText>();
    }

    /// <summary>渲染组件并把 HTML 快照到 Snapshots/{类名}.{方法名}[_{名字}].verified.html。</summary>
    /// <typeparam name="TComponent">组件。</typeparam>
    /// <param name="parameters">参数。</param>
    /// <param name="name">同一方法里多张快照时的区分名。</param>
    /// <returns>验证任务。</returns>
    protected Task Snapshot<TComponent>(Action<ComponentParameterCollectionBuilder<TComponent>>? parameters = null, string? name = null)
        where TComponent : Microsoft.AspNetCore.Components.IComponent
    {
        var cut = parameters is null ? Render<TComponent>() : Render(parameters);
        return Snapshot(cut.Nodes, name);
    }

    /// <summary>把一组节点整理成缩进的 HTML 并快照。</summary>
    /// <param name="nodes">节点。</param>
    /// <param name="name">区分名。</param>
    /// <returns>验证任务。</returns>
    protected static Task Snapshot(INodeList nodes, string? name = null)
    {
        var settings = new VerifySettings();
        if (name is not null)
        {
            settings.UseTextForParameters(name);
        }

        return Verifier.Verify(Pretty(nodes), "html", settings);
    }

    /// <summary>每个元素一行、按深度缩进；文本节点去掉首尾空白，空的不输出。</summary>
    internal static string Pretty(INodeList nodes)
    {
        var builder = new StringBuilder();
        foreach (var node in nodes)
        {
            Write(builder, node, 0);
        }

        return builder.ToString().TrimEnd();
    }

    private static void Write(StringBuilder builder, INode node, int depth)
    {
        if (node is IText text)
        {
            var value = text.Data.Trim();
            if (value.Length > 0)
            {
                builder.Append(' ', depth * 2).Append(value).Append('\n');
            }

            return;
        }

        if (node is not IElement element)
        {
            return;
        }

        builder.Append(' ', depth * 2).Append('<').Append(element.LocalName);
        foreach (var attribute in element.Attributes.OrderBy(static a => a.Name, StringComparer.Ordinal))
        {
            builder.Append(' ').Append(attribute.Name);
            if (attribute.Value.Length > 0 || !IsBoolean(attribute.Name))
            {
                builder.Append("=\"").Append(attribute.Value.Replace("\"", "&quot;", StringComparison.Ordinal)).Append('"');
            }
        }

        builder.Append('>').Append('\n');
        foreach (var child in element.ChildNodes)
        {
            Write(builder, child, depth + 1);
        }

        if (!Void.Contains(element.LocalName))
        {
            builder.Append(' ', depth * 2).Append("</").Append(element.LocalName).Append(">\n");
        }
    }

    private static readonly HashSet<string> Void = new(StringComparer.Ordinal) { "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "source", "track", "wbr", "path", "rect", "circle" };

    private static bool IsBoolean(string name) => name is "disabled" or "hidden" or "checked" or "required" or "autofocus" or "popover" or "open" or "readonly" or "selected";
}
