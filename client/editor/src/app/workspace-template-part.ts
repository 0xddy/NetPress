import { __, type BlockTree, type PreviewTemplatePart } from "@netpress/editor-sdk";
import { closeHistory } from "prosemirror-history";
import type { Transaction } from "prosemirror-state";
import { notifyWorkspace, registerWorkspaceChange, registerWorkspaceSource, siteWorkspace } from "../../../site-workspace";
import { createCanvas, type Canvas } from "../canvas/create";
import type { PluginSupport } from "../canvas/views";
import type { TemplatePartPreviews } from "../canvas/views/types";
import { flushBlockHtml, hasPendingHtml } from "../canvas/inline-html";
import { materializeHooks } from "../canvas/hooked";
import { isFieldEditOnly } from "../bindings/field-edits";
import { QueryFieldDrafts } from "../bindings/query-field-drafts";
import type { MountContext } from "../context";
import { createPluginSupport } from "../main";
import { createMediaService } from "../media/service";
import { isNavigationMenuOnly } from "../navigation-menus";
import { createPatternService } from "../patterns/service";
import { RelatedDiscussions } from "../related-discussions";
import type { BlockDefinition } from "../schema/definitions";
import { SiteIdentityStore } from "../site-identity";
import { createAnnouncer } from "../ui/announce";
import type { RegionInfo, TemplatePartInfo } from "./data";
import type { NavigationOverlays, TemplatePartRecord } from "./navigation-overlays";
import type { SaveOutcome } from "./post";
import { WorkspaceQueryFields } from "./workspace-query-fields";
import { createRegionStore, loadRegion, readRegionEntityVersion, type RegionRecord, type RegionStore } from "./region";

type Workspace = ReturnType<typeof siteWorkspace>;
type IdentityWorkspace = Workspace & { identityStores?: Map<string, SiteIdentityStore> };
const documents = new WeakMap<Workspace, Map<string, WorkspaceTemplatePart>>();
interface WorkspaceSiteServices {
  readonly siteIdentity: SiteIdentityStore;
  readonly relatedDiscussions: RelatedDiscussions;
  readonly queryFieldDrafts: QueryFieldDrafts;
  readonly queryFields: WorkspaceQueryFields;
}
const services = new WeakMap<Workspace, Map<string, WorkspaceSiteServices>>();
const scope = (context: MountContext) => JSON.stringify([context.apiBase, context.user.id]);
const key = (context: MountContext, path: string) => JSON.stringify([context.apiBase, context.user.id, path, null]);
const previewEvent = (partKey: string) => `template-part-preview:${partKey}`;
const identityFieldLabels = {
  name: () => __("SetupPage.SiteTitle"),
  description: () => __("SiteIdentity.Tagline"),
  logoId: () => __("SiteLogo.Title"),
  iconId: () => __("SiteIcon.Title"),
} as const;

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
    const relatedDiscussions = new RelatedDiscussions(context);
    const queryFieldDrafts = new QueryFieldDrafts();
    store = {
      siteIdentity: workspaceIdentity(context), relatedDiscussions, queryFieldDrafts,
      queryFields: new WorkspaceQueryFields(context, queryFieldDrafts, relatedDiscussions),
    };
    stores.set(id, store);
  }
  return store;
}

function workspaceIdentity(context: MountContext): SiteIdentityStore {
  const workspace = siteWorkspace() as IdentityWorkspace;
  const stores = workspace.identityStores ??= new Map();
  const id = scope(context);
  const existing = stores.get(id);
  if (existing) return existing;

  const identity = new SiteIdentityStore(context);
  stores.set(id, identity);
  workspace.identityPreview = () => identity.pending.length > 0 ? identity.get() : undefined;
  identity.subscribe(notifyWorkspace);
  registerWorkspaceSource(() => identity.pending.map(field => {
    const label = identityFieldLabels[field]();
    return {
      key: key(context, `site-identity:${field}`),
      label,
      title: () => field === "name" || field === "description" ? identity.get()[field] || label : label,
      dirty: () => identity.pending.includes(field),
      async save() { await identity.save([field]); return true; },
    };
  }));
  return identity;
}

