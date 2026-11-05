import { __, ApiError, apiFetch, createPreviewClient, type BlockTree } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { createCanvas } from "../canvas/create";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { createStore, type EditorStore } from "../ui/store";
import { createModuleRegistry } from "../plugins/modules";
import { createPatternService } from "../patterns/service";
import { createMediaService } from "../media/service";
import type { AppServices } from "./services";
import { createUiStore } from "./ui";
import { isNavigationMenuOnly } from "../navigation-menus";
import { treeToDoc } from "../serialize/json";

export interface OverlayRecord {
  readonly theme: string;
  readonly slug: string;
  readonly title: string;
  readonly body: BlockTree;
  readonly version: number;
  readonly updatedAt?: string | null;
}
export interface OverlaySession {
  record: OverlayRecord;
  readonly host: HTMLElement;
  readonly store: EditorStore;
  readonly app: AppServices;
  savedBody: string;
  savedTitle: string;
}

/** 模板使用独立画布与历史，文章的正文、绑定上下文和自动保存始终留在原服务中。 */
export class NavigationOverlays {
  active: OverlaySession | null = null;
  readonly sessions = new Map<string, OverlaySession>();
  private readonly listeners = new Set<() => void>();
  busy = false;
  indexRevision = 0;
  constructor(readonly root: AppServices) {}
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => { this.listeners.delete(listener); };
  };
  notify = () => { for (const listener of this.listeners) listener(); };
  dirty(session: OverlaySession) {
    return session.record.title !== session.savedTitle || hasPendingHtml(session.store.state) ||
      JSON.stringify(session.store.canvas.getTree()) !== session.savedBody;
  }
  get pending() { return [...this.sessions.values()].filter((session) => this.dirty(session)); }
  async open(record: OverlayRecord) {
    const key = `${record.theme}//${record.slug}`;
    let session = this.sessions.get(key);
    if (!session) {
      const host = document.createElement("div");
      const context = this.root.context;
      const media = createMediaService(context);
      const preview = createPreviewClient({ apiBase: context.apiBase, csrf: context.csrf, contentId: null, contentType: "navigation-overlay" });
      const updatePreview = () => preview.setContext?.({
        contentId: null, contentType: "navigation-overlay",
        draft: { title: this.sessions.get(key)?.record.title ?? record.title, excerpt: null,
          fields: { overlay_theme: record.theme, overlay_slug: record.slug },
          body: this.sessions.get(key)?.store.canvas.getTree() ?? record.body },
      });
      updatePreview();
      const canvas = createCanvas(host, {
        relatedDiscussions: this.root.store.canvas.relatedDiscussions,
        queryDiscussion: this.root.store.canvas.discussion,
        ...(this.root.siteIdentity ? { siteIdentity: this.root.siteIdentity } : {}),
        definitions: [...this.root.store.canvas.codec.definitions.values()],
        tree: record.body,
        media,
        patterns: createPatternService(context, { contentId: null, contentType: "navigation-overlay" }),
        plugins: { preview, modules: createModuleRegistry(), host: {
          apiBase: context.apiBase, csrf: context.csrf, locale: context.locale,
          user: context.user, contentId: null, contentType: "navigation-overlay",
        } },
        announce: this.root.announce,
        onTransaction: (transaction) => {
          this.sessions.get(key)?.store.notify(transaction);
          if (transaction.docChanged && !isNavigationMenuOnly(canvas.codec, transaction)) updatePreview();
          this.notify();
        },
      });
      const store = createStore(canvas, context, media);
      store.setPalette(this.root.store.palette);
      const app: AppServices = {
        ...this.root, store, overlayRoot: this.root,
        ui: createUiStore({ sidebarTab: "block", mode: "visual", zoomedOut: false, fixedToolbar: false }),
        data: { ...this.root.data, type: { name: "navigation-overlay", label: __("Navigation.TemplatePart"), icon: "layout", supports: [] }, metaBoxes: null },
      };
      session = { record, host, store, app, savedBody: JSON.stringify(canvas.getTree()), savedTitle: record.title };
      this.sessions.set(key, session);
    }
    this.active = session;
    this.notify();
  }
  close() { this.active = null; this.notify(); }
  replaceBody(session: OverlaySession, body: BlockTree) {
    const { view, codec } = session.store.canvas;
    if (!flushBlockHtml(view, codec)) return false;
    const doc = treeToDoc(codec, body);
    const transaction = view.state.tr.replaceWith(0, view.state.doc.content.size, doc.content);
    for (const key of Object.keys(doc.attrs)) transaction.setDocAttribute(key, doc.attrs[key]);
    view.dispatch(transaction);
    return true;
  }
  rename(session: OverlaySession, title: string) {
    session.record = { ...session.record, title };
    session.store.canvas.plugins?.preview.setContext?.({ contentId: null, contentType: "navigation-overlay", draft: {
      title, excerpt: null, fields: { overlay_theme: session.record.theme, overlay_slug: session.record.slug }, body: session.store.canvas.getTree(),
    } });
    this.notify();
  }
  async save(session: OverlaySession) {
    if (!flushBlockHtml(session.store.canvas.view, session.store.canvas.codec))
      throw new Error(__("Actions.SavingFailed"));
    const body = session.store.canvas.getTree();
    const title = session.record.title;
    try {
      const record = await apiFetch<OverlayRecord>(this.root.context,
        overlayURL(this.root, session.record.theme, session.record.slug), {
          method: "PUT", body: { version: session.record.version, title, body },
        });
      session.record = { ...record, title: session.record.title !== title ? session.record.title : record.title };
      session.savedTitle = record.title;
      // 在途编辑保留为下一次待保存改动，不清空画布和撤销历史。
      session.savedBody = JSON.stringify(body);
      // 正式保存结束当前历史组；保留保存前历史及请求期间的后续编辑。
      const { view } = session.store.canvas;
      if (!view.isDestroyed) view.dispatch(closeHistory(view.state.tr));
      this.indexRevision++;
    } catch (error) {
      if (error instanceof ApiError && error.status === 409)
        throw new Error(__("Navigation.OverlayConflict"));
      throw error;
    } finally { this.notify(); }
  }
  async duplicate(session: OverlaySession, title: string) {
    if (!flushBlockHtml(session.store.canvas.view, session.store.canvas.codec)) throw new Error(__("Actions.SavingFailed"));
    const record = await apiFetch<OverlayRecord>(this.root.context,
      `${overlayURL(this.root, session.record.theme, session.record.slug)}/duplicate`,
      { method: "POST", body: { version: session.record.version, title, body: session.store.canvas.getTree() } });
    this.indexRevision++;
    this.notify();
    return record;
  }
  async remove(session: OverlaySession) {
    await apiFetch(this.root.context,
      `${overlayURL(this.root, session.record.theme, session.record.slug)}?version=${session.record.version}`,
      { method: "DELETE" });
    if (this.active === session) this.active = null;
    this.sessions.delete(`${session.record.theme}//${session.record.slug}`);
    this.indexRevision++;
    this.notify();
    // 当前视图卸载后销毁；不接触文章正文里保留的模板引用。
    queueMicrotask(() => session.store.canvas.destroy());
  }
  destroy() {
    for (const session of this.sessions.values()) session.store.canvas.destroy();
    this.sessions.clear();
    this.listeners.clear();
  }
}
const managers = new WeakMap<AppServices, NavigationOverlays>();
export function navigationOverlays(app: AppServices): NavigationOverlays {
  const root = app.overlayRoot ?? app;
  let manager = managers.get(root);
  if (!manager) { manager = new NavigationOverlays(root); managers.set(root, manager); }
  return manager;
}
export function useNavigationOverlays(app: AppServices) {
  const manager = navigationOverlays(app);
  const [, tick] = useState(0);
  useLayoutEffect(() => manager.subscribe(() => tick((value) => value + 1)), [manager]);
  return manager;
}
export function overlayURL(app: AppServices, theme: string, slug?: string) {
  return `${app.context.apiBase}/admin/themes/${encodeURIComponent(theme)}/navigation-overlays${slug ? `/${encodeURIComponent(slug)}` : ""}`;
}
export function overlaySlug(value: unknown, theme: string): string | null {
  if (typeof value !== "string" || !value) return null;
  const parts = value.split("//");
  if (parts.length === 1) return value;
  return parts.length === 2 && parts[0] === theme && parts[1] ? parts[1] : null;
}
