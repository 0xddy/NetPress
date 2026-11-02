import { useEffect, useState } from "preact/hooks";
import type { EditorStore } from "../../ui/store";
import { blockGlobals } from "../block-global";

/** 订阅待保存的区块全局样式。 */
export function useBlockGlobals(store: EditorStore) {
  const globals = blockGlobals(store);
  const [, setTick] = useState(0);
  useEffect(() => globals.subscribe(() => setTick((tick) => tick + 1)), [globals]);
  return globals;
}
