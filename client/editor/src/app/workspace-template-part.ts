import { __ } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Transaction } from "prosemirror-state";
import { notifyWorkspace, registerWorkspaceChange, siteWorkspace } from "../../../site-workspace";
import { createCanvas, type Canvas } from "../canvas/create";
import type { PluginSupport } from "../canvas/views";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { materializeHooks } from "../canvas/hooked";
import { isFieldEditOnly } from "../bindings/field-edits";
import type { MountContext } from "../context";
import { createPluginSupport } from "../main";
import { createMediaService } from "../media/service";
import { isNavigationMenuOnly } from "../navigation-menus";
import { createPatternService } from "../patterns/service";
import { RelatedDiscussions } from "../related-discussions";
import type { BlockDefinition } from "../schema/definitions";
import { SiteIdentityStore } from "../site-identity";
import { createAnnouncer } from "../ui/announce";
import type { RegionInfo } from "./data";
import type { NavigationOverlays } from "./navigation-overlays";
import { createRegionStore, loadRegion, readRegionEntityVersion, type RegionRecord, type RegionStore } from "./region";

type Workspace = ReturnType<typeof siteWorkspace>;
const documents = new WeakMap<Workspace, Map<string, WorkspaceTemplatePart>>();
interface WorkspaceSiteServices {
  readonly siteIdentity: SiteIdentityStore;
  readonly relatedDiscussions: RelatedDiscussions;
}
const services = new WeakMap<Workspace, Map<string, WorkspaceSiteServices>>();
const scope = (context: MountContext) => JSON.stringify([context.apiBase, context.user.id]);
const key = (context: MountContext, path: string) => JSON.stringify([context.apiBase, context.user.id, path, null]);

interface PartCanvasOptions {
  readonly definitions: readonly BlockDefinition[];
  readonly imageDefaultSize?: string | undefined;
  readonly bindingEditors?: Readonly<Record<string, string>> | undefined;
  readonly bindingModules?: PluginSupport["bindingModules"];
}

export function workspaceSiteServices(context: MountContext): WorkspaceSiteServices {
  const workspace = siteWorkspace();
  let stores = services.get(workspace);
  if (!stores) services.set(workspace, stores = new Map());
  const id = scope(context);
  let store = stores.get(id);
  if (!store) {
    store = { siteIdentity: new SiteIdentityStore(context), relatedDiscussions: new RelatedDiscussions(context) };
    stores.set(id, store);
  }
  return store;
}

/** 同一个部件在模板和独立编辑器中使用同一文档、历史和保存版本。 */
export class WorkspaceTemplatePart {
  readonly host = document.createElement("div");
  readonly canvas: Canvas;
  readonly post: RegionStore;
  private readonly listeners = new Set<(transaction: Transaction) => void>();
  private readonly linked = new Map<NavigationOverlays, () => boolean>();

