import { __ } from "@netpress/editor-sdk";
import { createContext } from "preact";
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "./components/Button";
import { isRelatedPatternOpen, openRelatedPattern, relatedPatternPath } from "./related-patterns";

type OpenRelatedEditor = (url: string, trigger: HTMLElement, onReturn?: () => void) => void;

export const RelatedEditorContext = createContext<OpenRelatedEditor | null>(null);

const frameParameter = "np-related-editor";
const contentEditorPath = /^\/admin\/(?:(?:posts|pages|patterns)|content\/[a-z][a-z0-9_-]*)\/[1-9][0-9]*\/?$/;
const templateEditorPath = /^\/admin\/(?:site-editor\/templates|templates|themes\/[a-z0-9_-]+\/design\/templates)\/edit\/?$/;
const toolbarSelector = ".npe-header__back.is-workspace-back > button";

export function relatedEditorUrl(value: string | null | undefined): string | null {
  if (!value) return null;
  try {
    const current = new URL(window.location.href);
    const target = new URL(value, current);
    if (target.origin !== current.origin || target.username || target.password ||
      (!contentEditorPath.test(target.pathname) && !templateEditorPath.test(target.pathname))) return null;
    const pattern = relatedPatternPath(target);
    if (pattern && isRelatedPatternOpen(pattern)) return null;
    for (let frame: Window = window; ; frame = frame.parent) {
      const location = new URL(frame.location.href);
      if (target.pathname.replace(/\/$/, "") === location.pathname.replace(/\/$/, "") &&
        target.searchParams.get("path") === location.searchParams.get("path")) return null;
      if (frame.parent === frame || !location.searchParams.has(frameParameter)) break;
    }
    return target.pathname + target.search;
  } catch {
    return null;
  }
}

export function isRelatedEditorFrame(): boolean {
  return window.frameElement?.parentElement?.hasAttribute("data-np-related-editor") === true &&
    new URLSearchParams(window.location.search).get(frameParameter) === "1";
}

function setRelatedFrameReady(host: Element | null, ready: boolean): void {
  const header = host?.querySelector<HTMLElement>(":scope > .npe-related-editor__header");
  if (header) header.hidden = ready;
  host?.classList.toggle("has-editor-back", ready);
}

/** 模板加载后用画布顶栏返回，加载时保留外层返回入口。 */
export function useRelatedTemplateBack(): (() => void) | undefined {
  const host = templateEditorPath.test(window.location.pathname) && isRelatedEditorFrame()
    ? window.frameElement?.parentElement ?? null : null;
  const back = host?.querySelector<HTMLButtonElement>(":scope > .npe-related-editor__header button");
  useLayoutEffect(() => {
    if (!back) return;
    setRelatedFrameReady(host, true);
    document.querySelector<HTMLElement>(toolbarSelector)?.focus({ preventScroll: true });
    return () => setRelatedFrameReady(host, false);
  }, [host, back]);
  return back ? () => back.click() : undefined;
}

/** 目的地完整使用已授权的编辑页。来源编辑器保持挂载，保留选区、草稿与撤销记录。 */
export function useRelatedEditor() {
  const [url, setUrl] = useState<string | null>(null);
  const frame = useRef<HTMLIFrameElement>(null);
  const trigger = useRef<HTMLElement | null>(null);
  const returnAction = useRef<(() => void) | undefined>(undefined);
  useLayoutEffect(() => {
    if (url || !trigger.current) return;
    const opener = trigger.current;
    trigger.current = null;
    if (opener.isConnected) opener.focus({ preventScroll: true });
    const onReturn = returnAction.current;
    returnAction.current = undefined;
    onReturn?.();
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
    open(value: string, opener: HTMLElement, onReturn?: () => void) {
      const target = relatedEditorUrl(value);
      if (!target || url) return;
      const frameUrl = new URL(target, window.location.href);
      const pattern = relatedPatternPath(frameUrl);
      if (pattern) { openRelatedPattern(pattern, opener); return; }
      trigger.current = opener;
      returnAction.current = onReturn;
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
  const isTemplate = templateEditorPath.test(new URL(editor.url, window.location.href).pathname);
  const title = isTemplate ? __("TemplateEditorPage.EditTemplate") : __("Navigation.EditDestination");
  return (
    <section class="npe-related-editor" aria-label={title} data-np-related-editor>
      <header ref={toolbar} class="npe-related-editor__header">
        <Button variant="secondary" icon="chevron-left" size="compact" onClick={editor.back}>
          {__("Navigation.Back")}
        </Button>
      </header>
      <iframe ref={editor.frame} src={editor.url} title={title} onLoad={(event) => {
        const frame = event.currentTarget;
        if (isTemplate && !frame.contentDocument?.querySelector(toolbarSelector)) setRelatedFrameReady(frame.parentElement, false);
      }} />
    </section>
  );
}
