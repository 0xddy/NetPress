import { useEffect, useState } from "preact/hooks";
import type { EditorStore } from "../../ui/store";
import { separatorGlobals } from "../separator-global";

/** 订阅待保存的分隔符全局样式。 */
export function useSeparatorGlobals(store: EditorStore) {
  const globals = separatorGlobals(store);
  const [, setTick] = useState(0);
  useEffect(() => globals.subscribe(() => setTick((tick) => tick + 1)), [globals]);
  return globals;
}
