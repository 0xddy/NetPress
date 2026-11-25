using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NetPress.Contents;
using NetPress.Contents.Fields;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Sites;
using NetPress.Users;

namespace NetPress.Blocks.Bindings;

/// <summary>核心的绑定数据源注册表，每个 Shell 一份；冻结后只读。</summary>
public sealed partial class BlockBindingRegistry : IBlockBindingRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<BlockBindingSource> _sources = [];

    /// <inheritdoc />
    public string Name => "block-bindings";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<BlockBindingSource> All => _sources;

    /// <inheritdoc />
    public BlockBindingSource? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _sources.Find(s => s.Name == name);
    }

    /// <inheritdoc />
    public void Add(BlockBindingSource source) => Add(RegistrySet.CorePluginId, source);

    /// <inheritdoc />
    public bool Remove(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        EnsureWritable();
        return _sources.RemoveAll(s => s.Name == name) > 0;
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string pluginId, BlockBindingSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        EnsureWritable();
        if (!SourceName().IsMatch(source.Name ?? ""))
        {
            throw new ArgumentException($"数据源名「{source.Name}」不合法：命名空间/名字，小写字母开头，只能含小写字母、数字、连字符", nameof(source));  // i18n: ignore
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(source.Label);
        ArgumentNullException.ThrowIfNull(source.GetValue);
        if (_sources.Find(s => s.Name == source.Name) is { } existing)
        {
            throw new InvalidOperationException($"数据源 {source.Name} 已由 {existing.PluginId} 登记");  // i18n: ignore
        }

        _sources.Add(source with { PluginId = pluginId });
    }

    private void EnsureWritable()
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("绑定数据源注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记或移除");  // i18n: ignore
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9.-]*/[a-z][a-z0-9-]*$")]
    private static partial Regex SourceName();

    private sealed class PluginView(BlockBindingRegistry core, string pluginId) : IBlockBindingRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<BlockBindingSource> All => core.All;

        public BlockBindingSource? Find(string name) => core.Find(name);

        public void Add(BlockBindingSource source) => core.Add(pluginId, source);

        public bool Remove(string name) => core.Remove(name);
    }
}

/// <summary>
/// 把绑定数据源注册表交给每个 Shell，先登记三个核心数据源：<see cref="BlockBindingSources.Field"/>（当前内容的字段）、
/// <see cref="BlockBindingSources.Content"/>（当前内容的标题、摘要、地址、日期）、<see cref="BlockBindingSources.Site"/>（站点名、副标题、地址）。
/// 只读当前内容（上下文里的那篇），不能经参数去读别的内容——绑定不能拿来绕过可见性。
/// </summary>
internal sealed class BlockBindingRegistryContributor : IShellRegistryContributor
{
    private static readonly string[] ContentContext = [BlockContextKeys.ContentId, BlockContextKeys.ContentType];

    public void AddRegistries(RegistrySet registries, ShellBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(registries);
        var registry = new BlockBindingRegistry();
        registries.Add(typeof(IBlockBindingRegistry), registry, RegistrySet.CorePluginId);
        registry.Add(new BlockBindingSource { Name = BlockBindingSources.Field, Label = I18n.Mark("BlockBindingRegistry.PostMeta"), UsesContext = ContentContext, GetValue = FieldAsync, GetFields = FieldsAsync });
        registry.Add(new BlockBindingSource { Name = BlockBindingSources.Content, Label = I18n.Mark("BlockBindingRegistry.PostData"), UsesContext = ContentContext, GetValue = ContentAsync, GetFields = ContentFieldsAsync });
        registry.Add(new BlockBindingSource { Name = BlockBindingSources.Site, Label = I18n.Mark("AccountPage.Site"), GetValue = static binding => ValueTask.FromResult(Site(binding)), GetFields = SiteFieldsAsync });
    }

    private static async ValueTask<IReadOnlyList<BlockBindingField>> FieldsAsync(BlockBindingFieldsContext input)
    {
        if (await PostData.CurrentAsync(input.Context, input.Services, input.CancellationToken).ConfigureAwait(false) is not { } content
            || input.Services.GetRequiredService<IContentTypeRegistry>().Find(content.Type) is not { } type)
        {
            return [];
        }

        var fields = new List<BlockBindingField>();
        foreach (var field in type.Fields)
        {
            var valueType = field.Type switch
            {
                FieldTypes.Integer => BlockAttributeType.WholeNumber,
                FieldTypes.Decimal => BlockAttributeType.Number,
                FieldTypes.Boolean => BlockAttributeType.Boolean,
                FieldTypes.Media => BlockAttributeType.Media,
                FieldTypes.RichText => BlockAttributeType.RichText,
                FieldTypes.Url => BlockAttributeType.Url,
                FieldTypes.Color => BlockAttributeType.Color,
                FieldTypes.Text or FieldTypes.Textarea or FieldTypes.Select or FieldTypes.Email or FieldTypes.Date or FieldTypes.DateTime => BlockAttributeType.Text,
                _ => (BlockAttributeType?)null,
            };
            if (valueType is { } supported)
            {
                fields.Add(await FieldOptionAsync(input, BlockBindingSources.Field, field.Name, field.Label, supported, FieldAsync).ConfigureAwait(false));
            }
        }

        return fields;
    }

