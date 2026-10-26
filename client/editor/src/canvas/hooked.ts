/**
 * 区块钩子（42 第 4 周，相当于 WordPress 的 Block Hooks）：插件区块在定义里声明 `blockHooks`（锚点区块名 → 位置），
 * 渲染时自动插到锚点的前 / 后 / 第一个子 / 最后一个子；锚点 `core/post-content` 表示整篇正文（开头 / 末尾）。
 * 编辑器打开时把钩子区块实体化进内容，并记进锚点的忽略表（正文根的忽略表在区块树上），渲染就不会再插一次；
 * 检查器「插件」面板的开关调这里的 setHookedBlock 插入 / 移除。
 * （外壳阶段先是约定与空实现，服务端与实体化随第 4 周补上。）
 */
import type { BlockTarget } from "./blocks";
import type { EditorStore } from "../ui/store";

/** 钩子的位置。 */
export type HookPosition = "before" | "after" | "firstChild" | "lastChild";

/** 锚点上可开关的一个钩子区块。 */
export interface HookedBlockEntry {
  /** 钩子区块的类型名（如 `acme/like-button`）。 */
  readonly name: string;
  /** 显示名（区块定义的 title）。 */
  readonly title: string;
  /** 图标（区块定义的 icon）。 */
  readonly icon: string;
  /** 来自哪个插件（面板按插件分组）。 */
  readonly pluginId: string;
  readonly position: HookPosition;
  /** 现在在不在内容里（开关的状态）。 */
  readonly present: boolean;
}

/** 某个锚点区块上声明了钩子的区块（没有就空数组）。 */
export function hookedBlocksOf(
  store: EditorStore,
  target: BlockTarget,
): readonly HookedBlockEntry[] {
  void store;
  void target;
  return [];
}

/** 打开 / 关掉锚点上的某个钩子区块：插到声明的位置或移除，同时更新忽略表；成功返回 true。 */
export function setHookedBlock(
  store: EditorStore,
  target: BlockTarget,
  name: string,
  present: boolean,
): boolean {
  void store;
  void target;
  void name;
  void present;
  return false;
}