  constructor(context: MountContext, region: RegionInfo, initial: RegionRecord, options: PartCanvasOptions) {
    const { definitions } = options;
    const plugins = createPluginSupport(context, { id: null, type: null }, options.bindingEditors);
    plugins.preview.setContext?.({ contentId: region.sampleContentId ?? null, contentType: null,
      templateSlug: region.templateSlug ?? region.name });
    const known = new Map(definitions.map(definition => [definition.name, definition]));
    const media = createMediaService(context, undefined, null, options.imageDefaultSize);
    media.changes?.addEventListener("change", () => plugins.preview.invalidate?.());
    this.canvas = createCanvas(this.host, {
      isIsolatedEditor: true,
      regionNavigation: true,
      definitions,
      tree: materializeHooks(known, initial.body, null),
      media,
      plugins: options.bindingModules ? { ...plugins, bindingModules: options.bindingModules } : plugins,
      patterns: createPatternService(context, {
        contentId: null, contentType: "template-part", previewContext: { templateSlug: region.name },
      }),
      ...workspaceSiteServices(context),
      announce: createAnnouncer(this.host).announce,
      onTransaction: (transaction) => {
        if (this.post && transaction.docChanged && !isFieldEditOnly(transaction) && !isNavigationMenuOnly(this.canvas.codec, transaction))
          this.post.markBodyChanged(this.canvas.getTree());
        for (const listener of this.listeners) listener(transaction);
      },
    });
    const canvas = this.canvas;
    const store = createRegionStore({ context, region, initial, getBody: () => canvas.getTree() });
    this.post = {
      ...store,
      isDirty: () => store.isDirty() || hasPendingHtml(canvas.view.state),
      save: async (kind, status) => {
        if (this.hasLinkedChanges) return { ok: false, message: __("TemplateWorkbench.LinkedMove") };
        if (!flushBlockHtml(canvas.view, canvas.codec)) return { ok: false };
        const result = await store.save(kind, status);
        if (result.ok) canvas.view.dispatch(closeHistory(canvas.view.state.tr));
        return result;
      },
    };
    this.post.subscribe(notifyWorkspace);
    let pendingHtml = false;
    this.subscribe(() => {
      const next = hasPendingHtml(canvas.view.state);
      if (next === pendingHtml) return;
      pendingHtml = next;
      notifyWorkspace();
    });
    registerWorkspaceChange({
      key: key(context, region.apiPath),
      label: __("Navigation.TemplatePart"),
      title: () => this.post.current().title,
      dirty: () => this.post.isDirty() && !this.hasLinkedChanges,
      save: async () => {
        const result = await this.post.save("save");
        if (!result.ok && this.post.get().conflict) throw new Error(__("TemplateWorkbench.PartConflict"));
        if (!result.ok && result.message) throw new Error(result.message);
        return result.ok;
      },
    });
  }

  subscribe(listener: (transaction: Transaction) => void): () => void {
    this.listeners.add(listener);
    return () => { this.listeners.delete(listener); };
  }

  trackLinkedChanges(owner: NavigationOverlays, pending: () => boolean): void {
    this.linked.set(owner, pending);
  }

  get hasLinkedChanges(): boolean {
    return [...this.linked.values()].some(pending => pending());
  }

  get linkedEditors(): NavigationOverlays[] {
    return [...this.linked].filter(([, pending]) => pending()).map(([editor]) => editor);
  }

  get canRefresh(): boolean {
    return !this.post.isDirty() && !this.post.get().saving && !this.hasLinkedChanges;
  }

  refresh(record: RegionRecord, previous: RegionRecord): void {
    if (!this.canRefresh || this.post.get().record !== previous) return;
    const entityVersion = readRegionEntityVersion(record);
    const version = readRegionEntityVersion(previous);
    if (entityVersion?.id === version?.id && (entityVersion?.version ?? 0) <= (version?.version ?? 0)) return;
    if (JSON.stringify(record.body) !== JSON.stringify(previous.body))
      this.canvas.setTree(materializeHooks(this.canvas.codec.definitions, record.body, null));
    this.post.acceptSaved({ body: record.body, entityVersion, version: record.version, updatedAt: record.updatedAt },
      this.canvas.getTree(), record.title);
    this.canvas.view.dispatch(closeHistory(this.canvas.view.state.tr));
  }
}

export function findWorkspaceTemplatePart(context: MountContext, path: string): WorkspaceTemplatePart | undefined {
  return documents.get(siteWorkspace())?.get(key(context, path));
}

export async function loadWorkspaceTemplatePart(context: MountContext, region: RegionInfo): Promise<RegionRecord> {
  const part = findWorkspaceTemplatePart(context, region.apiPath);
  const previous = part?.post.get().record;
  if (part && previous && !part.canRefresh) return previous;
  const record = await loadRegion(context, region);
  if (part && previous) part.refresh(record, previous);
  return record;
}

export function workspaceTemplatePart(context: MountContext, region: RegionInfo, initial: RegionRecord,
  options: PartCanvasOptions): WorkspaceTemplatePart {
  const workspace = siteWorkspace();
  let parts = documents.get(workspace);
  if (!parts) documents.set(workspace, parts = new Map());
  const id = key(context, region.apiPath);
  let part = parts.get(id);
  if (!part) {
    part = new WorkspaceTemplatePart(context, region, initial, options);
    parts.set(id, part);
  }
  return part;
}
