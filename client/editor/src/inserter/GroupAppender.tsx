/** 由组内装饰发起的快速插入器；每次事务按稳定 ID 重新定位。 */
import { useEffect, useState } from "preact/hooks";
import {
  GROUP_APPEND_EVENT,
  groupInsertAt,
  type GroupAppendRequest,
} from "../canvas/group-appender";
import { QuickInserter } from "./QuickInserter";
import { useEditorState, type EditorStore } from "../ui/store";

export function GroupAppender({
  store,
  onBrowseAll,
  announce,
}: {
  readonly store: EditorStore;
  readonly onBrowseAll: (at: number, parentId: string) => void;
  readonly announce: (text: string) => void;
}) {
  useEditorState(store);
  const { view } = store.canvas;
  const [request, setRequest] = useState<GroupAppendRequest | null>(null);
  useEffect(() => {
    const open = (event: Event) => {
      const detail = (event as CustomEvent<GroupAppendRequest>).detail;
      if (groupInsertAt(view, detail.id) == null) return;
      event.preventDefault();
      setRequest(detail);
    };
    view.dom.addEventListener(GROUP_APPEND_EVENT, open);
    return () => view.dom.removeEventListener(GROUP_APPEND_EVENT, open);
  }, [view]);
  const at = request ? groupInsertAt(view, request.id) : null;
  const button = request
    ? view.dom.contains(request.button) ? request.button : [...view.dom.querySelectorAll<HTMLButtonElement>("[data-group-appender]")].find(
        (item) => item.dataset.groupAppender === request.id,
      )
    : undefined;
  useEffect(() => {
    if (request && (at == null || !button?.isConnected)) setRequest(null);
    if (!request) return;
    button?.setAttribute("aria-expanded", "true");
    return () => button?.setAttribute("aria-expanded", "false");
  }, [request, at, button]);
  if (!request || at == null || !button?.isConnected) return null;
  return (
    <QuickInserter
      key={request.id}
      store={store}
      at={at}
      anchor={button ?? null}
      announce={announce}
      onClose={() => setRequest(null)}
      onBrowseAll={() => {
        const current = groupInsertAt(view, request.id);
        if (current != null) onBrowseAll(current, request.id);
        setRequest(null);
      }}
    />
  );
}
