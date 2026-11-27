import { __, ApiError, apiFetch, createPreviewClient, sprintf, type BlockTree } from "@netpress/editor-sdk";
import { useLayoutEffect, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { NodeSelection } from "prosemirror-state";
import type { WorkspaceChange } from "../../../site-workspace";
import { createCanvas } from "../canvas/create";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { isTemplatePartContentOnly, setTemplatePartContentOnly } from "../canvas/editing-mode";
import { linkMove, type LinkedMove } from "../canvas/linked-history";
import { createStore, type EditorStore } from "../ui/store";
import { createModuleRegistry } from "../plugins/modules";
import { createPatternService } from "../patterns/service";
import { createMediaService } from "../media/service";
import type { AppServices } from "./services";
import { readRegionEntityVersion, type LinkedPartSnapshot, type LinkedTemplateSave, type RegionEntityVersion } from "./region";
import { emptyPost } from "./post";
import { findWorkspaceTemplatePart, workspaceTemplatePart, type WorkspaceTemplatePart } from "./workspace-template-part";
import { createUiStore, type DeviceType } from "./ui";
import { isNavigationMenuOnly } from "../navigation-menus";
import { treeToDoc } from "../serialize/json";
import { findById } from "../serialize/ids";
import { nodeName } from "../schema/schema";
import { acceptsTransfer, insertPos, moveTransaction, transferableBlocks, transferredSelection, type DragSource } from "../list-view/drag";
import type { DocumentDrop } from "../list-view/documents";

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
  readonly part?: TemplatePartSession;
  readonly host: HTMLElement;
  readonly store: EditorStore;
  readonly app: AppServices;
  savedBody: string;
  savedTitle: string;
  release?: () => void;
}

interface TemplatePartSession {
  readonly name: string;
  readonly apiPath: string;
  readonly historyPath?: string | undefined;
  readonly classicHistoryUrl?: string | undefined;
  entityVersion: RegionEntityVersion | null;
  readonly shared?: WorkspaceTemplatePart;
}

export interface TemplatePartRecord {
  readonly body: BlockTree;
  readonly entityVersion: RegionEntityVersion | null;
  readonly version: number;
  readonly updatedAt: string | null;
  readonly title?: string | null;
}

