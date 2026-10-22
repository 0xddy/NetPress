using NetPress.Kernel.Shells;

namespace NetPress.Media;

/// <summary>核心的图片尺寸注册表，每个 Shell 一份：预置缩略图 / 中 / 大，插件与主题程序集在构建期加自己的。</summary>
public sealed class ImageSizeRegistry : IImageSizeRegistry, IFreezableRegistry, IPluginScopedRegistry
{
    private readonly List<ImageSize> _sizes = [];

    /// <summary>创建注册表并登记核心尺寸。</summary>
    public ImageSizeRegistry()
    {
        Add(ImageSizes.Thumbnail, 150, 150, crop: true, RegistrySet.CorePluginId);
        Add(ImageSizes.Medium, 300, 300, crop: false, RegistrySet.CorePluginId);
        Add(ImageSizes.Large, 1024, 1024, crop: false, RegistrySet.CorePluginId);
    }

    /// <inheritdoc />
    public string Name => "image-sizes";

    /// <inheritdoc />
    public bool IsFrozen { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<ImageSize> All => _sizes;

    /// <inheritdoc />
    public void Add(string name, int width, int height, bool crop = false) => Add(name, width, height, crop, RegistrySet.CorePluginId);

    /// <inheritdoc />
    public ImageSize? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _sizes.Find(s => s.Name == name);
    }

    /// <inheritdoc />
    public void Freeze() => IsFrozen = true;

    /// <inheritdoc />
    public IRegistry ForPlugin(PluginContext plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        return new PluginView(this, plugin.Id);
    }

    private void Add(string name, int width, int height, bool crop, string pluginId)
    {
        if (IsFrozen)
        {
            throw new InvalidOperationException("图片尺寸注册表已冻结，只能在 Shell 构建期（Plugin.Configure）注册");
        }

        if (!Contents.ContentTypeNames.IsValid(name))
        {
            throw new ArgumentException($"尺寸名「{name}」不合法：小写字母开头，只能含小写字母、数字、连字符", nameof(name));
        }

        if (width <= 0 && height <= 0)
        {
            throw new ArgumentException("宽和高至少要给一个", nameof(width));
        }

        if (crop && (width <= 0 || height <= 0))
        {
            throw new ArgumentException("裁剪尺寸必须同时给宽和高", nameof(crop));
        }

        if (Find(name) is { } existing)
        {
            throw new InvalidOperationException($"尺寸 {name} 已由 {existing.PluginId} 注册");
        }

        _sizes.Add(new ImageSize(name, Math.Max(width, 0), Math.Max(height, 0), crop) { PluginId = pluginId });
    }

    private sealed class PluginView(ImageSizeRegistry core, string pluginId) : IImageSizeRegistry
    {
        public string Name => core.Name;

        public IReadOnlyList<ImageSize> All => core.All;

        public void Add(string name, int width, int height, bool crop = false) => core.Add(name, width, height, crop, pluginId);

        public ImageSize? Find(string name) => core.Find(name);
    }
}
