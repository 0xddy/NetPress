/**
 * 界面层取某个区块的编辑模块：没取过就去取，取回来（或失败）时重画。检查器的 inspector 插槽与工具栏的 toolbar 插槽共用。
 */
import type { BlockEditorDefinition } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";

/** 当前区块的编辑模块；没有宿主、没有模块、还没取回来都给 undefined。 */
export function useModule(
  store: EditorStore,
  definition: BlockDefinition | undefined,
): BlockEditorDefinition | undefined {
  const plugins = store.canvas.plugins;
  const name = definition?.name;
  const [, tick] = useState(0);
  // layout effect：订阅要赶在模块取回来的通知之前（节点视图已经在取了）
  useLayoutEffect(() => {
    if (!plugins || !definition || !definition.editor) return;
    if (!plugins.modules.settled(definition.name)) void plugins.modules.load(definition);
    return plugins.modules.subscribe((loaded) => {
      if (loaded === definition.name) tick((n) => n + 1);
    });
  }, [plugins, definition]);
  return plugins && name ? plugins.modules.get(name) : undefined;
}
