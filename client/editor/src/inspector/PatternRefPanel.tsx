/** 同步样板侧栏；列表外的原件通过编辑上下文识别，确认分离时重新读取。 */
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Node } from "prosemirror-model";
import { Button } from "../app/components/Button";
import { QuerySection } from "./query/QueryPanel";
import { canDetachPattern, DetachPatternDialog } from "../patterns/DetachPatternDialog";
import { findPattern, patternEditUrl, type PatternReferenceInfo } from "../patterns/service";
import { findById } from "../serialize/ids";
import type { BlockDefinition } from "../schema/definitions";
import type { EditorStore } from "../ui/store";

/** 订阅真实样板条目，异步列表回包不能更新已经卸载的界面。 */
export function usePatternInfo(store: EditorStore, ref: number): PatternReferenceInfo | undefined {
  const { patterns } = store.canvas;
  const [result, setResult] = useState<{ ref: number; info: PatternReferenceInfo }>();
  useLayoutEffect(() => {
    let active = true;
    let sequence = 0;
    function resolve() {
      const requested = ++sequence;
      const listed = findPattern(patterns.loaded(), ref);
      setResult(listed ? { ref, info: listed } : undefined);
      if (ref > 0 && !listed) void patterns.reference(ref).then(info => {
        if (active && sequence === requested) setResult({ ref, info });
      }, () => {});
    }
    resolve();
    const unsubscribe = patterns.subscribe(changed => { if (changed === undefined || changed === ref) resolve(); });
    if (ref > 0 && !patterns.loaded()) void patterns.list().catch(() => {});
    return () => { active = false; unsubscribe(); };
  }, [patterns, ref]);
  return result?.ref === ref ? result.info : undefined;
}
export function PatternRefPanel({ store, node, prefix, announce }: {
  readonly store: EditorStore; readonly node: Node; readonly definition: BlockDefinition;
  readonly prefix: string; readonly announce: (text: string) => void;
}) {
  const ref: unknown = node.attrs.ref;
  const pattern = usePatternInfo(store, typeof ref === "number" ? ref : 0);
  const [confirming, setConfirming] = useState(false);
  const opener = useRef<HTMLElement | null>(null);
  const { view } = store.canvas;
  const target = findById(view.state.doc, String(node.attrs.id));
  const enabled = pattern?.canEdit === true && !!target && target.node === node && canDetachPattern(store, target.pos)
    && typeof ref === "number" && Number.isInteger(ref) && ref > 0;
  useLayoutEffect(() => { setConfirming(false); }, [store, node.attrs.id, ref]);
  return <QuerySection menu={[]} title={__("Cover.Settings")}>
    <p id={`${prefix}-pattern-name`}>{pattern?.title ?? __("PatternsPanel.Synced")}</p>
    {pattern?.canEdit === true && typeof ref === "number" && <Button variant="link" href={patternEditUrl(ref)} target="_blank">{__("Segments.EditOriginalPattern")}</Button>}
    {pattern?.canEdit === true && <Button variant="secondary" label={__("Segments.Detach")} disabled={!enabled} onClick={event => {
      opener.current = event.currentTarget;
      setConfirming(true);
    }}>{__("Segments.Detach")}</Button>}
    {confirming && target && typeof ref === "number" && <DetachPatternDialog key={`${String(node.attrs.id)}:${ref}`}
      store={store} id={node.attrs.id} ref={ref} pos={target.pos} announce={announce} opener={opener.current} onClose={() => setConfirming(false)} />}
  </QuerySection>;
}
