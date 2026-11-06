/** 同步样板侧栏；实际名称来自已加载列表，正文仅在确认拆分后读取。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { QuerySection } from "./query/QueryPanel";
import { canDetachPattern, DetachPatternDialog } from "../patterns/DetachPatternDialog";
import { findPattern, patternEditUrl, type PatternInfo } from "../patterns/service";
import { findById } from "../serialize/ids";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";

/** 订阅真实样板条目，异步列表回包不能更新已经卸载的界面。 */
export function usePatternInfo(store: EditorStore, ref: number): PatternInfo | undefined {
  const { patterns } = store.canvas;
  const [list, setList] = useState(patterns.loaded());
  useLayoutEffect(() => {
    let active = true;
    setList(patterns.loaded());
    const unsubscribe = patterns.subscribe(() => { if (active) setList(patterns.loaded()); });
    if (!patterns.loaded()) void patterns.list().then(value => { if (active) setList(value); }, () => {});
    return () => { active = false; unsubscribe(); };
  }, [patterns]);
  return findPattern(list, ref);
}

export function PatternRefPanel({ store, node, prefix, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly announce: (text: string) => void;
}) {
  const ref: unknown = node.attrs.ref;
  const pattern = usePatternInfo(store, typeof ref === "number" ? ref : 0);
  const [confirming, setConfirming] = useState(false);
  const { view } = store.canvas;
  const target = findById(view.state.doc, String(node.attrs.id));
  const enabled = !!target && target.node === node && canDetachPattern(store, target.pos)
    && typeof ref === "number" && Number.isInteger(ref) && ref > 0;
  useLayoutEffect(() => { setConfirming(false); }, [store, node.attrs.id, ref]);
  return <QuerySection menu={[]} title={__("Cover.Settings")}>
    <p id={`${prefix}-pattern-name`}>{pattern?.title ?? __("PatternsPanel.Synced")}</p>
    {pattern?.canEdit === true && typeof ref === "number" && <Button variant="link" href={patternEditUrl(ref)} target="_blank">{__("Segments.EditOriginalPattern")}</Button>}
    <Button variant="secondary" label={__("Segments.Detach")} disabled={!enabled} onClick={() => setConfirming(true)}>{__("Segments.Detach")}</Button>
    {confirming && enabled && target && typeof ref === "number" && <DetachPatternDialog key={`${String(node.attrs.id)}:${ref}`}
      store={store} id={node.attrs.id} ref={ref} pos={target.pos} announce={announce} onClose={() => setConfirming(false)} />}
  </QuerySection>;
}
