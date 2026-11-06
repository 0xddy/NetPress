/** 编辑模块错误是本次编辑会话的局部状态，不写入正文或撤销历史。 */
import type { BlockEditorDefinition } from "@netpress/editor-sdk";
import type { PluginSupport } from "../canvas/views/types";

interface ModuleErrors {
  readonly failed: Map<string, BlockEditorDefinition>;
  readonly listeners: Map<string, Set<() => void>>;
}

const editors = new WeakMap<PluginSupport, ModuleErrors>();

function errors(support: PluginSupport): ModuleErrors {
  let value = editors.get(support);
  if (!value) {
    value = { failed: new Map(), listeners: new Map() };
    editors.set(support, value);
  }
  return value;
}

/** 同一模块的三处插槽共用故障状态；其他区块和新的模块实例不受影响。 */
export function moduleFailed(
  support: PluginSupport,
  id: string,
  module: BlockEditorDefinition,
): boolean {
  return errors(support).failed.get(id) === module;
}

/** 首次失败只通知一次，避免重渲染时反复执行已失败的插件。 */
export function failModule(
  support: PluginSupport,
  id: string,
  module: BlockEditorDefinition,
): void {
  const state = errors(support);
  if (state.failed.get(id) === module) return;
  state.failed.set(id, module);
  for (const listener of state.listeners.get(id) ?? []) listener();
}

/** 插槽只订阅自身区块；卸载后不保留界面订阅。 */
export function subscribeModuleFailure(
  support: PluginSupport,
  id: string,
  listener: () => void,
): () => void {
  const state = errors(support);
  let listeners = state.listeners.get(id);
  if (!listeners) {
    listeners = new Set();
    state.listeners.set(id, listeners);
  }
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
    if (!listeners.size) state.listeners.delete(id);
  };
}

/** 节点视图销毁时清理瞬态故障；重新打开文档会重新执行模块。 */
export function forgetModuleFailure(support: PluginSupport, id: string): void {
  editors.get(support)?.failed.delete(id);
}
