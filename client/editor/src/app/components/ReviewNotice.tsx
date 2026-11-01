/** 正式保存的诊断独立于正在编辑的文档；只导航，不把服务端正文写回画布。 */
import { __, type Block } from "@netpress/editor-sdk";
import { useMemo } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { definitionOf, selectBlockAt } from "../../canvas/blocks";
import type { Codec } from "../../serialize/json";
import { useEditorState } from "../../ui/store";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";
import { Button } from "./Button";

/** 递归保留服务端层级位置，缺少 ID 时也能让作者辨认原区块。 */
function savedBlocks(blocks: readonly Block[]) {
  const entries: { block: Block; path: string }[] = [];
  const counts = new Map<string, number>();
  const visit = (children: readonly Block[], parent = "") => {
    children.forEach((block, index) => {
      const path = parent ? `${parent}.${index + 1}` : String(index + 1);
      counts.set(block.id, (counts.get(block.id) ?? 0) + 1);
      if (block.needsReview === true) entries.push({ block, path });
      visit(block.children ?? [], path);
    });
  };
  visit(blocks);
  return { entries, counts };
}

/** 重复 ID 显式记为不可定位，包含类型不同但 ID 相同的区块。 */
function liveBlocks(doc: Node, codec: Codec) {
  const targets = new Map<string, { pos: number; type: string } | null>();
  doc.descendants((node, pos) => {
    const id: unknown = node.attrs.id;
    if (typeof id !== "string" || !id) return;
    targets.set(
      id,
      targets.has(id)
        ? null
        : {
            pos,
            type: definitionOf(codec, node.type)?.name ?? node.attrs.type,
          },
    );
  });
  return targets;
}

/** 上次正式保存留下的待检查区块。 */
export function ReviewNotice() {
  const app = useApp();
  const post = usePost(app.post);
  const ui = useUi(app.ui);
  const { doc } = useEditorState(app.store);
  const { codec, view } = app.store.canvas;
  const { entries, counts } = useMemo(
    () => savedBlocks(post.record.body.blocks),
    [post.record.body],
  );
  const targets = useMemo(
    () => (entries.length ? liveBlocks(doc, codec) : new Map()),
    [doc, codec, entries],
  );
  if (!entries.length) return null;

  // 两边都必须只有一个同 ID 的真实区块；不能用原索引推测编辑后的节点。
  const locate = (block: Block): number | null => {
    if (!block.id || counts.get(block.id) !== 1) return null;
    const target = (view.state.doc === doc ? targets : liveBlocks(view.state.doc, codec)).get(
      block.id,
    );
    return target?.type === block.type ? target.pos : null;
  };
  return (
    <div class="npe-notice npe-notice--warning npe-review-notice" role="status">
      <div class="npe-notice__text">
        <strong>{__("ReviewNotice.Title")}</strong>
        <p>{__("ReviewNotice.Description")}</p>
        <ul>
          {entries.map(({ block, path }) => {
            const label = `${path} · ${block.name || codec.definitions.get(block.type)?.title || block.type}`;
            return (
              <li key={path}>
                {ui.mode !== "visual" ? (
                  <span>{label}</span>
                ) : locate(block) === null ? (
                  <span>
                    {label} — {__("ReviewNotice.Unavailable")}
                  </span>
                ) : (
                  <Button
                    variant="link"
                    onClick={() => {
                      // 点击时重新定位，避免渲染后文档变化导致选错区块。
                      if (view.isDestroyed || app.ui.get().mode !== "visual") return;
                      const pos = locate(block);
                      if (pos === null) return;
                      selectBlockAt(pos)(view.state, view.dispatch);
                      view.focus();
                    }}
                  >
                    {label}
                  </Button>
                )}
              </li>
            );
          })}
        </ul>
      </div>
    </div>
  );
}
