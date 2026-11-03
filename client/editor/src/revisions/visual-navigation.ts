import { createContext } from "preact";
import { useEffect, useState } from "preact/hooks";

/** 文章侧栏与编辑器共用同一层历史记录，拖动滑块只替换当前刻度。 */
export const OpenVisualRevisions = createContext<() => void>(() => {});

function revisionUrl(selection: string | null) {
  const url = new URL(window.location.href);
  if (selection === null) url.searchParams.delete("revision");
  else url.searchParams.set("revision", selection);
  return url;
}

export function useRevisionNavigation(enabled: boolean) {
  const read = () => (enabled ? new URL(window.location.href).searchParams.get("revision") : null);
  const [selection, setSelection] = useState(read);
  useEffect(() => {
    if (!enabled) {
      setSelection(null);
      return;
    }
    const editorUrl = revisionUrl(null).href;
    const sync = (event: Event) => {
      const traversal = (event as CustomEvent<PopStateEvent>).detail;
      if (traversal.state?.npRevisionEditor === editorUrl && revisionUrl(null).href === editorUrl) {
        event.preventDefault();
        setSelection(read());
      }
    };
    setSelection(read());
    window.addEventListener("np:app-popstate", sync);
    return () => window.removeEventListener("np:app-popstate", sync);
  }, [enabled]);

  return {
    selection,
    open() {
      if (!enabled || selection !== null) return;
      const state = { ...history.state, npRevisionEditor: revisionUrl(null).href };
      history.replaceState(state, "");
      history.pushState({ ...state, npVisualRevision: true }, "", revisionUrl("latest"));
      setSelection("latest");
    },
    select(id: number) {
      history.replaceState(history.state, "", revisionUrl(String(id)));
      setSelection(String(id));
    },
    exit() {
      if (history.state?.npVisualRevision) history.back();
      else {
        history.replaceState(history.state, "", revisionUrl(null));
        setSelection(null);
      }
    },
    restoredUrl: () => revisionUrl(null).href,
  };
}