    private static async ValueTask<IReadOnlyList<BlockBindingField>> ContentFieldsAsync(BlockBindingFieldsContext input)
    {
        if (await PostData.CurrentAsync(input.Context, input.Services, input.CancellationToken).ConfigureAwait(false) is not { } content)
        {
            return [];
        }

        List<BlockBindingField> fields =
        [
            await FieldOptionAsync(input, BlockBindingSources.Content, "title", I18n.Mark("Decorations.Title"), BlockAttributeType.Text, ContentAsync).ConfigureAwait(false),
            await FieldOptionAsync(input, BlockBindingSources.Content, "excerpt", I18n.Mark("PostSummary.Excerpt"), BlockAttributeType.Text, ContentAsync).ConfigureAwait(false),
            await FieldOptionAsync(input, BlockBindingSources.Content, "url", I18n.Mark("Common.Link"), BlockAttributeType.Url, ContentAsync).ConfigureAwait(false),
            await FieldOptionAsync(input, BlockBindingSources.Content, "date", I18n.Mark("DateTimePicker.Date"), BlockAttributeType.Text, ContentAsync).ConfigureAwait(false),
            await FieldOptionAsync(input, BlockBindingSources.Content, "modified", I18n.Mark("BlockBindingRegistry.ModifiedDate"), BlockAttributeType.Text, ContentAsync).ConfigureAwait(false),
            await FieldOptionAsync(input, BlockBindingSources.Content, "id", "ID", BlockAttributeType.Text, ContentAsync).ConfigureAwait(false),
        ];
        if (content.Type == "post")
            fields.Add(await FieldOptionAsync(input, BlockBindingSources.Content, "format", I18n.Mark("BlockBindingRegistry.PostFormatName"), BlockAttributeType.Text, ContentAsync).ConfigureAwait(false));
        return fields;
    }

    private static async ValueTask<IReadOnlyList<BlockBindingField>> SiteFieldsAsync(BlockBindingFieldsContext input) =>
    [
        await FieldOptionAsync(input, BlockBindingSources.Site, "title", I18n.Mark("Decorations.Title"), BlockAttributeType.Text, static binding => ValueTask.FromResult(Site(binding))).ConfigureAwait(false),
        await FieldOptionAsync(input, BlockBindingSources.Site, "tagline", I18n.Mark("SetupPage.Tagline"), BlockAttributeType.Text, static binding => ValueTask.FromResult(Site(binding))).ConfigureAwait(false),
        await FieldOptionAsync(input, BlockBindingSources.Site, "url", I18n.Mark("Common.Link"), BlockAttributeType.Url, static binding => ValueTask.FromResult(Site(binding))).ConfigureAwait(false),
    ];

