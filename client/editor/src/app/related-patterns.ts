import { __ } from "@netpress/editor-sdk";
import { useCallback, useLayoutEffect, useState } from "preact/hooks";
import { notifyWorkspace, relatedPatternOwner, siteWorkspace } from "../../../site-workspace";

interface PatternFrame {
  readonly section: HTMLElement;
  readonly frame: HTMLIFrameElement;
  readonly back: HTMLButtonElement;
  ready: boolean;
  lifecycle?: { readonly dirty: () => boolean; readonly dispose: () => void };
}

interface PatternEditors {
  readonly frames: Map<string, PatternFrame>;
  readonly stack: { readonly path: string; readonly opener: HTMLElement }[];
  readonly events: EventTarget;
}

declare global {
  interface Window {
    netpressRelatedPatterns?: PatternEditors;
  }
}

const patternPath = /^\/admin\/(?:patterns|content\/pattern)\/[1-9][0-9]*$/;

export function relatedPatternPath(url: URL): string | null {
  const path = url.pathname.replace(/\/$/, "");
  return patternPath.test(path) ? path : null;
}

const owner = () => relatedPatternOwner() ?? window;

function editors(): PatternEditors {
  const host = owner();
  const existing = host.netpressRelatedPatterns;
  if (existing) return existing;
  const session: PatternEditors = { frames: new Map(), stack: [], events: new EventTarget() };
  host.netpressRelatedPatterns = session;
  const workspace = siteWorkspace();
  const prune = () => {
    if (session.stack.length && !session.stack[0]!.opener.isConnected) {
      session.stack.length = 0;
      show(session);
    }
    for (const [path, editor] of session.frames) {
      if (session.stack.some(item => item.path === path) || editor.lifecycle?.dirty()) continue;
      session.frames.delete(path);
      editor.lifecycle?.dispose();
      editor.section.remove();
    }
    if (workspace.relatedPatterns === session.frames.size) return;
    workspace.relatedPatterns = session.frames.size;
    workspace.events.dispatchEvent(new Event("change"));
  };
  host.document.addEventListener("blazor:enhancedload", prune);
  (host as Window & { Blazor?: { addEventListener?: (name: string, callback: () => void) => void } })
    .Blazor?.addEventListener?.("enhancedload", prune);
  return session;
}

/** Clean frames are released on enhanced navigation; dirty frames keep their draft in the workspace. */
export function setRelatedPatternLifecycle(dirty: () => boolean, dispose: () => void): void {
  if (!relatedPatternOwner()) return;
  const path = relatedPatternPath(new URL(location.href));
  const frame = path ? editors().frames.get(path) : undefined;
  if (frame?.frame.contentWindow === window) frame.lifecycle = { dirty, dispose };
}

export function isRelatedPatternOpen(path: string): boolean {
  return owner().netpressRelatedPatterns?.stack.some(item => item.path === path) === true;
}

function show(session: PatternEditors) {
  const active = session.stack.at(-1)?.path;
  for (const [path, editor] of session.frames) {
    editor.section.hidden = path !== active;
    editor.section.inert = path !== active;
  }
  session.events.dispatchEvent(new Event("change"));
}

function back(session: PatternEditors) {
  const item = session.stack.pop();
  if (!item) return;
  show(session);
  // The source application reacts to the change before its toolbar can receive focus again.
  owner().requestAnimationFrame(() => {
    if (item.opener.isConnected && !item.opener.closest("[hidden], [inert]")) {
      item.opener.focus({ preventScroll: true });
      return;
    }
    const active = session.stack.at(-1)?.path;
    const document = active ? session.frames.get(active)?.frame.contentDocument : owner().document;
    document?.querySelector<HTMLElement>(".npe-app:not([inert]) .npe-doc")?.focus({ preventScroll: true });
  });
}

export function openRelatedPattern(path: string, trigger: HTMLElement): void {
  const host = owner();
  const document = host.document;
  const slot = document.getElementById("np-related-pattern-editors");
  if (!slot || !patternPath.test(path) || isRelatedPatternOpen(path)) return;
  const session = editors();
  let editor = session.frames.get(path);
  if (!editor) {
    const title = __("Segments.EditOriginalPattern");
    const section = document.createElement("section");
    section.className = "npe-related-editor";
    section.setAttribute("aria-label", title);
    section.setAttribute("data-np-related-editor", "");
    section.setAttribute("data-np-related-pattern", "");
    const header = document.createElement("header");
    header.className = "npe-related-editor__header";
    const button = document.createElement("button");
    button.type = "button";
    button.className = "npe-c-button is-secondary is-compact";
    button.textContent = __("Navigation.Back");
    button.onclick = () => back(session);
    header.append(button);
    const frame = document.createElement("iframe");
    frame.title = title;
    frame.src = `${path}?editor=block&np-related-editor=1`;
    editor = { section, frame, back: button, ready: false };
    const current = editor;
    frame.addEventListener("load", () => {
      if (frame.contentDocument?.querySelector(".npe-app.is-related-destination")) return;
      current.ready = false;
      delete current.lifecycle;
      header.hidden = false;
      section.classList.remove("has-editor-back");
      if (session.stack.at(-1)?.path === path) button.focus();
    });
    section.append(header, frame);
    session.frames.set(path, editor);
    slot.append(section);
    siteWorkspace().relatedPatterns = session.frames.size;
    notifyWorkspace();
  }
  session.stack.push({ path, opener: trigger });
  show(session);
  if (editor.ready) editor.frame.contentDocument?.querySelector<HTMLElement>(".npe-header__back button")?.focus();
  else editor.back.focus();
}

/** 进入样板原件时保留来源画布，返回后恢复选区。 */
export function useRelatedPatternOpen(): boolean {
  const [open, setOpen] = useState(false);
  useLayoutEffect(() => {
    if (relatedPatternOwner()) return;
    const session = editors();
    const update = () => setOpen(session.stack.length > 0);
    session.events.addEventListener("change", update);
    update();
    return () => session.events.removeEventListener("change", update);
  }, []);
  return open;
}

/** 原件画布挂载后，由其顶栏提供返回按钮。 */
export function useRelatedPatternBack(): (() => void) | undefined {
  const parent = relatedPatternOwner();
  useLayoutEffect(() => {
    if (!parent) return;
    const path = relatedPatternPath(new URL(location.href));
    const session = editors();
    const editor = path ? session.frames.get(path) : undefined;
    if (editor?.frame.contentWindow !== window) return;
    editor.ready = true;
    editor.back.parentElement!.hidden = true;
    editor.section.classList.add("has-editor-back");
    if (session.stack.at(-1)?.path === path) document.querySelector<HTMLElement>(".npe-header__back button")?.focus();
  }, [parent]);
  const goBack = useCallback(() => back(editors()), []);
  return parent ? goBack : undefined;
}
