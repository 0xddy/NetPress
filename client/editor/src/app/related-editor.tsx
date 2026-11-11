import { __ } from "@netpress/editor-sdk";
import { createContext } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "./components/Button";

type OpenRelatedEditor = (url: string, trigger: HTMLElement) => void;

export const RelatedEditorContext = createContext<OpenRelatedEditor | null>(null);

const frameParameter = "np-related-editor";
const allowedEditor = /^\/admin\/(?:content\/[a-z][a-z0-9_-]*\/[1-9][0-9]*|(?:site-editor|themes\/[a-z0-9_-]+\/design)\/templates\/edit)\/?$/;

export function relatedEditorUrl(value: string | null | undefined): string | null {
  if (!value) return null;
  try {
    const current = new URL(window.location.href);
    const target = new URL(value, current);
    if (target.origin !== current.origin || target.username || target.password ||
      !allowedEditor.test(target.pathname)) return null;
    if (target.pathname.replace(/\/$/, "") === current.pathname.replace(/\/$/, "") &&
      target.searchParams.get("path") === current.searchParams.get("path")) return null;
    return target.pathname + target.search;
  } catch {
    return null;
  }
}

export function isRelatedEditorFrame(): boolean {
  return window.parent !== window && new URLSearchParams(window.location.search).get(frameParameter) === "1";
}

/** 目的地完整使用已授权的编辑页。来源编辑器保持挂载，保留选区、草稿与撤销记录。 */
export function useRelatedEditor() {
  const [url, setUrl] = useState<string | null>(null);
  const frame = useRef<HTMLIFrameElement>(null);
  const trigger = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (url || !trigger.current) return;
    const opener = trigger.current;
    trigger.current = null;
    if (opener.isConnected) opener.focus({ preventScroll: true });
  }, [url]);

  const hasUnsavedChanges = () => {
    try {
      const child = frame.current?.contentDocument?.defaultView;
      return child?.dispatchEvent(new Event("beforeunload", { cancelable: true })) === false;
    } catch {
      return false;
    }
  };
  return {
    url,
    frame,
    hasUnsavedChanges,
    open(value: string, opener: HTMLElement) {
      const target = relatedEditorUrl(value);
      if (!target || url) return;
      trigger.current = opener;
      const frameUrl = new URL(target, window.location.href);
      frameUrl.searchParams.set(frameParameter, "1");
      setUrl(frameUrl.pathname + frameUrl.search);
    },
    back() {
      if (hasUnsavedChanges() && !window.confirm(__("Navigation.DiscardDestinationChanges"))) return;
      setUrl(null);
    },
  };
}

export function RelatedEditorFrame({
  editor,
}: {
  readonly editor: ReturnType<typeof useRelatedEditor>;
}) {
  const toolbar = useRef<HTMLElement>(null);
  useLayoutEffect(() => {
    toolbar.current?.querySelector("button")?.focus();
  }, []);
  if (!editor.url) return null;
  const title = editor.url.startsWith("/admin/site-editor/templates/edit") ? __("TemplateEditorPage.EditTemplate") : __("Navigation.EditDestination");
  return (
    <section class="npe-related-editor" aria-label={title} data-np-related-editor>
      <header ref={toolbar} class="npe-related-editor__header">
        <Button variant="secondary" icon="chevron-left" size="compact" onClick={editor.back}>
          {__("Navigation.Back")}
        </Button>
      </header>
      <iframe ref={editor.frame} src={editor.url} title={title} />
    </section>
  );
}
