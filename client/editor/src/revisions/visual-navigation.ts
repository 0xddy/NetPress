import { createContext } from "preact";
import { useEffect, useState } from "preact/hooks";

/** 文章侧栏与编辑器共用同一层历史记录，拖动滑块只替换当前刻度。 */
export const OpenVisualRevisions = createContext<() => void>(() => {});

function revisionUrl(selection: string | null, part: string | null, entity: string | null = null) {
  const url = new URL(window.location.href);
  if (selection === null) url.searchParams.delete("revision");
  else url.searchParams.set("revision", selection);
  if (selection === null || part === null) url.searchParams.delete("revisionPart");
  else url.searchParams.set("revisionPart", part);
  if (selection === null || entity === null) url.searchParams.delete("revisionEntity");
  else url.searchParams.set("revisionEntity", entity);
  return url;
}

export function useRevisionNavigation(enabled: boolean) {
  const read = () => {
    const query = new URL(window.location.href).searchParams;
    const selection = enabled ? query.get("revision") : null;
    return {
      selection,
      part: selection === null ? null : query.get("revisionPart"),
      entity: selection === null ? null : query.get("revisionEntity"),
    };
  };
  const [target, setTarget] = useState(read);
  useEffect(() => {
    if (!enabled) {
      setTarget({ selection: null, part: null, entity: null });
      return;
    }
    const editorUrl = revisionUrl(null, null).href;
    const sync = (event: Event) => {
      const traversal = (event as CustomEvent<PopStateEvent>).detail;
      if (traversal.state?.npRevisionEditor === editorUrl && revisionUrl(null, null).href === editorUrl) {
        event.preventDefault();
        setTarget(read());
      }
    };
    setTarget(read());
    window.addEventListener("np:app-popstate", sync);
    return () => window.removeEventListener("np:app-popstate", sync);
  }, [enabled]);

  return {
    ...target,
    open(part: string | null = null, selection = "latest") {
      if (!enabled || target.selection !== null) return;
      const state = { ...history.state, npRevisionEditor: revisionUrl(null, null).href };
      history.replaceState(state, "");
      history.pushState({ ...state, npVisualRevision: true }, "", revisionUrl(selection, part));
      setTarget({ selection, part, entity: null });
    },
    select(id: number, entityId?: number | null) {
      const entity = entityId === undefined ? target.entity : entityId === null ? null : String(entityId);
      history.replaceState(history.state, "", revisionUrl(String(id), target.part, entity));
      setTarget({ ...target, selection: String(id), entity });
    },
    exit() {
      if (history.state?.npVisualRevision) history.back();
      else {
        history.replaceState(history.state, "", revisionUrl(null, null));
        setTarget({ selection: null, part: null, entity: null });
      }
    },
    restoredUrl: () => revisionUrl(null, null).href,
  };
}
