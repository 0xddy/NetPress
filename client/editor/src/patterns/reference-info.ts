import { useLayoutEffect, useState } from "preact/hooks";
import type { EditorStore } from "../ui/store";
import { findPattern, type PatternReferenceInfo } from "./service";

/** 从目录或编辑上下文读取原件；过期的回包不能更新当前选区。 */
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
    if (ref <= 0) return;
    const unsubscribe = patterns.subscribe(changed => { if (changed === undefined || changed === ref) resolve(); });
    if (!patterns.loaded()) void patterns.list().catch(() => {});
    return () => { active = false; unsubscribe(); };
  }, [patterns, ref]);
  return result?.ref === ref ? result.info : undefined;
}
