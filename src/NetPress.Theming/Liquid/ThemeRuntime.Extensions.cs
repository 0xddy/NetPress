using Fluid;
using Fluid.Ast;
using Fluid.Values;
using Fluid.ViewEngine;
using NetPress.Liquid;

namespace NetPress.Theming.Liquid;

/// <summary>插件与主题程序集登记的过滤器与标签。</summary>
public sealed partial class ThemeRuntime
{
    private static class Extensions
    {
        /// <summary>把注册表里的过滤器与标签接进解析器：值在 Fluid 值与普通 CLR 值之间转换；标签参数的写法同 <c>{% query %}</c>（位置参数与 <c>name: value</c>）。</summary>
        public static void Register(FilterCollection filters, FluidViewParser parser, ThemeRuntime runtime, ILiquidRegistry? liquid)
        {
            if (liquid is null)
            {
                return;
            }

            foreach (var definition in liquid.Filters)
            {
                var filter = definition.Filter;
                filters.AddFilter(definition.Name, async (input, arguments, context) =>
                {
                    var result = await filter(input.ToObjectValue(), Convert(arguments), CreateContext(context));
                    return FluidValue.Create(result, context.Options);
                });
            }

            foreach (var definition in liquid.Tags)
            {
                var tag = definition.Tag;
                var name = definition.Name;
                parser.RegisterParserTag(name, Parlot.Fluent.Parsers.Terms.Pattern(static c => c != '%', minSize: 0), async (raw, writer, _, context) =>
                {
                    try
                    {
                        var html = await tag(await ParseAsync(raw.ToString(), context), CreateContext(context));
                        await writer.WriteAsync(html);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        ThemingLog.TagFailed(runtime._logger, name, ex.Message);
                    }

                    return Completion.Normal;
                });
            }
        }

        private static LiquidArguments Convert(FilterArguments arguments)
        {
            var names = arguments.Names.ToList();
            var positionalCount = arguments.Count - names.Count;
            var positional = new List<object?>(positionalCount);
            for (var i = 0; i < positionalCount; i++)
            {
                positional.Add(arguments.At(i).ToObjectValue());
            }

            var named = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var argumentName in names)
            {
                named[argumentName] = arguments[argumentName].ToObjectValue();
            }

            return new LiquidArguments(positional, named);
        }

        private static async ValueTask<LiquidArguments> ParseAsync(string raw, TemplateContext context)
        {
            var (parts, _) = Tags.ParseQueryArguments(raw);
            var positional = new List<object?>();
            var named = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (argumentName, text) in parts)
            {
                var value = (await Tags.EvaluateArgumentAsync(text, context)).ToObjectValue();
                if (argumentName.Length == 0)
                {
                    positional.Add(value);
                }
                else
                {
                    named[argumentName] = value;
                }
            }

            return new LiquidArguments(positional, named);
        }

        private static LiquidContext CreateContext(TemplateContext context)
        {
            var page = Tags.Page(context);
            return new LiquidContext
            {
                Services = page?.Services,
                Request = page?.Request,
                CancellationToken = page?.CancellationToken ?? default,
                GetValueAsync = async path =>
                {
                    var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length == 0)
                    {
                        return null;
                    }

                    var value = context.GetValue(segments[0]);
                    for (var i = 1; i < segments.Length; i++)
                    {
                        value = await value.GetValueAsync(segments[i], context);
                    }

                    return value.ToObjectValue();
                },
            };
        }
    }
}
