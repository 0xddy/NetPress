using Microsoft.Extensions.Localization;
using NetPress.Contents;
using NetPress.Contents.Taxonomies;
using NetPress.Kernel.Shells;
using NetPress.Localization;
using NetPress.Users;

namespace NetPress.Identity;

/// <summary>
/// 核心的能力注册表，每个 Shell 一份。构造时登记核心的静态能力；冻结时按内容类型（能力组）与分类法生成各自的能力，
/// 默认授予按类型声明的作者 / 投稿者角色；插件在 <c>Configure</c> 里登记的同名能力优先。
/// </summary>
public sealed class CapabilityRegistry : ICapabilityRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private static readonly string[] AdminOnly = [CoreRoles.Administrator];
    private static readonly string[] AdminEditor = [CoreRoles.Administrator, CoreRoles.Editor];
    private static readonly string[] AdminEditorAuthor = [CoreRoles.Administrator, CoreRoles.Editor, CoreRoles.Author];
    private static readonly string[] AllWriters = [CoreRoles.Administrator, CoreRoles.Editor, CoreRoles.Author, CoreRoles.Contributor];

    private readonly List<CapabilityDefinition> _definitions = [];
    private readonly Dictionary<string, List<string>> _byContentType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Format, string Label)> _descriptions = new(StringComparer.Ordinal);
    private readonly IContentTypeRegistry _types;
    private readonly ITaxonomyRegistry _taxonomies;

    /// <summary>创建注册表。</summary>
    /// <param name="types">内容类型注册表（冻结时读取）。</param>
    /// <param name="taxonomies">分类法注册表（冻结时读取）。</param>
    public CapabilityRegistry(IContentTypeRegistry types, ITaxonomyRegistry taxonomies)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(taxonomies);
        _types = types;
        _taxonomies = taxonomies;
        Add(Users.Capabilities.MediaUpload, I18n.Mark("MediaLibrary.UploadMedia"), AdminEditorAuthor, RegistrySet.CorePluginId);
        Add(Users.Capabilities.CommentsModerate, I18n.Mark("CommentModerate.ModerateComments"), AdminEditor, RegistrySet.CorePluginId);
        Add(Users.Capabilities.UsersList, I18n.Mark("CapabilityRegistry.ListUsers"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.UsersCreate, I18n.Mark("CapabilityRegistry.CreateUsers"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.UsersEdit, I18n.Mark("UserEdit.EditUser"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.UsersDelete, I18n.Mark("UserEdit.DeleteUsers"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.UsersPromote, I18n.Mark("CapabilityRegistry.ChangeUserRoles"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SiteSettings, I18n.Mark("CapabilityRegistry.SiteSettings"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SiteThemes, I18n.Mark("CapabilityRegistry.ManageThemes"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SitePlugins, I18n.Mark("CapabilityRegistry.ManagePlugins"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SiteDiagnostics, I18n.Mark("CapabilityRegistry.ViewDiagnostics"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SiteJobs, I18n.Mark("CapabilityRegistry.ManageJobs"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SiteImport, I18n.Mark("ImportPage.Import"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.SiteExport, I18n.Mark("ExportPage.Export"), AdminOnly, RegistrySet.CorePluginId);
        Add(Users.Capabilities.HtmlUnfiltered, I18n.Mark("CapabilityRegistry.SubmitUnfilteredHTML"), AdminOnly, RegistrySet.CorePluginId);
    }

    /// <inheritdoc />
    public string Name => "capabilities";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<CapabilityDefinition> All => _definitions;

    /// <inheritdoc />
    public void Add(string name, string description, params IReadOnlyList<string> defaultRoles) => Add(name, description, defaultRoles, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public CapabilityDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _definitions.Find(d => d.Name == name);
    }

    /// <inheritdoc />
    public bool Contains(string name) => Find(name) is not null;

    /// <inheritdoc />
    public string GetDescription(string name, IStringLocalizer translator)
    {
        ArgumentNullException.ThrowIfNull(translator);
        return _descriptions.TryGetValue(name, out var description)
            ? translator[description.Format, translator[description.Label].Value].Value
            : translator[Find(name)?.Description ?? name].Value;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ForContentType(string capabilityType)
    {
        ArgumentNullException.ThrowIfNull(capabilityType);
        var group = _types.Find(capabilityType)?.EffectiveCapabilityType ?? capabilityType;
        return _byContentType.TryGetValue(group, out var names) ? names : [];
    }

    /// <inheritdoc />
    public void Freeze()
    {
        if (IsFrozen)
        {
            return;
        }

        foreach (var type in _types.All)
        {
            var group = type.EffectiveCapabilityType;
            if (_byContentType.ContainsKey(group))
            {
                continue;
            }

            string[] writers = [.. AdminEditor.Concat(type.AuthorRoles).Concat(type.ContributorRoles).Distinct(StringComparer.Ordinal)];
            string[] publishers = [.. AdminEditor.Concat(type.AuthorRoles).Distinct(StringComparer.Ordinal)];
            var label = type.Label.Length > 0 ? type.Label : group;
            var names = new List<string>(Users.Capabilities.ContentActions.Count);
            foreach (var action in Users.Capabilities.ContentActions)
            {
                var name = Users.Capabilities.Content(group, action);
                names.Add(name);
                if (Find(name) is not null)
                {
                    continue;
                }

                var (format, roles) = action switch
                {
                    Users.Capabilities.Create => (I18n.Mark("ContentEdit.AddNew"), writers),
                    Users.Capabilities.Edit => (I18n.Mark("CapabilityRegistry.EditOwn"), writers),
                    Users.Capabilities.Delete => (I18n.Mark("CapabilityRegistry.DeleteOwn"), writers),
                    Users.Capabilities.Publish => (I18n.Mark("CapabilityRegistry.Publish"), publishers),
                    Users.Capabilities.EditPublished => (I18n.Mark("CapabilityRegistry.EditPublished"), publishers),
                    Users.Capabilities.EditOthers => (I18n.Mark("CapabilityRegistry.EditOthers"), AdminEditor),
                    Users.Capabilities.DeleteOthers => (I18n.Mark("CapabilityRegistry.DeleteOthers"), AdminEditor),
                    _ => (I18n.Mark("CapabilityRegistry.ReadPrivate"), AdminEditor),
                };
                _descriptions[name] = (format, label);
                _definitions.Add(new CapabilityDefinition(name, I18n.Source[format, label], roles) { PluginId = type.PluginId.Length > 0 ? type.PluginId : RegistrySet.CorePluginId });
            }

            _byContentType[group] = names;
        }

        foreach (var taxonomy in _taxonomies.All)
        {
            var label = taxonomy.ItemLabel.Length > 0 ? taxonomy.ItemLabel : taxonomy.Label.Length > 0 ? taxonomy.Label : taxonomy.Name;
            var pluginId = taxonomy.PluginId.Length > 0 ? taxonomy.PluginId : RegistrySet.CorePluginId;
            var manage = Users.Capabilities.Terms(taxonomy.Name, Users.Capabilities.Manage);
            if (Find(manage) is null)
            {
                var format = I18n.Mark("CapabilityRegistry.ManageTerms");
                _descriptions[manage] = (format, label);
                _definitions.Add(new CapabilityDefinition(manage, I18n.Source[format, label], AdminEditor) { PluginId = pluginId });
            }

            var assign = Users.Capabilities.Terms(taxonomy.Name, Users.Capabilities.Assign);
            if (Find(assign) is null)
            {
                var format = I18n.Mark("CapabilityRegistry.AssignTermsToContent");
                _descriptions[assign] = (format, label);
                _definitions.Add(new CapabilityDefinition(assign, I18n.Source[format, label], AllWriters) { PluginId = pluginId });
            }
        }

        IsFrozen = true;
    }

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string name, string description, IReadOnlyList<string> defaultRoles, string pluginId)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(defaultRoles);
        if (IsFrozen)
        {
            throw new InvalidOperationException("能力注册表已冻结，只能在 Shell 构建期（Plugin.Configure）登记"); // i18n: ignore — 开发者诊断。
        }

        if (!Users.Capabilities.IsValidName(name))
        {
            throw new ArgumentException($"能力名「{name}」不合法：两到三段，每段小写字母开头，只含小写字母、数字、下划线、连字符，如 content:event:edit", nameof(name)); // i18n: ignore — 开发者诊断。
        }

        if (Find(name) is { } existing)
        {
            throw new InvalidOperationException($"能力 {name} 已由 {existing.PluginId} 登记"); // i18n: ignore — 开发者诊断。
        }

        foreach (var role in defaultRoles)
        {
            if (!RoleNames.IsValid(role))
            {
                throw new ArgumentException($"角色名「{role}」不合法", nameof(defaultRoles)); // i18n: ignore — 开发者诊断。
            }
        }

        _definitions.Add(new CapabilityDefinition(name, description, [.. defaultRoles]) { PluginId = pluginId });
    }

    private sealed class PluginView(CapabilityRegistry core, string pluginId) : ICapabilityRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<CapabilityDefinition> All => core.All;

        public void Add(string name, string description, params IReadOnlyList<string> defaultRoles) => core.Add(name, description, defaultRoles, pluginId);

        public CapabilityDefinition? Find(string name) => core.Find(name);

        public string GetDescription(string name, IStringLocalizer translator) => core.GetDescription(name, translator);

        public bool Contains(string name) => core.Contains(name);

        public IReadOnlyList<string> ForContentType(string capabilityType) => core.ForContentType(capabilityType);
    }
}
