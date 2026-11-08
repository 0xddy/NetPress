/** RSS 临时编辑态仅存画布事件总线，绝不写入正文或历史。 */
import { useLayoutEffect, useState } from "preact/hooks";
const states = new WeakMap<EventTarget, Map<string, boolean>>();
export const RSS_EDIT_EVENT = "npe:rss-edit";
const RSS_STATE_EVENT = "npe:rss-state";
export function setRssEditing(events: EventTarget, id: string, editing: boolean | null) {
  let items = states.get(events);
  if (!items) {
    items = new Map();
    states.set(events, items);
  }
  if (editing === null) items.delete(id);
  else items.set(id, editing);
  events.dispatchEvent(new CustomEvent(RSS_STATE_EVENT, { detail: id }));
}
export function useRssEditing(events: EventTarget, id: string, empty: boolean, enabled = true) {
  const [, tick] = useState(0);
  useLayoutEffect(() => {
    if (!enabled) return;
    const update = (event: Event) => {
      if ((event as CustomEvent<string>).detail === id) tick((value) => value + 1);
    };
    events.addEventListener(RSS_STATE_EVENT, update);
    return () => events.removeEventListener(RSS_STATE_EVENT, update);
  }, [events, id, enabled]);
  return enabled && (states.get(events)?.get(id) ?? empty);
}