    private static async ValueTask<BlockBindingField> FieldOptionAsync(BlockBindingFieldsContext input, string source, string key, string label, BlockAttributeType type, Func<BlockBindingContext, ValueTask<BlockBindingValue?>> getValue)
    {
        var args = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["key"] = key }, BlockTreeJsonContext.Default.DictionaryStringString);
        var binding = new BlockBinding { Source = source, Args = args };
        var value = await getValue(new BlockBindingContext(input.Block, "", binding, input.Context, input.Services, input.CancellationToken)).ConfigureAwait(false);
        return new BlockBindingField { Name = key, Label = label, Type = type, Args = args, Value = value?.Value };
    }

    /// <summary>当前内容的字段（<c>args.key</c>）：字符串照原样（富文本字段算 HTML），数字、布尔原值，多选用顿号连起来。</summary>
    private static async ValueTask<BlockBindingValue?> FieldAsync(BlockBindingContext binding)
    {
        if (binding.Arg("key") is not { Length: > 0 } key
            || await PostData.CurrentAsync(binding.Context, binding.Services, binding.CancellationToken).ConfigureAwait(false) is not { } content
            || !content.Fields.TryGetValue(key, out var value))
        {
            return null;
        }

        if (content.IsProtected &&
            (binding.Services.GetService<IContentPasswordGate>()?.IsLocked(content) ?? true) &&
            !(binding.Services.GetService<IHttpContextAccessor>()?.HttpContext is { } http &&
              binding.Services.GetService<IContentAuthorizer>() is { } authorizer &&
              await authorizer.CanAsync(http.User, ContentOperation.Edit, content, binding.CancellationToken).ConfigureAwait(false)))
        {
            return null;
        }

        if (binding.Services.GetService<IContentTypeRegistry>()?.Find(content.Type)?.Field(key) is not { } field)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => field.Type == FieldTypes.RichText ? BlockBindingValue.Markup(value.GetString()!) : BlockBindingValue.Text(value.GetString()!),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => new BlockBindingValue(value),
            JsonValueKind.Array => BlockBindingValue.Text(string.Join("、", value.EnumerateArray().Where(static v => v.ValueKind is JsonValueKind.String or JsonValueKind.Number).Select(static v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()))),  // i18n: ignore
            _ => null,
        };
    }

    /// <summary>当前内容本身（<c>args.key</c>：<c>title</c>、<c>excerpt</c>、<c>url</c>、<c>date</c>、<c>modified</c>）。</summary>
    private static async ValueTask<BlockBindingValue?> ContentAsync(BlockBindingContext binding)
    {
        var key = binding.Arg("key");
        var content = await PostData.CurrentAsync(binding.Context, binding.Services, binding.CancellationToken).ConfigureAwait(false);
        if (key == "format")
        {
            var format = await PostFormatAsync(binding, content).ConfigureAwait(false);
            // 只读样板预览缺少文章形式时，沿用 WordPress 的绑定字段名称。
            return format ?? (binding.Context.GetValueOrDefault(BlockContextKeys.PatternThumbnail) is true
                ? BlockBindingValue.Text(PostData.Translator(binding.Services)["BlockBindingRegistry.PostFormatName"].Value)
                : null);
        }

        if (content is null)
        {
            return null;
        }

        if (binding.Block.Type == "core/post-date" && binding.Attribute == "datetime" && key is "date" or "modified")
            return BlockBindingValue.Text(PostData.MachineDate(binding.Services, content, key == "modified"));

        return key switch
        {
            "title" => BlockBindingValue.Text(content.Title),
            "excerpt" => BlockBindingValue.Text(PostData.Excerpt(content, PostData.DefaultExcerptLength, PostData.Translator(binding.Services))),
            "url" => PostData.Permalink(binding.Services, content) is { } url ? BlockBindingValue.Text(url) : null,
            "date" => BlockBindingValue.Text(await PostData.FormatDateAsync(binding.Services, content.PublishedAt ?? content.CreatedAt, binding.Arg("format"), binding.CancellationToken).ConfigureAwait(false)),
            "modified" => BlockBindingValue.Text(await PostData.FormatDateAsync(binding.Services, content.UpdatedAt, binding.Arg("format"), binding.CancellationToken).ConfigureAwait(false)),
            "id" => new BlockBindingValue(JsonSerializer.SerializeToElement(content.Id.ToString(CultureInfo.InvariantCulture), BlockTreeJsonContext.Default.String)),
            _ => null,
        };
    }

    private static async ValueTask<BlockBindingValue?> PostFormatAsync(BlockBindingContext binding, Content? content)
    {
        if (content is not { Type: "post" } || !content.Terms.TryGetValue(PostFormats.Taxonomy, out var ids) || ids.Count == 0)
        {
            return null;
        }

        Term? term = null;
        if (binding.Context.GetValueOrDefault(PostTermsReadScope.Key) is PostTermsReadScope scope)
        {
            var assigned = await scope.ReadAsync(binding.Services, content.Id, binding.CancellationToken).ConfigureAwait(false);
            term = assigned.GetValueOrDefault(PostFormats.Taxonomy) is { Count: > 0 } formats ? formats[0] : null;
        }

        if (term is null)
        {
            if (binding.Services.GetService<ITermStore>() is not { } terms)
            {
                return null;
            }

            term = await terms.GetAsync(ids[0], binding.CancellationToken).ConfigureAwait(false);
        }

        if (term is not { Taxonomy: PostFormats.Taxonomy })
        {
            return null;
        }

        var format = PostFormats.FromSlug(term.Slug);
        return format == PostFormats.Standard ? null : BlockBindingValue.Text(PostFormats.Label(format, PostData.Translator(binding.Services)));
    }

    /// <summary>站点信息（<c>args.key</c>：<c>title</c>、<c>tagline</c>、<c>url</c>）。</summary>
    private static BlockBindingValue? Site(BlockBindingContext binding)
    {
        if (binding.Services.GetService<ISiteInfo>()?.Current is not { } site)
        {
            return null;
        }

        return binding.Arg("key") switch
        {
            "title" => BlockBindingValue.Text(site.Name),
            "tagline" => BlockBindingValue.Text(site.Description ?? ""),
            "url" => BlockBindingValue.Text(site.PublicUrl),
            _ => null,
        };
    }
}
