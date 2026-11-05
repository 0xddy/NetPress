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
  events.dispatchEvent(new Event(RSS_STATE_EVENT));
}
export function useRssEditing(events: EventTarget, id: string, empty: boolean) {
  const [, tick] = useState(0);
  useLayoutEffect(() => {
    const update = () => tick((value) => value + 1);
    events.addEventListener(RSS_STATE_EVENT, update);
    return () => events.removeEventListener(RSS_STATE_EVENT, update);
  }, [events]);
  return states.get(events)?.get(id) ?? empty;
}
