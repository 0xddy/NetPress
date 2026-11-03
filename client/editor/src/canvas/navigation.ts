/**
 * 导航模式（照 WordPress 6.x 的「选择模式」）：Esc 把当前区块整块选中（不是选文字），这时
 * ↑ ↓ 在同级的前后区块之间走（到头了往外一层找），← 到父级、→ 进第一个子区块，回车回到编辑（光标放进区块），
 * Backspace / Delete 删掉整块；打字不会把选中的区块整个替换掉。点别处、改了选区就退出。
 * 多选时 Esc 先把多选清掉（同 WP 的「清除所选内容」）。
 */
import type { Node, ResolvedPos } from "prosemirror-model";
import {
  NodeSelection,
  Plugin,
  PluginKey,
  Selection,
  TextSelection,
  type Command,
  type EditorState,
  type Transaction,
} from "prosemirror-state";
import { nodeName } from "../schema/schema";
import { blockRange, blockTarget, isFreeContainer, removeBlocks } from "./blocks";
import { isSharedNavigation } from "./navigation-menu";

export const navigationKey = new PluginKey<boolean>("npe-navigation");

/** 在不在导航模式。 */
export function isNavigationMode(state: EditorState): boolean {
  return navigationKey.getState(state) === true;
}

/** 可进入的区块容器。列表项首段只是文字载体，不占一个导航层级。 */
function isBlockParent(node: Node): boolean {
  return (
    isFreeContainer(node.type) ||
    node.type.name === nodeName("core/columns") ||
    node.type.name === nodeName("core/buttons") ||
    node.type.name === nodeName("core/navigation") ||
    node.type.name === nodeName("core/navigation-submenu") ||
    node.type.name === nodeName("core/list") ||
    node.type.name === nodeName("core/list-item")
  );
}

function select(tr: Transaction, pos: number): Transaction {
  return tr.setSelection(NodeSelection.create(tr.doc, pos)).setMeta(navigationKey, true);
}

/** 当前整块选中的区块的位置信息。 */
function selected(state: EditorState): { $pos: ResolvedPos; node: Node } | null {
  const { selection } = state;
  if (!(selection instanceof NodeSelection)) return null;
  return { $pos: selection.$from, node: selection.node };
}

/** Esc：进导航模式（多选时先清掉多选）；已在导航模式里再按一次回到编辑。 */
export const enterNavigationMode: Command = (state, dispatch) => {
  if (isNavigationMode(state)) return exitNavigationMode(state, dispatch);
  const range = blockRange(state);
  if (range) {
    dispatch?.(state.tr.setSelection(Selection.near(state.doc.resolve(state.selection.from))));
    return true;
  }
  const target = blockTarget(state);
  if (!target || !NodeSelection.isSelectable(target.node)) return false;
  dispatch?.(select(state.tr, target.pos).scrollIntoView());
  return true;
};

/** 回车 / 再按 Esc：退出导航模式，光标放进区块开头（原子区块保持整块选中）。 */
export const exitNavigationMode: Command = (state, dispatch) => {
  if (!isNavigationMode(state)) return false;
  const current = selected(state);
  if (dispatch) {
    const tr = state.tr.setMeta(navigationKey, false);
    if (current && (current.node.inlineContent || !current.node.isAtom)) {
      const inside = Selection.findFrom(state.doc.resolve(current.$pos.pos + 1), 1, true);
      if (inside instanceof TextSelection && inside.from < current.$pos.pos + current.node.nodeSize)
        tr.setSelection(inside);
    }
    dispatch(tr.scrollIntoView());
  }
  return true;
};

/** ↑ / ↓：同级前后的区块；到头了往外一层（父级的前后一个）。 */
export function selectSiblingBlock(dir: -1 | 1): Command {
  return (state, dispatch) => {
    if (!isNavigationMode(state)) return false;
    const current = selected(state);
    if (!current) return false;
    let $pos = current.$pos;
    for (;;) {
      const index = $pos.index();
      const parent = $pos.parent;
      const next = index + dir;
      const first = [nodeName("core/list-item"), nodeName("core/navigation-submenu")].includes(
        parent.type.name,
      )
        ? 1
        : 0;
      if (next >= first && next < parent.childCount) {
        let pos = $pos.start();
        for (let i = 0; i < next; i++) pos += parent.child(i).nodeSize;
        if (!NodeSelection.isSelectable(parent.child(next))) return true;
        dispatch?.(select(state.tr, pos).scrollIntoView());
        return true;
      }
      if ($pos.depth === 0) return true;
      $pos = state.doc.resolve($pos.before());
    }
  };
}

/** ←：父级区块。 */
export const selectParentBlock: Command = (state, dispatch) => {
  if (!isNavigationMode(state)) return false;
  const current = selected(state);
  if (!current || current.$pos.depth === 0) return true;
  let depth = current.$pos.depth;
  // 找到最近可独立选择的父区块。
  while (depth > 0 && !isBlockParent(current.$pos.node(depth - 1))) depth--;
  if (depth === 0) return true;
  dispatch?.(select(state.tr, current.$pos.before(depth)).scrollIntoView());
  return true;
};

/** →：第一个子区块。 */
export const selectFirstChildBlock: Command = (state, dispatch) => {
  if (!isNavigationMode(state)) return false;
  const current = selected(state);
  if (!current) return false;
  const { node } = current;
  if (isSharedNavigation(node)) return true;
  if (node.isTextblock || node.isAtom || node.childCount === 0 || !isBlockParent(node)) return true;
  const first = [nodeName("core/list-item"), nodeName("core/navigation-submenu")].includes(
    node.type.name,
  )
    ? 1
    : 0;
  const child = node.maybeChild(first);
  if (!child) return true;
  if (!NodeSelection.isSelectable(child)) return true;
  const offset = first ? node.firstChild!.nodeSize : 0;
  dispatch?.(select(state.tr, current.$pos.pos + 1 + offset).scrollIntoView());
  return true;
};

/** Backspace / Delete：删掉整块。 */
export const removeSelectedBlock: Command = (state, dispatch) => {
  if (!isNavigationMode(state)) return false;
  return removeBlocks(state, dispatch);
};

/** 导航模式的插件：状态、按键（打字不替换整块）、画布上的 class。 */
export function navigationPlugin(): Plugin<boolean> {
  return new Plugin<boolean>({
    key: navigationKey,
    state: {
      init: () => false,
      apply(tr, value, _old, next) {
        const meta = tr.getMeta(navigationKey) as boolean | undefined;
        if (meta !== undefined) return meta && next.selection instanceof NodeSelection;
        // 选区不再是整块（点进了文字、按了方向键）就退出；删掉整块后新选区还是整块，继续留在导航模式
        return value && next.selection instanceof NodeSelection;
      },
    },
    props: {
      attributes: (state): Record<string, string> =>
        isNavigationMode(state) ? { class: "is-navigation-mode" } : {},
      handleKeyDown(view, event) {
        if (!isNavigationMode(view.state)) return false;
        if (event.ctrlKey || event.metaKey || event.altKey) return false;
        // 字符键：不让它把整块替换掉（WP 的导航模式也不能打字）
        if (event.key.length === 1) {
          event.preventDefault();
          return true;
        }
        return false;
      },
    },
  });
}
