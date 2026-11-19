namespace NetPress.Caching;

/// <summary>公开页面共享 HTML 的请求特征。插件可在路由或拦截钩子中读取它；未开启整页缓存时不存在。</summary>
public interface IPageCacheFeature
{
    /// <summary>当前请求包含个性化内容。跳过已有输出，并禁止把本次渲染存为共享页面。</summary>
    void Exclude();

    /// <summary>登记渲染使用的依赖标签，随存储条目写入输出缓存。</summary>
    /// <param name="tag">内容、术语或插件自定义标签。</param>
    void AddTag(string tag);
}
