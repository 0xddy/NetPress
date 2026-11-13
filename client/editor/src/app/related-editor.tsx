import { __ } from "@netpress/editor-sdk";
import { createContext } from "preact";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { Button } from "./components/Button";

type OpenRelatedEditor = (url: string, trigger: HTMLElement) => void;

export const RelatedEditorContext = createContext<OpenRelatedEditor | null>(null);

const frameParameter = "np-related-editor";
const allowedEditor = /^\/admin\/(?:content\/[a-z][a-z0-9_-]*\/[1-9][0-9]*|(?:site-editor|themes\/[a-z0-9_-]+\/design)\/templates\/edit)\/?$/;
const patternEditor = /^\/admin\/content\/pattern\/[1-9][0-9]*\/?$/;
const patternReady = "npe:related-pattern-ready";
const patternBack = "npe:related-pattern-back";

export function relatedEditorUrl(value: string | null | undefined): string | null {
  if (!value) return null;
  try {
    const current = new URL(window.location.href);
    const target = new URL(value, current);
    if (target.origin !== current.origin || target.username || target.password ||
      !allowedEditor.test(target.pathname)) return null;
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

function signalParent(name: string) {
  window.parent.dispatchEvent(new CustomEvent(name, { detail: window }));
}

/** 编辑原件时把返回入口放在实际画布的顶栏。加载失败仍可通过父层返回。 */
export function useRelatedPatternBack(enabled: boolean): (() => void) | undefined {
  useEffect(() => { if (enabled) signalParent(patternReady); }, [enabled]);
  const back = useCallback(() => signalParent(patternBack), []);
  return enabled ? back : undefined;
}

/** 目的地完整使用已授权的编辑页。来源编辑器保持挂载，保留选区、草稿与撤销记录。 */
export function useRelatedEditor() {
  const [url, setUrl] = useState<string | null>(null);
  const [editors, setEditors] = useState<readonly string[]>([]);
  const [ready, setReady] = useState<ReadonlySet<string>>(() => new Set());
  const frames = useRef(new Map<string, HTMLIFrameElement>());
  const trigger = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (url || !trigger.current) return;
    const opener = trigger.current;
    trigger.current = null;
    if (opener.isConnected) opener.focus({ preventScroll: true });
  }, [url]);

  const dirty = (key: string) => {
    try {
      const child = frames.current.get(key)?.contentDocument?.defaultView;
      return child?.dispatchEvent(new Event("beforeunload", { cancelable: true })) === false;
    } catch {
      return false;
    }
  };
  useLayoutEffect(() => {
    const loaded = (event: Event) => {
      const child = (event as CustomEvent<Window>).detail;
      for (const [key, frame] of frames.current) {
        if (frame.contentWindow === child) setReady(current => new Set([...current, key]));
      }
    };
    const back = (event: Event) => {
      if (url && frames.current.get(url)?.contentWindow === (event as CustomEvent<Window>).detail) setUrl(null);
    };
    window.addEventListener(patternReady, loaded);
    window.addEventListener(patternBack, back);
    return () => {
      window.removeEventListener(patternReady, loaded);
      window.removeEventListener(patternBack, back);
    };
  }, [url]);
  return {
    url,
    editors,
    ready,
    setFrame(key: string, element: HTMLIFrameElement | null) {
      if (element) frames.current.set(key, element);
      else frames.current.delete(key);
    },
    clearReady(key: string, element: HTMLIFrameElement) {
      if (element.contentDocument?.querySelector(".npe-app.is-related-destination")) return;
      setReady(current => {
        if (!current.has(key)) return current;
        const next = new Set(current);
        next.delete(key);
        return next;
      });
    },
    hasUnsavedChanges: () => [...frames.current.keys()].some(dirty),
    open(value: string, opener: HTMLElement) {
      const target = relatedEditorUrl(value);
      if (!target || url) return;
      trigger.current = opener;
      const frameUrl = new URL(target, window.location.href);
      frameUrl.searchParams.set(frameParameter, "1");
      const key = frameUrl.pathname + frameUrl.search;
      setEditors(current => current.includes(key) ? current : [...current, key]);
      setUrl(key);
    },
    back() {
      if (!url) return;
      if (!patternEditor.test(new URL(url, window.location.href).pathname)) {
        if (dirty(url) && !window.confirm(__("Navigation.DiscardDestinationChanges"))) return;
        setEditors(current => current.filter(item => item !== url));
      }
      setUrl(null);
    },
  };
}

export function RelatedEditorFrame({
  editor,
  url,
}: {
  readonly editor: ReturnType<typeof useRelatedEditor>;
  readonly url: string;
}) {
  const toolbar = useRef<HTMLElement>(null);
  const frame = useRef<HTMLIFrameElement | null>(null);
  const active = editor.url === url;
  const showBack = !editor.ready.has(url);
  useLayoutEffect(() => {
    if (!active) return;
    if (showBack) toolbar.current?.querySelector("button")?.focus();
    else if (document.activeElement === document.body || document.activeElement === frame.current)
      frame.current?.contentDocument?.querySelector<HTMLElement>(".npe-header__back button")?.focus({ preventScroll: true });
  }, [active, showBack]);
  const title = patternEditor.test(new URL(url, window.location.href).pathname) ? __("Segments.EditOriginalPattern")
    : url.startsWith("/admin/site-editor/templates/edit") ? __("TemplateEditorPage.EditTemplate") : __("Navigation.EditDestination");
  return (
    <section class={`npe-related-editor${showBack ? "" : " has-editor-back"}`} aria-label={title} data-np-related-editor hidden={!active} inert={!active}>
      {showBack && <header ref={toolbar} class="npe-related-editor__header">
        <Button variant="secondary" icon="chevron-left" size="compact" onClick={editor.back}>
          {__("Navigation.Back")}
        </Button>
      </header>}
      <iframe ref={element => { frame.current = element; editor.setFrame(url, element); }} src={url} title={title}
        onLoad={event => editor.clearReady(url, event.currentTarget)} />
    </section>
  );
}
