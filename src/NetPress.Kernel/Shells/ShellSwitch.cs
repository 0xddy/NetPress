using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 换站点描述的公共一步（<see cref="ShellChanges"/>、插件更新与回滚、主题包更新共用）：先构建候选，再保存描述，成功才原子换上；
/// 构建或保存失败时旧 Shell 照常。保存时版本冲突（别的节点刚改过）：候选不生效，本节点读取存储里更新的描述，
/// 免得两边版本号相同、内容不同，轮询又看不出来。
/// </summary>
public static class ShellSwitch
{
    /// <summary>用一份新描述重建 Shell 并保存。</summary>
    /// <param name="shells">Shell 管理器。</param>
    /// <param name="store">描述存储；<see langword="null"/> 时只重建不保存（测试、没有数据层）。</param>
    /// <param name="next">新描述（版本号已是当前 + 1）。</param>
    /// <param name="cancellationToken">取消构建；开始持久化后的保存与发布不受它影响。</param>
    /// <returns>
    /// <see cref="ShellChangeKind.Applied"/>（<see cref="ShellChangeResult.Descriptor"/> 为实际生效的描述）、
    /// <see cref="ShellChangeKind.BuildFailed"/>（版本为仍在服务的描述版本，带步骤与插件）、
    /// <see cref="ShellChangeKind.Conflict"/>（<see cref="ShellChangeResult.Descriptor"/> 为本节点最终生效的描述）。
    /// </returns>
    public static Task<ShellChangeResult> ApplyAsync(ShellHost shells, IShellDescriptorStore? store, ShellDescriptor next, CancellationToken cancellationToken = default) =>
        ApplyWithStateAsync(shells, store, next, updateMutation: null, preferredOrigins: null, cancellationToken);

    /// <summary>用一份新描述重建 Shell 并保存，支持在同事务提交插件观察期/坏版本抑制状态变更以及指定优先插件来源。</summary>
    internal static async Task<ShellChangeResult> ApplyWithStateAsync(
        ShellHost shells,
        IShellDescriptorStore? store,
        ShellDescriptor next,
        Plugins.PluginUpdateStateMutation? updateMutation,
        IReadOnlyDictionary<string, Plugins.PluginOrigin>? preferredOrigins,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(next);
        ShellReloadResult result;
        try
        {
            result = await shells.ReloadAsync(next, store, cancellationToken, updateMutation, preferredOrigins);
        }
        catch (ShellDescriptorConflictException exception) when (store is not null)
        {
            return await ConvergeAsync(shells, store, exception);
        }
        if (!result.Succeeded)
        {
            var error = result.Error!;
            var serving = shells.IsReady ? shells.Current.Descriptor.Version : next.Version - 1;
            return new ShellChangeResult(ShellChangeKind.BuildFailed, serving, error.Message, error.Step.ToString(), error.PluginId);
        }

        return new ShellChangeResult(ShellChangeKind.Applied, result.Shell!.Descriptor.Version) { Descriptor = result.Shell.Descriptor };
    }

    /// <summary>保存冲突后接收存储里的较新描述；读取或构建失败时仍保留原运行时。</summary>
    private static async Task<ShellChangeResult> ConvergeAsync(ShellHost shells, IShellDescriptorStore store, ShellDescriptorConflictException exception)
    {
        ShellDescriptor? stored;
        try
        {
            stored = await store.LoadAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stored = null;
            ShellLog.DescriptorPollFailed(shells.Logger, ex.Message);
        }

        if (stored is not null)
        {
            ShellLog.DescriptorConflict(shells.Logger, shells.IsReady ? shells.Current.Descriptor.Version : 0, stored.Version, exception.Message);
            await shells.RefreshAsync(stored, CancellationToken.None);
        }
        var current = shells.IsReady ? shells.Current.Descriptor : null;
        return new ShellChangeResult(ShellChangeKind.Conflict, current?.Version ?? 0, exception.Message) { Descriptor = current };
    }
}
