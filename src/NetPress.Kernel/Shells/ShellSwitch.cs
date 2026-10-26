using NetPress.Shells;

namespace NetPress.Kernel.Shells;

/// <summary>
/// 换站点描述的公共一步（<see cref="ShellChanges"/>、插件更新与回滚、主题包更新共用）：新描述先构建，成功才原子换上，再保存描述；
/// 构建失败时旧 Shell 照常、描述不动。保存时版本冲突（别的节点刚改过）：这次改动不算数，本节点换回存储里那份更新的描述，
/// 免得两边版本号相同、内容不同，轮询又看不出来。
/// </summary>
public static class ShellSwitch
{
    /// <summary>用一份新描述重建 Shell 并保存。</summary>
    /// <param name="shells">Shell 管理器。</param>
    /// <param name="store">描述存储；<see langword="null"/> 时只重建不保存（测试、没有数据层）。</param>
    /// <param name="next">新描述（版本号已是当前 + 1）。</param>
    /// <param name="cancellationToken">取消构建；新 Shell 生效后的保存不受它影响。</param>
    /// <returns>
    /// <see cref="ShellChangeKind.Applied"/>（<see cref="ShellChangeResult.Descriptor"/> 为 <paramref name="next"/>）、
    /// <see cref="ShellChangeKind.BuildFailed"/>（版本为仍在服务的描述版本，带步骤与插件）、
    /// <see cref="ShellChangeKind.Conflict"/>（<see cref="ShellChangeResult.Descriptor"/> 为本节点最终生效的描述：换回了存储里的就是它，换不回仍是 <paramref name="next"/>）。
    /// </returns>
    public static async Task<ShellChangeResult> ApplyAsync(ShellHost shells, IShellDescriptorStore? store, ShellDescriptor next, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shells);
        ArgumentNullException.ThrowIfNull(next);
        var serving = shells.IsReady ? shells.Current.Descriptor.Version : next.Version - 1;
        var result = await shells.ReloadAsync(next, cancellationToken);
        if (!result.Succeeded)
        {
            var error = result.Error!;
            return new ShellChangeResult(ShellChangeKind.BuildFailed, serving, error.Message, error.Step.ToString(), error.PluginId);
        }

        if (store is not null)
        {
            try
            {
                // 新 Shell 已生效，保存描述不能再被请求取消打断
                await store.SaveAsync(next, CancellationToken.None);
            }
            catch (ShellDescriptorConflictException exception)
            {
                return await ConvergeAsync(shells, store, next, exception);
            }
        }

        return new ShellChangeResult(ShellChangeKind.Applied, next.Version) { Descriptor = next };
    }

    /// <summary>保存冲突后换回存储里的描述（存储的版本不比这次的新时不换：那是存储落后，不是别人改过）。</summary>
    private static async Task<ShellChangeResult> ConvergeAsync(ShellHost shells, IShellDescriptorStore store, ShellDescriptor next, ShellDescriptorConflictException exception)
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

        if (stored is null || stored.Version < next.Version)
        {
            return new ShellChangeResult(ShellChangeKind.Conflict, next.Version, exception.Message) { Descriptor = next };
        }

        ShellLog.DescriptorConflict(shells.Logger, next.Version, stored.Version, exception.Message);
        var reverted = await shells.ReloadAsync(stored, CancellationToken.None);
        return reverted.Succeeded
            ? new ShellChangeResult(ShellChangeKind.Conflict, stored.Version, exception.Message) { Descriptor = stored }
            : new ShellChangeResult(ShellChangeKind.Conflict, next.Version, exception.Message) { Descriptor = next };
    }
}
