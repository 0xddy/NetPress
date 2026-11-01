/** WordPress 区块菜单的样式操作，剪贴板使用 NetPress 的正文序列化格式。 */
import { __, sprintf } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { MenuGroup } from "../app/components/DropdownMenu";
import { definitionOf } from "../canvas/blocks";
import { canCopyBlockStyles, pasteBlockStyles, type StyleTarget } from "../canvas/styles";
import { parseBlockClipboard } from "../serialize/clipboard";
import { blockOf } from "../serialize/json";
import type { EditorStore } from "../ui/store";

type Notice = (text: string) => void;

/** 复制完整区块树，粘贴样式时再按双方能力筛选；成功后保持原菜单。 */
export async function copyStyles(
  store: EditorStore,
  targets: readonly StyleTarget[],
  notify: Notice,
): Promise<void> {
  const blocks = targets.map(({ node }) => blockOf(store.canvas.codec, node));
  try {
    await navigator.clipboard.writeText(JSON.stringify({ v: 1, blocks }));
    notify(__("样式已复制到剪贴板。"));
  } catch {
    // WordPress 的复制失败不发成功通知；权限错误由浏览器处理。
  }
}

/** 剪贴板读取期间即使选择或位置改变，也只更新原先选择的稳定 ID。 */
export async function pasteStyles(
  store: EditorStore,
  targets: readonly StyleTarget[],
  notify: Notice,
): Promise<void> {
  if (!targets.length) return;
  if (!navigator.clipboard) {
    notify(__("无法粘贴样式。此功能仅在支持 HTTPS 的站点上可用。"));
    return;
  }
  let text: string;
  try {
    text = await navigator.clipboard.readText();
  } catch {
    notify(__("无法粘贴样式。请先允许浏览器剪贴板权限，然后再继续。"));
    return;
  }
  const tree = parseBlockClipboard(text);
  if (!tree?.blocks.length) {
    notify(__("无法粘贴样式。在复制的内容中找不到区块样式。"));
    return;
  }
  const { view, codec } = store.canvas;
  const before = view.state.doc;
  if (
    !pasteBlockStyles(
      codec,
      targets.map(({ id }) => id),
      tree.blocks,
    )(view.state, view.dispatch)
  )
    return;
  if (view.state.doc !== before)
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
  notify(
    targets.length === 1
      ? sprintf(
          __("粘贴样式到 {0}。"),
          definitionOf(codec, targets[0]!.node.type)?.title ?? __("区块"),
        )
      : sprintf(__("粘贴样式到 {0} 区块。"), targets.length),
  );
}

/** 单选和多选使用同一组无图标菜单项；连续粘贴不关闭菜单。 */
export function styleMenu(
  store: EditorStore,
  targets: readonly StyleTarget[],
  notify: Notice,
): MenuGroup {
  return {
    items: canCopyBlockStyles(
      store.canvas.codec,
      targets.map(({ node }) => node),
    )
      ? [
          {
            id: "copy-styles",
            label: __("复制样式"),
            closeOnSelect: false,
            onSelect: () => void copyStyles(store, targets, notify),
          },
          {
            id: "paste-styles",
            label: __("粘贴样式"),
            closeOnSelect: false,
            onSelect: () => void pasteStyles(store, targets, notify),
          },
        ]
      : [],
  };
}
