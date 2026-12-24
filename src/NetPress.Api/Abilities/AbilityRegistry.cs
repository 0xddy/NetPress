using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Json.Schema;
using NetPress.Abilities;
using NetPress.Kernel.Shells;

namespace NetPress.Api.Abilities;

/// <summary>每个 Shell 的可调用操作、只读资源与提示词注册表，在构建期编译 schema 与 URI 模板，冻结后供请求共享。</summary>
public sealed partial class AbilityRegistry : IAbilityRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<AbilityDefinition> _definitions = [];
    private readonly Dictionary<string, CompiledAbility> _compiled = new(StringComparer.Ordinal);
    private readonly ReadOnlyCollection<AbilityDefinition> _view;

    private readonly List<AbilityResourceDefinition> _resources = [];
    private readonly Dictionary<string, AbilityResourceDefinition> _resourcesByUri = new(StringComparer.Ordinal);
    private readonly ReadOnlyCollection<AbilityResourceDefinition> _resourcesView;

    private readonly List<AbilityResourceTemplateDefinition> _templates = [];
    private readonly List<CompiledResourceTemplate> _compiledTemplates = [];
    private readonly Dictionary<string, CompiledResourceTemplate> _templatesByUri = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CompiledResourceTemplate> _templatesByShape = new(StringComparer.Ordinal);
    private readonly ReadOnlyCollection<AbilityResourceTemplateDefinition> _templatesView;

    private readonly List<AbilityPromptDefinition> _prompts = [];
    private readonly Dictionary<string, AbilityPromptDefinition> _promptsByName = new(StringComparer.Ordinal);
    private readonly ReadOnlyCollection<AbilityPromptDefinition> _promptsView;

    /// <summary>创建空注册表。</summary>
    public AbilityRegistry()
    {
        _view = _definitions.AsReadOnly();
        _resourcesView = _resources.AsReadOnly();
        _templatesView = _templates.AsReadOnly();
        _promptsView = _prompts.AsReadOnly();
    }

    /// <inheritdoc />
    public string Name => "abilities";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<AbilityDefinition> All => _view;

    /// <inheritdoc />
    public IReadOnlyList<AbilityResourceDefinition> Resources => _resourcesView;

    /// <inheritdoc />
    public IReadOnlyList<AbilityResourceTemplateDefinition> ResourceTemplates => _templatesView;

    /// <inheritdoc />
    public IReadOnlyList<AbilityPromptDefinition> Prompts => _promptsView;

    /// <inheritdoc />
    public AbilityDefinition? Find(string name) => Get(name)?.Definition;

    /// <inheritdoc />
    public void Add(AbilityDefinition definition) => Add(RegistrySet.CorePluginId, definition);

    /// <inheritdoc />
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        if (!_compiled.Remove(name))
        {
            return false;
        }

        _definitions.RemoveAll(definition => definition.Name == name);
        return true;
    }

    /// <inheritdoc />
    public AbilityResourceDefinition? FindResource(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return _resourcesByUri.GetValueOrDefault(uri);
    }

    /// <inheritdoc />
    public void AddResource(AbilityResourceDefinition definition) => AddResource(RegistrySet.CorePluginId, definition);

    /// <inheritdoc />
    public bool RemoveResource(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        EnsureWritable();
        if (!_resourcesByUri.Remove(uri))
        {
            return false;
        }

        _resources.RemoveAll(item => item.Uri == uri);
        return true;
    }

    /// <inheritdoc />
    public AbilityResourceTemplateDefinition? FindResourceTemplate(string uriTemplate)
    {
        ArgumentNullException.ThrowIfNull(uriTemplate);
        return _templatesByUri.GetValueOrDefault(uriTemplate)?.Definition;
    }

    /// <inheritdoc />
    public AbilityResourceTemplateDefinition? MatchResourceTemplate(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return TryMatchResourceTemplate(uri, out var template, out _) ? template : null;
    }

    /// <inheritdoc />
    public void AddResourceTemplate(AbilityResourceTemplateDefinition definition) => AddResourceTemplate(RegistrySet.CorePluginId, definition);

    /// <inheritdoc />
    public bool RemoveResourceTemplate(string uriTemplate)
    {
        ArgumentNullException.ThrowIfNull(uriTemplate);
        EnsureWritable();
        if (!_templatesByUri.Remove(uriTemplate, out var removed))
        {
            return false;
        }

        _templatesByShape.Remove(removed.Shape);
        _templates.RemoveAll(item => item.UriTemplate == uriTemplate);
        _compiledTemplates.RemoveAll(item => item.Definition.UriTemplate == uriTemplate);
        return true;
    }

    /// <inheritdoc />
    public AbilityPromptDefinition? FindPrompt(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _promptsByName.GetValueOrDefault(name);
    }

    /// <inheritdoc />
    public void AddPrompt(AbilityPromptDefinition definition) => AddPrompt(RegistrySet.CorePluginId, definition);

    /// <inheritdoc />
    public bool RemovePrompt(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        if (!_promptsByName.Remove(name))
        {
            return false;
        }

        _prompts.RemoveAll(item => item.Name == name);
        return true;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    internal CompiledAbility? Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _compiled.GetValueOrDefault(name);
    }

    internal bool TryMatchResourceTemplate(string uri, out AbilityResourceTemplateDefinition? template, out IReadOnlyDictionary<string, string> parameters)
    {
        foreach (var candidate in _compiledTemplates)
        {
            if (candidate.TryMatch(uri, out parameters))
            {
                template = candidate.Definition;
                return true;
            }
        }

        template = null;
        parameters = EmptyParameters;
        return false;
    }

    private void Add(string pluginId, AbilityDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureWritable();
        ValidateName(definition.Name, nameof(definition));
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Description);
        ValidateCategory(definition.Category, nameof(definition));
        ArgumentNullException.ThrowIfNull(definition.Execute);
        ValidateCapabilities(definition.RequiredCapabilities, nameof(definition));

        if (Find(definition.Name) is { } existing)
        {
            throw new InvalidOperationException($"操作 {definition.Name} 已由 {existing.PluginId} 登记"); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var snapshot = definition with
        {
            PluginId = pluginId,
            Category = definition.Category ?? "",
            InputSchema = definition.InputSchema.Clone(),
            OutputSchema = definition.OutputSchema.Clone(),
            RequiredCapabilities = Array.AsReadOnly(definition.RequiredCapabilities.ToArray()),
        };
        var compiled = new CompiledAbility(snapshot, Build(snapshot.InputSchema), Build(snapshot.OutputSchema));
        _compiled.Add(snapshot.Name, compiled);
        _definitions.Add(snapshot);
    }

    private void AddResource(string pluginId, AbilityResourceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureWritable();
        ValidateStaticUri(definition.Uri, nameof(definition));
        ValidateName(definition.Name, nameof(definition));
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Description);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.MimeType);
        ValidateCategory(definition.Category, nameof(definition));
        ArgumentNullException.ThrowIfNull(definition.Read);
        ValidateCapabilities(definition.RequiredCapabilities, nameof(definition));

        if (_resourcesByUri.TryGetValue(definition.Uri, out var existing))
        {
            throw new InvalidOperationException($"资源 {definition.Uri} 已由 {existing.PluginId} 登记"); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var snapshot = definition with
        {
            PluginId = pluginId,
            Category = definition.Category ?? "",
            RequiredCapabilities = Array.AsReadOnly(definition.RequiredCapabilities.ToArray()),
        };
        _resourcesByUri.Add(snapshot.Uri, snapshot);
        _resources.Add(snapshot);
    }

    private void AddResourceTemplate(string pluginId, AbilityResourceTemplateDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureWritable();
        ValidateName(definition.Name, nameof(definition));
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Description);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.MimeType);
        ValidateCategory(definition.Category, nameof(definition));
        ArgumentNullException.ThrowIfNull(definition.Read);
        ValidateCapabilities(definition.RequiredCapabilities, nameof(definition));

        if (_templatesByUri.TryGetValue(definition.UriTemplate, out var existing))
        {
            throw new InvalidOperationException($"资源模板 {definition.UriTemplate} 已由 {existing.Definition.PluginId} 登记"); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var compiled = CompileTemplate(definition with
        {
            PluginId = pluginId,
            Category = definition.Category ?? "",
            RequiredCapabilities = Array.AsReadOnly(definition.RequiredCapabilities.ToArray()),
        });
        if (_templatesByShape.TryGetValue(compiled.Shape, out var equivalent))
        {
            throw new InvalidOperationException($"资源模板 {definition.UriTemplate} 与已登记模板 {equivalent.Definition.UriTemplate}（插件 {equivalent.Definition.PluginId}）结构等价，无法重复匹配"); // i18n: ignore — Shell 构建期开发者诊断。
        }

        _templatesByUri.Add(compiled.Definition.UriTemplate, compiled);
        _templatesByShape.Add(compiled.Shape, compiled);
        _templates.Add(compiled.Definition);
        _compiledTemplates.Add(compiled);
    }

    private void AddPrompt(string pluginId, AbilityPromptDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        EnsureWritable();
        ValidateName(definition.Name, nameof(definition));
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Description);
        ValidateCategory(definition.Category, nameof(definition));
        ArgumentNullException.ThrowIfNull(definition.Render);
        ArgumentNullException.ThrowIfNull(definition.Arguments);
        ValidateCapabilities(definition.RequiredCapabilities, nameof(definition));

        var argNames = new HashSet<string>(StringComparer.Ordinal);
        var clonedArgs = new List<AbilityPromptArgument>(definition.Arguments.Count);
        foreach (var arg in definition.Arguments)
        {
            ArgumentNullException.ThrowIfNull(arg);
            ArgumentException.ThrowIfNullOrWhiteSpace(arg.Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(arg.Description);
            if (!PromptArgumentName().IsMatch(arg.Name))
            {
                throw new ArgumentException($"提示词参数名 {arg.Name} 不合法，须以字母或下划线开头，只含字母、数字、下划线或连字符", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
            }

            if (!argNames.Add(arg.Name))
            {
                throw new ArgumentException($"提示词 {definition.Name} 声明了重复参数 {arg.Name}", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
            }

            clonedArgs.Add(arg);
        }

        if (_promptsByName.TryGetValue(definition.Name, out var existing))
        {
            throw new InvalidOperationException($"提示词 {definition.Name} 已由 {existing.PluginId} 登记"); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var snapshot = definition with
        {
            PluginId = pluginId,
            Category = definition.Category ?? "",
            Arguments = Array.AsReadOnly(clonedArgs.ToArray()),
            RequiredCapabilities = Array.AsReadOnly(definition.RequiredCapabilities.ToArray()),
        };
        _promptsByName.Add(snapshot.Name, snapshot);
        _prompts.Add(snapshot);
    }

    private static void ValidateName(string name, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, paramName);
        if (!AbilityName().IsMatch(name))
        {
            throw new ArgumentException("操作名须以小写字母开头，长度不超过 128，只含小写字母、数字、点、下划线和连字符", paramName); // i18n: ignore — Shell 构建期开发者诊断。
        }
    }

    private static void ValidateCategory(string? category, string paramName)
    {
        if (!string.IsNullOrEmpty(category) && !AbilityName().IsMatch(category))
        {
            throw new ArgumentException("分类名须以小写字母开头，长度不超过 128，只含小写字母、数字、点、下划线和连字符", paramName); // i18n: ignore — Shell 构建期开发者诊断。
        }
    }

    private static void ValidateCapabilities(IReadOnlyList<string> capabilities, string paramName)
    {
        ArgumentNullException.ThrowIfNull(capabilities, paramName);
        foreach (var capability in capabilities)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(capability, paramName);
        }
    }

    private static void ValidateStaticUri(string uri, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri, paramName);
        if (uri.Any(char.IsWhiteSpace) || uri.Contains('#', StringComparison.Ordinal)
            || !Uri.TryCreate(uri, UriKind.Absolute, out _))
        {
            throw new ArgumentException("静态资源 URI 必须是合法的绝对 URI 且不含空白或片段", paramName); // i18n: ignore — Shell 构建期开发者诊断。
        }
    }

    private static CompiledResourceTemplate CompileTemplate(AbilityResourceTemplateDefinition definition)
    {
        var template = definition.UriTemplate;
        ArgumentException.ThrowIfNullOrWhiteSpace(template, nameof(definition));
        if (template.Any(char.IsWhiteSpace) || template.Contains('#', StringComparison.Ordinal))
        {
            throw new ArgumentException("资源 URI 模板不能包含空白字符或片段", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var schemeEnd = template.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd <= 0 || !UriScheme().IsMatch(template[..schemeEnd]))
        {
            throw new ArgumentException("资源 URI 模板必须以合法 scheme:// 开头", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
        }

        var pattern = new StringBuilder("^");
        var shape = new StringBuilder(template.Length);
        var names = new List<string>();
        var groupNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        var previousWasVar = false;

        while (index < template.Length)
        {
            var open = template.IndexOf('{', index);
            if (open < 0)
            {
                var tail = template[index..];
                if (tail.Contains('}', StringComparison.Ordinal))
                {
                    throw new ArgumentException("资源 URI 模板包含未配对的 '}'", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
                }

                pattern.Append(Regex.Escape(tail));
                shape.Append(tail);
                break;
            }

            if (open > index)
            {
                var literal = template[index..open];
                if (literal.Contains('}', StringComparison.Ordinal))
                {
                    throw new ArgumentException("资源 URI 模板包含未配对的 '}'", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
                }

                pattern.Append(Regex.Escape(literal));
                shape.Append(literal);
                previousWasVar = false;
            }
            else if (previousWasVar)
            {
                throw new ArgumentException("资源 URI 模板中相邻变量之间必须有字面分隔符", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
            }

            var close = template.IndexOf('}', open + 1);
            if (close < 0)
            {
                throw new ArgumentException("资源 URI 模板包含未闭合的 '{'", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
            }

            var variable = template[(open + 1)..close];
            if (!TemplateVariableName().IsMatch(variable))
            {
                throw new ArgumentException($"资源 URI 模板变量 {{{variable}}} 不合法，仅支持 RFC 6570 简单变量名（字母、数字、下划线与点分隔）", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
            }

            if (!seen.Add(variable))
            {
                throw new ArgumentException($"资源 URI 模板包含重复变量 {{{variable}}}", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
            }

            var groupName = $"v{names.Count}";
            names.Add(variable);
            groupNames.Add(groupName);
            pattern.Append("(?<").Append(groupName).Append(">[^/?#]+)");
            shape.Append("{}");
            previousWasVar = true;
            index = close + 1;
        }

        if (names.Count == 0)
        {
            throw new ArgumentException("资源 URI 模板至少须包含一个 {name} 变量；固定 URI 请使用 AddResource", nameof(definition)); // i18n: ignore — Shell 构建期开发者诊断。
        }

        pattern.Append("\\z");
        var regex = new Regex(pattern.ToString(), RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return new CompiledResourceTemplate(definition, shape.ToString(), regex, names.ToArray(), groupNames.ToArray());
    }

    private static JsonSchema Build(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() != "object")
        {
            throw new ArgumentException("操作的输入和输出 schema 必须声明根类型为 object", nameof(schema)); // i18n: ignore — Shell 构建期开发者诊断。
        }

        // 每份 schema 使用独立注册表，引用只解析已提供的定义，不下载外部文档。
        return JsonSchema.Build(schema, new BuildOptions
        {
            Dialect = Dialect.Draft202012,
            SchemaRegistry = new SchemaRegistry
            {
                Fetch = static (_, _) => throw new InvalidOperationException("操作 schema 不支持外部引用，请使用本地 $defs"), // i18n: ignore — Shell 构建期开发者诊断。
            },
        });
    }

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("操作注册表已冻结，只能在 Shell 构建期登记或移除"); // i18n: ignore — Shell 构建期开发者诊断。
        }
    }

    private static readonly IReadOnlyDictionary<string, string> EmptyParameters = new Dictionary<string, string>(StringComparer.Ordinal);
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [GeneratedRegex("^[a-z][a-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex AbilityName();

    [GeneratedRegex("^[a-z][a-z0-9+.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex UriScheme();

    [GeneratedRegex("^[a-zA-Z_][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PromptArgumentName();

    [GeneratedRegex("^[a-zA-Z0-9_](?:\\.?[a-zA-Z0-9_]){0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex TemplateVariableName();

    internal sealed record CompiledAbility(AbilityDefinition Definition, JsonSchema Input, JsonSchema Output);

    internal sealed class CompiledResourceTemplate(
        AbilityResourceTemplateDefinition definition,
        string shape,
        Regex matcher,
        string[] variableNames,
        string[] groupNames)
    {
        public AbilityResourceTemplateDefinition Definition => definition;

        public string Shape => shape;

        public bool TryMatch(string uri, out IReadOnlyDictionary<string, string> parameters)
        {
            if (string.IsNullOrEmpty(uri) || uri.Any(static c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '#' or '\\'))
            {
                parameters = EmptyParameters;
                return false;
            }

            var match = matcher.Match(uri);
            if (!match.Success)
            {
                parameters = EmptyParameters;
                return false;
            }

            var values = new Dictionary<string, string>(variableNames.Length, StringComparer.Ordinal);
            for (var i = 0; i < variableNames.Length; i++)
            {
                if (!TryStrictUnescapeSegment(match.Groups[groupNames[i]].Value, out var decoded))
                {
                    parameters = EmptyParameters;
                    return false;
                }

                values[variableNames[i]] = decoded;
            }

            parameters = values;
            return true;
        }

        private static bool TryStrictUnescapeSegment(string raw, out string decoded)
        {
            if (!raw.Contains('%', StringComparison.Ordinal))
            {
                decoded = raw;
                return true;
            }

            var sb = new StringBuilder(raw.Length);
            var bytes = new List<byte>(16);
            var i = 0;
            while (i < raw.Length)
            {
                if (raw[i] == '%')
                {
                    bytes.Clear();
                    while (i < raw.Length && raw[i] == '%')
                    {
                        if (i + 2 >= raw.Length || !TryHexDigit(raw[i + 1], out var hi) || !TryHexDigit(raw[i + 2], out var lo))
                        {
                            decoded = "";
                            return false;
                        }

                        bytes.Add((byte)((hi << 4) | lo));
                        i += 3;
                    }

                    string chunk;
                    try
                    {
                        chunk = StrictUtf8.GetString(bytes.ToArray());
                    }
                    catch (DecoderFallbackException)
                    {
                        decoded = "";
                        return false;
                    }

                    if (chunk.Any(char.IsControl))
                    {
                        decoded = "";
                        return false;
                    }

                    sb.Append(chunk);
                }
                else
                {
                    sb.Append(raw[i]);
                    i++;
                }
            }

            decoded = sb.ToString();
            return true;
        }

        private static bool TryHexDigit(char c, out int value)
        {
            if (c is >= '0' and <= '9')
            {
                value = c - '0';
                return true;
            }

            if (c is >= 'a' and <= 'f')
            {
                value = c - 'a' + 10;
                return true;
            }

            if (c is >= 'A' and <= 'F')
            {
                value = c - 'A' + 10;
                return true;
            }

            value = 0;
            return false;
        }
    }

    private sealed class PluginView(AbilityRegistry core, string pluginId) : IAbilityRegistry
    {
        public string Name => core.Name;
        public IReadOnlyList<AbilityDefinition> All => core.All;
        public IReadOnlyList<AbilityResourceDefinition> Resources => core.Resources;
        public IReadOnlyList<AbilityResourceTemplateDefinition> ResourceTemplates => core.ResourceTemplates;
        public IReadOnlyList<AbilityPromptDefinition> Prompts => core.Prompts;

        public AbilityDefinition? Find(string name) => core.Find(name);
        public void Add(AbilityDefinition definition) => core.Add(pluginId, definition);
        public bool Remove(string name) => core.Remove(name);

        public AbilityResourceDefinition? FindResource(string uri) => core.FindResource(uri);
        public void AddResource(AbilityResourceDefinition definition) => core.AddResource(pluginId, definition);
        public bool RemoveResource(string uri) => core.RemoveResource(uri);

        public AbilityResourceTemplateDefinition? FindResourceTemplate(string uriTemplate) => core.FindResourceTemplate(uriTemplate);
        public AbilityResourceTemplateDefinition? MatchResourceTemplate(string uri) => core.MatchResourceTemplate(uri);
        public void AddResourceTemplate(AbilityResourceTemplateDefinition definition) => core.AddResourceTemplate(pluginId, definition);
        public bool RemoveResourceTemplate(string uriTemplate) => core.RemoveResourceTemplate(uriTemplate);

        public AbilityPromptDefinition? FindPrompt(string name) => core.FindPrompt(name);
        public void AddPrompt(AbilityPromptDefinition definition) => core.AddPrompt(pluginId, definition);
        public bool RemovePrompt(string name) => core.RemovePrompt(name);
    }
}
