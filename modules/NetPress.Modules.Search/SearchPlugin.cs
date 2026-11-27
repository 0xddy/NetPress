namespace NetPress.Modules.Search;

/// <summary>内置站点搜索模块：启用时开放前台 <c>/search</c>、<c>/?s=</c> 路由与公开 <c>/api/v1/search</c> 端点；停用后关闭这些公开搜索入口。</summary>
public sealed class SearchPlugin : Plugin
{
    /// <inheritdoc />
    public override void Configure(IShellBuilder shell)
    {
        ArgumentNullException.ThrowIfNull(shell);
    }
}