/** 被动引用跟随实体的正文和保存版本，即使当前画布未打开该部件。 */
export function workspaceTemplatePartPreviews(context: MountContext, parts: readonly TemplatePartInfo[]): TemplatePartPreviews {
  const workspace = siteWorkspace();
  const keys = new Map(parts.map(part => [part.name, key(context, part.apiPath)]));
  return {
    get(slug) {
      const partKey = keys.get(slug);
      return partKey ? documents.get(workspace)?.get(partKey)?.preview : undefined;
    },
    subscribe(slug, listener) {
      const partKey = keys.get(slug);
      if (!partKey) return undefined;
      const event = previewEvent(partKey);
      workspace.events.addEventListener(event, listener);
      return () => workspace.events.removeEventListener(event, listener);
    },
  };
}

/** 同一个部件在模板和独立编辑器中使用同一文档、历史和保存版本。 */
export class WorkspaceTemplatePart {
  readonly host = document.createElement("div");
  readonly canvas: Canvas;
  readonly post: RegionStore;
  private readonly listeners = new Set<(transaction: Transaction) => void>();
  private readonly linked = new Map<NavigationOverlays, () => boolean>();
  private previewSnapshot: PreviewTemplatePart | undefined;

  get preview(): PreviewTemplatePart | undefined { return this.previewSnapshot; }

  constructor(context: MountContext, region: RegionInfo, initial: RegionRecord, options: PartCanvasOptions) {
    const { definitions } = options;
    const plugins = createPluginSupport(context, { id: null, type: null }, options.bindingEditors);
    plugins.preview.setContext?.({ contentId: region.sampleContentId ?? null, contentType: null,
      templateSlug: region.templateSlug ?? region.name });
    const known = new Map(definitions.map(definition => [definition.name, definition]));
    const media = createMediaService(context, undefined, null, options.imageDefaultSize);
    const event = previewEvent(key(context, region.apiPath));
    const publishPreview = (body?: BlockTree) => {
      this.previewSnapshot = { slug: region.name, revision: (this.previewSnapshot?.revision ?? 0) + 1, body };
      siteWorkspace().events.dispatchEvent(new Event(event));
    };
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
        if (this.post && transaction.docChanged && !isFieldEditOnly(transaction) && !isNavigationMenuOnly(this.canvas.codec, transaction)) {
          const body = this.canvas.getTree();
          this.post.markBodyChanged(body);
          if (this.post.get().bodyDirty) publishPreview(body);
          else if (this.previewSnapshot?.body) publishPreview();
        }
        for (const listener of this.listeners) listener(transaction);
      },
    });
    const canvas = this.canvas;
    const store = createRegionStore({ context, region, initial, getBody: () => canvas.getTree() });
    const persist = async (write: () => Promise<SaveOutcome>): Promise<SaveOutcome> => {
      if (this.hasLinkedChanges) return { ok: false, message: __("TemplateWorkbench.LinkedMove") };
      if (!flushBlockHtml(canvas.view, canvas.codec)) return { ok: false };
      const result = await write();
      if (result.ok) canvas.view.dispatch(closeHistory(canvas.view.state.tr));
      return result;
    };
    this.post = {
      ...store,
      isDirty: () => store.isDirty() || hasPendingHtml(canvas.view.state),
      save: (kind, status) => persist(() => store.save(kind, status)),
      overwritePart: () => persist(store.overwritePart),
    };
    let lastSaved = this.post.get().record;
    this.post.subscribe(() => {
      const { record, bodyDirty } = this.post.get();
      if (record !== lastSaved) {
        lastSaved = record;
        publishPreview(bodyDirty ? this.canvas.getTree() : undefined);
      }
      notifyWorkspace();
    });
    let pendingHtml = false;
    this.subscribe(() => {
      const next = hasPendingHtml(canvas.view.state);
      if (next === pendingHtml) return;
      pendingHtml = next;
      notifyWorkspace();
    });
    const saveWorkspacePart = async (write: () => Promise<SaveOutcome>) => {
      const result = await write();
      if (!result.ok && result.message) throw new Error(result.message);
      return result.ok;
    };
    registerWorkspaceChange({
      key: key(context, region.apiPath),
      label: __("Navigation.TemplatePart"),
      title: () => this.post.current().title,
      dirty: () => this.post.isDirty() && !this.hasLinkedChanges,
      save: () => saveWorkspacePart(() => this.post.save("save")),
      conflictResolution: {
        available: () => this.post.get().conflict && !this.hasLinkedChanges,
        overwrite: () => saveWorkspacePart(this.post.overwritePart),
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

  acceptRestore(record: TemplatePartRecord): void {
    if (this.canvas.view.isDestroyed) return;
    this.canvas.setTree(materializeHooks(this.canvas.codec.definitions, record.body, null));
    this.post.acceptSaved(record, this.canvas.getTree(), record.title ?? undefined);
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