/** 覆盖层和共享模板组件使用独立画布与历史，主文档继续使用原有保存服务。 */
export class NavigationOverlays {
  active: OverlaySession | null = null;
  inlineAnchor: HTMLElement | null = null;
  focusInlineCanvas = true;
  readonly sessions = new Map<string, OverlaySession>();
  private readonly listeners = new Set<() => void>();
  private partRequest: AbortController | null = null;
  private readonly partLoads = new Map<string, { request: AbortController; result: Promise<OverlaySession | null> }>();
  private readonly partMoves = new Map<LinkedMove, readonly [OverlaySession | null, OverlaySession | null]>();
  private savingParts: { readonly sessions: ReadonlySet<OverlaySession>; readonly template: boolean } | null = null;
  private partReturn: { readonly reference: HTMLElement; readonly viewport: HTMLElement | null; readonly top: number } | null = null;
  busy = false;
  indexRevision = 0;
  constructor(readonly root: AppServices) {}
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => { this.listeners.delete(listener); };
  };
  notify = () => { for (const listener of this.listeners) listener(); };
  dirty(session: OverlaySession) {
    if (session.part?.shared) return session.part.shared.post.isDirty();
    return session.record.title !== session.savedTitle || hasPendingHtml(session.store.state) ||
      JSON.stringify(session.store.canvas.getTree()) !== session.savedBody;
  }
  get pending() { return [...this.sessions.values()].filter((session) => this.dirty(session)); }
  private get pendingMoves() { return [...this.partMoves].filter(([move]) => move.applied !== move.saved); }
  get linkedParts() {
    const sessions = new Set(this.savingParts?.sessions);
    for (const [, sides] of this.pendingMoves) for (const session of sides) if (session) sessions.add(session);
    return sessions;
  }
  get linkedTemplate() { return this.savingParts?.template === true || this.pendingMoves.some(([, sides]) => sides.includes(null)); }
  get hasLinkedHistory() { return this.partMoves.size > 0; }

  /** 共享部件把各模板未保存的移动连在一起，整组只生成一个待保存项。 */
  private linkedEditors(): NavigationOverlays[] {
    if (!this.linkedParts.size) return [];
    const editors = new Set<NavigationOverlays>([this]);
    for (const editor of editors)
      for (const session of editor.linkedParts)
        for (const peer of session.part?.shared?.linkedEditors ?? []) editors.add(peer);
    return [...editors].sort((a, b) =>
      (a.root.data.region?.apiPath ?? "").localeCompare(b.root.data.region?.apiPath ?? ""));
  }

  private linkedSessions(editors: readonly NavigationOverlays[]): OverlaySession[] {
    const parts = new Map<string, OverlaySession>();
    for (const editor of editors)
      for (const session of editor.linkedParts) parts.set(session.part!.name, session);
    return [...parts.values()];
  }

  linkedWorkspaceChange(key: string): WorkspaceChange | null {
    const editors = this.linkedEditors();
    if (editors[0] !== this) return null;
    const templates = editors.filter(editor => editor.linkedTemplate);
    const parts = this.linkedSessions(editors);
    return {
      key: this.linkedTemplate ? key : `${key}:linked-parts`,
      label: templates.length ? this.root.data.type.label : __("Navigation.TemplatePart"),
      title: () => [...templates.map(({ root }) => root.post.current().title || root.data.region?.label || root.data.type.label),
        ...parts.map(session => session.record.title)].join(" / "),
      dirty: () => this.linkedEditors()[0] === this,
      save: () => this.saveLinkedParts(),
    };
  }

  async open(record: OverlayRecord, device?: DeviceType) {
    this.partRequest?.abort();
    const session = this.session(record);
    if (device) session.app.ui.set({ device, canvasPreviewWidth: null });
    this.show(session, null);
  }
  /** 仅打开当前模板声明的区域；再次进入时保留该区域的草稿与历史。 */
  async openPart(name: string, anchor: HTMLElement | null = null) {
    if (anchor && !anchor.isConnected) return;
    this.partRequest?.abort();
    const request = new AbortController();
    this.partRequest = request;
    try {
      const session = await this.preparePart(name);
      if (session && !request.signal.aborted && (!anchor || anchor.isConnected)) this.show(session, anchor);
    } catch (error) {
      if (!request.signal.aborted) throw error;
    } finally {
      if (this.partRequest === request) this.partRequest = null;
    }
  }
  partSession(name: string) {
    return this.sessions.get(`${this.root.data.region?.theme}//part:${name}`);
  }
  /** 展开树的分支时读取部件，保留当前画布及选区。 */
  async preparePart(name: string): Promise<OverlaySession | null> {
    const region = this.root.data.region;
    const part = region?.versioned ? region.parts?.find((item) => item.name === name) : null;
    if (!region || !part) return null;
    const existing = this.partSession(name);
    if (existing && !existing.part?.shared?.canRefresh) return existing;
    const inWorkspace = existing?.part?.shared ?? (this.root.workspace ? findWorkspaceTemplatePart(this.root.context, part.apiPath) : undefined);
    const previous = inWorkspace?.post.get().record;
    if (inWorkspace && !inWorkspace.canRefresh) {
      const current = inWorkspace.post.get().record;
      return this.session({ theme: region.theme, slug: `part:${name}`, title: current.title,
        body: current.body, version: current.version, updatedAt: current.updatedAt }, {
        name, apiPath: part.apiPath, historyPath: part.historyPath, classicHistoryUrl: part.classicHistoryUrl,
        entityVersion: readRegionEntityVersion(current), shared: inWorkspace,
      });
    }
    const pending = this.partLoads.get(name);
    if (pending) return pending.result;
    const request = new AbortController();
    const result = apiFetch<TemplatePartRecord>(this.root.context, this.partURL(part), { signal: request.signal })
      .then((json) => {
        if (request.signal.aborted) return null;
        const { entityVersion, ...record } = json;
        const title = record.title ?? part.label;
        const initial = { ...emptyPost("region"), ...record, title, status: "published", entityVersion };
        if (inWorkspace && previous) inWorkspace.refresh(initial, previous);
        const shared = this.root.workspace ? workspaceTemplatePart(this.root.context, {
          theme: region.theme, themeName: region.themeName, name, label: title, apiPath: part.apiPath,
          saved: entityVersion !== null, defaultBody: null, versioned: true, partHistory: true,
        }, initial, {
          definitions: [...this.root.store.canvas.codec.definitions.values()],
          imageDefaultSize: this.root.data.site.imageDefaultSize,
          bindingModules: this.root.store.canvas.plugins?.bindingModules,
        }) : undefined;
        const session = this.session({ ...record, theme: region.theme, slug: `part:${part.name}`, title },
          { name, apiPath: part.apiPath, historyPath: part.historyPath, classicHistoryUrl: part.classicHistoryUrl, entityVersion,
            ...(shared && { shared }) });
        this.notify();
        return session;
      }).catch((error: unknown) => {
        if (request.signal.aborted) return null;
        if (error instanceof ApiError && error.status === 404) {
          this.root.store.canvas.plugins?.preview.invalidate?.();
          throw new Error(sprintf(__("TemplateWorkbench.PartUnavailable"), name));
        }
        throw error;
      }).finally(() => this.partLoads.delete(name));
    this.partLoads.set(name, { request, result });
    return result;
  }
  selectListDocument(referencePos: number | null, name?: string) {
    this.partRequest?.abort();
    if (referencePos === null) {
      if (this.inlineAnchor && this.active) {
        const { secondary, sidebarOpen, fixedToolbar, device } = this.active.app.ui.get();
        this.root.ui.set({ secondary, sidebarOpen, fixedToolbar, device });
        this.close();
      }
      return true;
    }
    const session = name && this.partSession(name);
    const reference = this.root.store.canvas.view.nodeDOM(referencePos);
    const anchor = reference instanceof HTMLElement
      ? reference.querySelector<HTMLElement>(":scope > .npe-plugin__inline") : null;
    if (!session || !anchor?.isConnected || this.busy) return false;
    if (anchor !== this.inlineAnchor) this.show(session, anchor, false);
    return true;
  }
  transferPart(sourceStore: EditorStore, source: DragSource, { store, reference, doc, target }: DocumentDrop) {
    if (!this.root.post.saveLinkedTemplate || this.busy || this.savingParts || this.root.post.get().saving) return false;
    const root = this.root.store;
    const sourcePart = sourceStore === root ? null : this.active;
    if (sourceStore !== root && (!sourcePart?.part || sourcePart.store !== sourceStore || !this.inlineAnchor)) return false;
    const rootDoc = root.canvas.view.state.doc;
    const current = reference?.id ? findById(rootDoc, reference.id) : null;
    if (reference?.id && !current) return false;
    const referencePos = reference ? current?.pos ?? reference.pos : null;
    const referenceNode = referencePos === null || referencePos >= rootDoc.content.size ? null : rootDoc.nodeAt(referencePos);
    const name = referenceNode?.attrs.slug;
    const targetPart = reference && referenceNode?.type.name === nodeName("core/template-part") &&
      typeof name === "string" && name === reference.node.attrs.slug ? this.partSession(name) : null;
    if (reference ? !targetPart || targetPart.store !== store : store !== root) return false;
    const sides = [sourcePart, targetPart ?? null] as const;
    if (sides.some(session => {
      const part = session?.part?.shared;
      return part?.post.get().saving || part?.linkedEditors.some(editor => editor.savingParts);
    })) return false;
    const from = sourceStore.canvas;
    const to = store.canvas;
    if (to.view.state.doc !== doc || !from.view.editable || !to.view.editable || from.view.composing || to.view.composing ||
        hasPendingHtml(from.view.state) || hasPendingHtml(to.view.state)) return false;
    if (from === to) {
      const transaction = moveTransaction(from.view.state, source, target);
      if (!transaction || from.view.state.apply(transaction).doc.eq(from.view.state.doc)) return false;
      from.view.dispatch(transaction);
      this.selectListDocument(referencePos, name);
      return true;
    }
    const content = transferableBlocks(from.view.state, to.view.state, source);
    if (!content || !acceptsTransfer(to.view.state, content, target.parentPos, target.index)) return false;
    const at = insertPos(doc, target.parentPos, target.index);
    const remove = closeHistory(from.view.state.tr.delete(source.from, source.to)).setMeta("uiEvent", "drop");
    const insert = closeHistory(transferredSelection(to.view.state.tr.insert(at, content), at, content)).setMeta("uiEvent", "drop");
    const moved = linkMove(from.view, remove, to.view, insert,
      () => this.root.notices.notify(__("TemplateWorkbench.LinkedHistoryBlocked")), this.notify);
    if (!moved) return false;
    this.partMoves.set(moved, sides);
    for (const session of sides) if (session) session.part?.shared?.trackLinkedChanges(this, () => this.linkedParts.has(session));
    from.view.dispatch(closeHistory(from.view.state.tr));
    to.view.dispatch(closeHistory(to.view.state.tr));
    this.selectListDocument(referencePos !== null && sourceStore === root ? remove.mapping.map(referencePos) : referencePos, name);
    this.notify();
    return true;
  }
  private partURL(part: Pick<TemplatePartSession, "apiPath">) {
    return `${this.root.context.apiBase}${part.apiPath}`;
  }
  private session(record: OverlayRecord, part?: TemplatePartSession) {
    const key = `${record.theme}//${record.slug}`;
    let session = this.sessions.get(key);
    if (!session) {
      const shared = part?.shared;
      const host = shared?.host ?? document.createElement("div");
      const context = this.root.context;
      const media = shared?.canvas.media ?? createMediaService(context);
      const contentType = part ? null : "navigation-overlay";
      const preview = createPreviewClient({ apiBase: context.apiBase, csrf: context.csrf, contentId: null, contentType });
      const updatePreview = () => preview.setContext?.(part ? {
        contentId: null, contentType, templateSlug: part.name,
      } : {
        contentId: null, contentType: "navigation-overlay",
        draft: { title: this.sessions.get(key)?.record.title ?? record.title, excerpt: null,
          fields: { overlay_theme: record.theme, overlay_slug: record.slug },
          body: this.sessions.get(key)?.store.canvas.getTree() ?? record.body },
      });
      updatePreview();
      const canvas = shared?.canvas ?? createCanvas(host, {
        ...(part ? { isIsolatedEditor: true, regionNavigation: true, partContentOnly: true } : {}),
        relatedDiscussions: this.root.store.canvas.relatedDiscussions,
        queryFieldDrafts: this.root.workspace ? this.root.store.canvas.queryFieldDrafts : undefined,
        queryDiscussion: this.root.store.canvas.discussion,
        ...(this.root.siteIdentity ? { siteIdentity: this.root.siteIdentity } : {}),
        definitions: [...this.root.store.canvas.codec.definitions.values()],
        tree: record.body,
        media,
        patterns: createPatternService(context, {
          contentId: null, contentType: part ? "template-part" : "navigation-overlay",
          ...(part ? { previewContext: { templateSlug: part.name } } : {}),
        }),
        plugins: { preview, modules: createModuleRegistry(), host: {
          apiBase: context.apiBase, csrf: context.csrf, locale: context.locale,
          user: context.user, contentId: null, contentType,
        } },
        announce: this.root.announce,
        onTransaction: (transaction) => {
          this.sessions.get(key)?.store.notify(transaction);
          if (!part && transaction.docChanged && !isNavigationMenuOnly(canvas.codec, transaction)) updatePreview();
          this.notify();
        },
      });
      const ui = createUiStore({ sidebarTab: part ? "post" : "block", mode: "visual", zoomedOut: false, fixedToolbar: false });
      const store = createStore(canvas, context, media, ui);
      store.setPalette(this.root.store.palette);
      const app: AppServices = {
        ...this.root, store, overlayRoot: this.root,
        ui,
        data: { ...this.root.data, type: { name: part ? "template-part" : "navigation-overlay", label: __("Navigation.TemplatePart"), icon: "layout", supports: [] },
          ...(part && this.root.data.region && { region: { ...this.root.data.region, name: part.name, label: record.title, apiPath: part.apiPath } }),
          metaBoxes: null },
      };
      session = { record, ...(part ? { part } : {}), host, store, app, savedBody: JSON.stringify(canvas.getTree()), savedTitle: record.title };
      if (shared && part) {
        const owned = session;
        const update = () => {
          const current = shared.post.get().record;
          part.entityVersion = readRegionEntityVersion(current);
          owned.record = { ...owned.record, title: current.title, body: current.body,
            version: current.version, updatedAt: current.updatedAt };
          this.notify();
        };
        const unsubscribePost = shared.post.subscribe(update);
        const unsubscribeCanvas = shared.subscribe(transaction => { store.notify(transaction); this.notify(); });
        owned.release = () => { unsubscribeCanvas(); unsubscribePost(); };
        update();
      }
      this.sessions.set(key, session);
    }
    return session;
  }
  private show(session: OverlaySession, anchor: HTMLElement | null, focus = true) {
    const previous = this.active;
    const view = this.root.store.canvas.view;
    const { selection } = view.state;
    const selectedReference = session.part && selection instanceof NodeSelection &&
      selection.node.type.name === nodeName("core/template-part") && selection.node.attrs.slug === session.part.name
      ? view.nodeDOM(selection.from) : null;
    const reference = anchor?.parentElement ?? (selectedReference instanceof HTMLElement ? selectedReference : null);
    const viewport = reference?.closest<HTMLElement>(".npe-app__canvas") ?? null;
    this.partReturn = reference ? { reference, viewport, top: viewport?.scrollTop ?? 0 } : null;
    if (anchor) {
      const ui = (this.inlineAnchor && this.active ? this.active.app : this.root).ui.get();
      session.app.ui.set({
        mode: "visual", secondary: ui.secondary, sidebarOpen: ui.sidebarOpen,
        sidebarTab: "block", fixedToolbar: ui.fixedToolbar, publishPanel: null, device: ui.device,
      });
    }
    this.active = session;
    this.inlineAnchor = anchor;
    this.focusInlineCanvas = focus;
    if (previous?.part && previous !== session) setTemplatePartContentOnly(previous.store.canvas.view, true);
    if (session.part) {
      const { view: partView } = session.store.canvas;
      setTemplatePartContentOnly(partView, anchor !== null);
      if (session.part.shared) partView.dispatch(closeHistory(partView.state.tr));
    }
    this.notify();
  }
  close(restoreFocus = false) {
    this.partRequest?.abort();
    const active = this.active;
    const returnTo = this.partReturn;
    const reference = returnTo?.reference;
    this.active = null;
    this.inlineAnchor = null;
    this.partReturn = null;
    if (active?.part) setTemplatePartContentOnly(active.store.canvas.view, true);
    if (active?.app.ui.get().publishPanel) active.app.ui.set({ publishPanel: null });
    this.notify();
    if (restoreFocus && active?.part) requestAnimationFrame(() => {
      const view = this.root.store.canvas.view;
      if (this.active || view.isDestroyed) return;
      const { doc, selection } = view.state;
      const pos = reference && view.dom.contains(reference) ? view.posAtDOM(reference, 0) : null;
      const node = pos === null ? null : doc.nodeAt(pos);
      if (reference && pos !== null && node && view.nodeDOM(pos) === reference && NodeSelection.isSelectable(node)) {
        // 将焦点还给引用元素，浏览器无需在文末构造可编辑文本选区。
        reference.focus({ preventScroll: true });
        if (!(selection instanceof NodeSelection) || selection.from !== pos)
          view.dispatch(view.state.tr.setSelection(NodeSelection.create(doc, pos)));
        if (reference.ownerDocument.activeElement !== reference) view.focus();
      } else {
        view.focus();
      }
      if (returnTo?.viewport?.isConnected) returnTo.viewport.scrollTop = returnTo.top;
    });
  }
  replaceBody(session: OverlaySession, body: BlockTree) {
    const { view, codec } = session.store.canvas;
    if (isTemplatePartContentOnly(view.state) || !flushBlockHtml(view, codec)) return false;
    const doc = treeToDoc(codec, body);
    const transaction = closeHistory(view.state.tr).replaceWith(0, view.state.doc.content.size, doc.content);
    for (const key of Object.keys(doc.attrs)) transaction.setDocAttribute(key, doc.attrs[key]);
    view.dispatch(transaction);
    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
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
    if (this.linkedParts.has(session)) throw new Error(__("TemplateWorkbench.LinkedMove"));
    if (!flushBlockHtml(session.store.canvas.view, session.store.canvas.codec))
      throw new Error(__("Actions.SavingFailed"));
    if (session.part?.shared) {
      const outcome = await session.part.shared.post.save("save");
      if (!outcome.ok) throw new Error(session.part.shared.post.get().conflict
        ? __("TemplateWorkbench.PartConflict") : outcome.message ?? __("Actions.SavingFailed"));
      this.root.store.canvas.plugins?.preview.invalidate?.();
      return;
    }
    const body = session.store.canvas.getTree();
    const title = session.record.title;
    try {
      const part = session.part;
      let record: OverlayRecord;
      if (part) {
        const json = await apiFetch<TemplatePartRecord>(this.root.context, this.partURL(part), {
          method: "PUT", body: { body, entityVersion: part.entityVersion },
        });
        part.entityVersion = json.entityVersion;
        record = { ...session.record, body: json.body, version: json.version, updatedAt: json.updatedAt };
      } else {
        record = await apiFetch<OverlayRecord>(this.root.context,
          overlayURL(this.root, session.record.theme, session.record.slug), {
            method: "PUT", body: { version: session.record.version, title, body },
          });
      }
      session.record = { ...record, title: session.record.title !== title ? session.record.title : record.title };
      session.savedTitle = record.title;
      // 在途编辑保留为下一次待保存改动，不清空画布和撤销历史。
      session.savedBody = JSON.stringify(body);
      // 正式保存结束当前历史组；保留保存前历史及请求期间的后续编辑。
      const { view } = session.store.canvas;
      if (!view.isDestroyed) view.dispatch(closeHistory(view.state.tr));
      if (part) this.root.store.canvas.plugins?.preview.invalidate?.();
      else this.indexRevision++;
    } catch (error) {
      if (error instanceof ApiError && error.status === 409)
        throw new Error(session.part ? __("TemplateWorkbench.PartConflict") : __("Navigation.OverlayConflict"));
      throw error;
    } finally { this.notify(); }
  }
  async saveLinkedParts() {
    const save = this.root.post.saveLinkedTemplate;
    const region = this.root.data.region;
    const editors = this.linkedEditors();
    if (!save || !region || !editors.length || editors.some(editor => editor.savingParts || editor.root.post.get().saving)) return false;
    const templates = editors.filter(editor => editor.linkedTemplate);
    const sessions = this.linkedSessions(editors);
    const roots: LinkedTemplateSave[] = [];
    for (const editor of editors) editor.savingParts = { sessions: editor.linkedParts, template: editor.linkedTemplate };
    for (const editor of editors) editor.notify();
    try {
      for (const editor of templates) {
        const { view, codec } = editor.root.store.canvas;
        if (!flushBlockHtml(view, codec)) throw new Error(__("Actions.SavingFailed"));
      }
      const payload = sessions.map(session => {
        const { view, codec } = session.store.canvas;
        if (!flushBlockHtml(view, codec)) throw new Error(__("Actions.SavingFailed"));
        return { session, slug: session.part!.name, body: session.store.canvas.getTree(), entityVersion: session.part!.entityVersion };
      });
      const sent = editors.flatMap(editor => editor.pendingMoves.map(([move]) => [move, move.applied] as const));
      const parts = payload.map(({ slug, body, entityVersion }) => ({ slug, body, entityVersion }));
      let snapshots: Readonly<Record<string, LinkedPartSnapshot>>;
      if (editors.length === 1 && templates.length) {
        const outcome = await save(parts);
        if (!outcome.ok || !outcome.parts)
          throw new Error(this.root.post.get().conflict ? __("TemplateWorkbench.PartConflict") : outcome.message ?? __("Actions.SavingFailed"));
        snapshots = outcome.parts;
      } else {
        for (const editor of templates) {
          const pending = editor.root.post.prepareLinkedTemplate?.();
          if (!pending) throw new Error(__("Actions.SavingFailed"));
          roots.push(pending);
        }
        const path = region.apiPath.split("?", 1)[0];
        const result = await apiFetch<{
          parts: Readonly<Record<string, LinkedPartSnapshot>>;
          templates?: Readonly<Record<string, LinkedPartSnapshot>>;
        }>(this.root.context, `${this.root.context.apiBase}${path}/linked`, {
          method: "PUT",
          body: roots.length ? { parts, templates: roots.map(root => root.write) } : { parts },
        });
        snapshots = result.parts;
        if (roots.some(root => !result.templates?.[root.write.path]) || payload.some(({ slug }) => !snapshots[slug]))
          throw new Error(__("Actions.SavingFailed"));
        for (const root of roots) root.accept(result.templates![root.write.path]!);
      }
      if (payload.some(({ slug }) => !snapshots[slug])) throw new Error(__("Actions.SavingFailed"));
      for (const { session, slug, body } of payload) {
        const snapshot = snapshots[slug]!;
        const part = session.part!;
        if (part.shared) part.shared.post.acceptSaved(snapshot, body);
        else {
          part.entityVersion = snapshot.entityVersion;
          session.record = { ...session.record, body: snapshot.body, version: snapshot.version, updatedAt: snapshot.updatedAt };
          session.savedBody = JSON.stringify(body);
        }
        const { view } = session.store.canvas;
        if (!view.isDestroyed) view.dispatch(closeHistory(view.state.tr));
      }
      for (const [move, applied] of sent) move.saved = applied;
      for (const editor of editors) {
        const { view, plugins } = editor.root.store.canvas;
        if (editor.linkedTemplate && !view.isDestroyed) view.dispatch(closeHistory(view.state.tr));
        plugins?.preview.invalidate?.();
      }
      return true;
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) throw new Error(__("TemplateWorkbench.PartConflict"));
      throw error;
    } finally {
      for (const root of roots) root.release();
      for (const editor of editors) editor.savingParts = null;
      for (const editor of editors) editor.notify();
    }
  }
  /** 恢复后只更新这个共享部件及其保存基线，其他画布和草稿仍在原会话。 */
  acceptPartRestore(session: OverlaySession, restored: TemplatePartRecord) {
    if (!session.part || !restored.entityVersion || session.store.canvas.view.isDestroyed) return;
    const title = restored.title ?? session.record.title;
    session.part.entityVersion = restored.entityVersion;
    session.record = { ...session.record, title, body: restored.body, version: restored.version, updatedAt: restored.updatedAt };
    if (session.part.shared) session.part.shared.acceptRestore(restored);
    else session.store.canvas.setTree(restored.body);
    session.savedBody = JSON.stringify(session.store.canvas.getTree());
    session.savedTitle = title;
    session.store.notify();
    this.root.store.canvas.plugins?.preview.invalidate?.();
    this.notify();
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
    this.partRequest?.abort();
    for (const { request } of this.partLoads.values()) request.abort();
    this.partLoads.clear();
    for (const session of this.sessions.values()) {
      if (session.part?.shared) session.release?.();
      else session.store.canvas.destroy();
    }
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
