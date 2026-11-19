/** 共享菜单草稿独立于文章保存，投影子节点只用于现有画布与历史。 */
import {
  __,
  apiFetch,
  ApiError,
  type Block,
  type BlockTree,
  type BlockEditContext,
} from "@netpress/editor-sdk";
import { Fragment, type Node } from "prosemirror-model";
import type { EditorView } from "prosemirror-view";
import { NodeSelection, type Transaction } from "prosemirror-state";
import { closeHistory } from "prosemirror-history";
import { useLayoutEffect, useState } from "preact/hooks";
import type { MountContext } from "./context";
import { blocksToNodes, docToTree, type Codec } from "./serialize/json";
import { findById, newId } from "./serialize/ids";
import type { AppServices } from "./app/services";

export interface MenuRecord {
  id: number;
  title: string;
  body: BlockTree;
  version: number;
  status: string;
}
export interface MenuDraft {
  record: MenuRecord;
  body: BlockTree;
  saved: BlockTree;
  publishPending: boolean;
  title?: string;
  conflict?: boolean;
  savedAt?: number;
}
type Context = MountContext | BlockEditContext;
const menuBodyKeys = new WeakMap<BlockTree, string>();

/** 属性顺序与空子区块在服务端 JSON 和画布树里不同，菜单顺序和内容仍须逐项比较。 */
export function menuBodyKey(body: BlockTree): string {
  const cached = menuBodyKeys.get(body);
  if (cached !== undefined) return cached;
  const blockValue = ({ attrs, children, ...block }: Block): Block => ({
    ...block,
    ...(attrs && Object.keys(attrs).length ? { attrs } : {}),
    ...(children?.length ? { children: children.map(blockValue) } : {}),
  });
  const key = JSON.stringify({ ...body, blocks: body.blocks.map(blockValue) }, (_key, value: unknown) => {
    if (!value || typeof value !== "object" || Array.isArray(value)) return value;
    const record = value as Record<string, unknown>;
    return Object.fromEntries(Object.keys(record).sort().map((name) => [name, record[name]]));
  });
  menuBodyKeys.set(body, key);
  return key;
}

export class NavigationMenus {
  readonly drafts = new Map<number, MenuDraft>();
  readonly errors = new Map<number, string>();
  private readonly loading = new Map<number, Promise<MenuDraft>>();
  private readonly views = new Map<
    EditorView,
    {
      codec: Codec;
      last: Map<string, string>;
      refs: Map<string, number>;
      original: EditorView["props"]["dispatchTransaction"];
    }
  >();
  private readonly listeners = new Set<() => void>();
  private readonly ids = new Map<string, Map<string, string>>();
  private syncing = false;
  busy = false;
  constructor(readonly context: Context) {}
  get editable() {
    return this.context.user.capabilities.includes("site:themes");
  }
  get pending() {
    return [...this.drafts.values()].filter(draft => this.dirty(draft));
  }
  dirty(draft: MenuDraft) {
    return draft.publishPending || draft.title !== undefined || this.bodyDirty(draft);
  }
  bodyDirty(draft: MenuDraft) {
    return menuBodyKey(draft.body) !== menuBodyKey(draft.saved);
  }
  openDocument(record: MenuRecord): MenuDraft {
    let draft = this.drafts.get(record.id);
    if (!draft) {
      draft = { record, body: record.body, saved: record.body, publishPending: false };
      this.drafts.set(record.id, draft);
    } else if (!this.dirty(draft) && !this.busy && record.version > draft.record.version) {
      Object.assign(draft, { record, body: record.body, saved: record.body, conflict: false });
      this.refresh();
    }
    return draft;
  }
  editDocument(draft: MenuDraft, body: BlockTree) {
    if (this.updateBody(draft, body)) this.refresh();
  }
  private updateBody(draft: MenuDraft, body: BlockTree) {
    const key = menuBodyKey(body);
    if (menuBodyKey(draft.body) === key) return false;
    draft.body = menuBodyKey(draft.saved) === key ? draft.saved : body;
    return true;
  }
  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };
  notify = () => {
    for (const listener of this.listeners) listener();
  };
  async list() {
    if (!this.editable) return [];
    const items: MenuRecord[] = [];
    let total = Infinity;
    for (let page = 1; items.length < total; page++) {
      const batch = await apiFetch<{ items: MenuRecord[]; total: number; totalPages?: number }>(
        this.context,
        `${this.context.apiBase}/content/navigation?status=published,draft&context=edit&pageSize=100&page=${page}`,
      );
      if (
        !Array.isArray(batch.items) ||
        !Number.isSafeInteger(batch.total) ||
        batch.total < 0 ||
        (page > 1 && batch.total !== total)
      )
        throw new Error(__("Navigation.MenuLoadFailed"));
      total = batch.total;
      items.push(...batch.items);
      if (items.length > total || (!batch.items.length && items.length < total))
        throw new Error(__("Navigation.MenuLoadFailed"));
    }
    return items;
  }
  load(id: number): Promise<MenuDraft> {
    const existing = this.drafts.get(id);
    if (existing) return Promise.resolve(existing);
    const running = this.loading.get(id);
    if (running) return running;
    if (!this.editable) return Promise.reject(new Error(__("Navigation.MenuLoadFailed")));
    const request = apiFetch<MenuRecord>(
      this.context,
      `${this.context.apiBase}/content/navigation/${id}`,
    )
      .then((record) => {
        if (!record.body || !Array.isArray(record.body.blocks))
          throw new Error(__("Navigation.MenuLoadFailed"));
        const draft = this.openDocument(record);
        this.errors.delete(id);
        this.refresh();
        return draft;
      })
      .catch((error: unknown) => {
        this.errors.set(
          id,
          error instanceof ApiError && error.status === 404
            ? __("Navigation.MenuMissing")
            : __("Navigation.MenuLoadFailed"),
        );
        this.notify();
        throw error;
      })
      .finally(() => this.loading.delete(id));
    this.loading.set(id, request);
    return request;
  }
  async create(classicId?: number) {
    if (!this.editable) throw new Error(__("Navigation.MenuLoadFailed"));
    const record = await apiFetch<MenuRecord>(
      this.context,
      classicId === undefined
        ? `${this.context.apiBase}/content/navigation`
        : `${this.context.apiBase}/navigation-menus/import-classic/${classicId}`,
      {
        method: "POST",
        ...(classicId === undefined
          ? {
              body: {
                title: __("Navigation.DefaultMenuTitle"),
                status: "draft",
                body: { v: 1, blocks: [] },
              },
            }
          : {}),
      },
    );
    this.drafts.set(record.id, {
      record,
      body: record.body,
      saved: record.body,
      publishPending: true,
    });
    this.notify();
    return record;
  }
  async save(draft: MenuDraft, status = "published") {
    if (!this.editable) return;
    if (this.busy) throw new Error(__("Actions.SavingFailed"));
    this.busy = true;
    this.notify();
    const body = draft.body;
    const title = draft.title ?? draft.record.title;
    try {
      const record = await apiFetch<MenuRecord>(
        this.context,
        `${this.context.apiBase}/content/navigation/${draft.record.id}`,
        {
          method: "PUT",
          body: {
            version: draft.record.version,
            title,
            body,
            status,
          },
        },
      );
      const latestTitle = draft.title ?? draft.record.title;
      draft.record = record;
      draft.saved = body;
      if (status === "published") draft.publishPending = false;
      if (latestTitle === title || latestTitle === record.title) delete draft.title;
      else draft.title = latestTitle;
      draft.conflict = false;
      draft.savedAt = Date.now();
    } catch (error) {
      if (error instanceof ApiError && (error.status === 409 || error.status === 412)) {
        draft.conflict = true;
        throw new Error(__("Navigation.MenuConflict"));
      }
      throw error;
    } finally {
      this.busy = false;
      this.notify();
    }
  }
  discard(draft: MenuDraft) {
    draft.publishPending = false;
    draft.body = draft.saved;
    delete draft.title;
    draft.conflict = false;
    this.refresh();
  }
  attach(view: EditorView, codec: Codec) {
    if (!this.editable || this.views.has(view)) return () => {};
    const original = view.props.dispatchTransaction;
    this.views.set(view, { codec, last: new Map(), refs: new Map(), original });
    const dispatch = (transaction: Parameters<NonNullable<typeof original>>[0]) => {
      if (original) original.call(view, transaction);
      else view.updateState(view.state.apply(transaction));
      if (transaction.docChanged)
        this.changed(view, transaction.getMeta("navigationMenuSync") === true);
    };
    view.setProps({ dispatchTransaction: dispatch });
    queueMicrotask(() => {
      if (!view.isDestroyed) this.changed(view, true);
    });
    return () => {
      this.views.delete(view);
      if (!view.isDestroyed && view.props.dispatchTransaction === dispatch)
        view.setProps({
          dispatchTransaction: original ?? ((tr) => view.updateState(view.state.apply(tr))),
        });
    };
  }
  private canonical(node: Node): Node {
    if (node.isText) return node;
    const children: Node[] = [];
    node.forEach((child) => children.push(this.canonical(child)));
    return node.type.create(
      {
        ...node.attrs,
        ...(node.attrs.npMenuSourceId ? { id: node.attrs.npMenuSourceId } : {}),
        npMenuSourceId: null,
      },
      Fragment.from(children),
      node.marks,
    );
  }
  private body(codec: Codec, node: Node) {
    const children: Node[] = [];
    node.forEach((child) => children.push(this.canonical(child)));
    return docToTree(codec, codec.schema.nodes.doc!.create(null, children));
  }
  private projection(codec: Codec, body: BlockTree, owner: string) {
    let ids = this.ids.get(owner);
    if (!ids) {
      ids = new Map();
      this.ids.set(owner, ids);
    }
    const project = (node: Node, labelOf?: string): Node => {
      if (node.isText) return node;
      const canonical = node.attrs.id as string | null;
      const children: Node[] = [];
      node.forEach((child, _offset, index) => children.push(project(child,
        index === 0 && node.type.name === "core_navigation_submenu" ? canonical ?? undefined : undefined)));
      const key = canonical ? JSON.stringify([canonical]) : labelOf ? JSON.stringify([labelOf, "label"]) : null;
      if (key && !ids!.has(key)) ids!.set(key, newId());
      return node.type.create(
        {
          ...node.attrs,
          ...(key ? { id: ids!.get(key), npMenuSourceId: canonical } : {}),
        },
        Fragment.from(children),
        node.marks,
      );
    };
    return Fragment.from(blocksToNodes(codec, body.blocks).map((node) => project(node)));
  }
  private changed(view: EditorView, sync: boolean) {
    const handle = this.views.get(view);
    if (!handle || view.isDestroyed) return;
    let edited = false;
    view.state.doc.descendants((node) => {
      if (node.type.name !== "core_navigation" || node.attrs.ref == null) return true;
      const id = Number(node.attrs.ref),
        owner = String(node.attrs.id);
      const draft = this.drafts.get(id);
      if (!draft) {
        if (!this.errors.has(id)) void this.load(id).catch(() => {});
        return false;
      }
      if (node.attrs.npSharedNavigationEditable) {
        const body = this.body(handle.codec, node),
          value = menuBodyKey(body);
        const previous = handle.last.get(owner);
        if (
          !sync &&
          handle.refs.get(owner) === id &&
          previous !== undefined &&
          previous !== value
        ) {
          edited = this.updateBody(draft, body) || edited;
        }
        handle.last.set(owner, value);
        handle.refs.set(owner, id);
      }
      return false;
    });
    if (edited) this.notify();
    if (!this.syncing) this.refresh();
  }
  private refresh() {
    if (this.syncing) return;
    this.syncing = true;
    try {
      for (const [view, handle] of this.views) {
        if (view.isDestroyed) continue;
        const tr = view.state.tr;
        const selection = view.state.selection;
        const selectedNavigation =
          selection instanceof NodeSelection && selection.node.type.name === "core_navigation"
            ? String(selection.node.attrs.id)
            : null;
        const changes: { node: Node; pos: number }[] = [];
        view.state.doc.descendants((node, pos) => {
          if (node.type.name === "core_navigation" && node.attrs.ref != null) {
            changes.push({ node, pos });
            return false;
          }
          return true;
        });
        for (const { node, pos } of changes.reverse()) {
          const draft = this.drafts.get(Number(node.attrs.ref));
          if (!draft) continue;
          const owner = String(node.attrs.id);
          const value = menuBodyKey(draft.body);
          if (
            node.attrs.npSharedNavigationEditable &&
            menuBodyKey(this.body(handle.codec, node)) === value
          ) {
            // 菜单正文没变时保留节点和父属性历史映射，避免重复同步。
            handle.last.set(owner, value);
            handle.refs.set(owner, Number(node.attrs.ref));
            continue;
          }
          const content = this.projection(handle.codec, draft.body, owner);
          if (!node.attrs.npSharedNavigationEditable) tr.setNodeAttribute(pos, "npSharedNavigationEditable", true);
          const start = node.content.findDiffStart(content);
          if (start !== null) {
            const end = node.content.findDiffEnd(content)!;
            const overlap = Math.max(0, start - Math.min(end.a, end.b));
            tr.replace(pos + 1 + start, pos + 1 + end.a + overlap, node.copy(content).slice(start, end.b + overlap));
          }
          handle.last.set(owner, value);
          handle.refs.set(owner, Number(node.attrs.ref));
        }
        if (tr.docChanged) {
          // 异步水合只恢复当前仍选中的导航，不抢走作者已移到其它区块的焦点。
          const selected = selectedNavigation ? findById(tr.doc, selectedNavigation) : null;
          if (selected) tr.setSelection(NodeSelection.create(tr.doc, selected.pos));
          view.dispatch(tr.setMeta("addToHistory", false).setMeta("navigationMenuSync", true));
        }
      }
    } finally {
      this.syncing = false;
      this.notify();
    }
  }
}
const hubs = new Map<string, NavigationMenus>();
export function navigationMenus(context: Context) {
  const key = `${context.apiBase}:${context.user.id}:${context.user.capabilities.includes("site:themes")}`;
  let hub = hubs.get(key);
  if (!hub) {
    hub = new NavigationMenus(context);
    hubs.set(key, hub);
  }
  return hub;
}
export function useNavigationMenus(app: AppServices) {
  const hub = navigationMenus((app.overlayRoot ?? app).context);
  const [, tick] = useState(0);
  useLayoutEffect(() => hub.subscribe(() => tick((value) => value + 1)), [hub]);
  return hub;
}
export function selectNavigationMenu(view: EditorView, owner: string, ref: number) {
  const found = findById(view.state.doc, owner);
  if (!found || !view.editable || found.node.type.name !== "core_navigation") return false;
  const tr = closeHistory(view.state.tr).replaceWith(
    found.pos,
    found.pos + found.node.nodeSize,
    found.node.type.create({ ...found.node.attrs, ref, npSharedNavigationEditable: false }),
  );
  tr.setSelection(NodeSelection.create(tr.doc, found.pos));
  view.dispatch(tr);
  view.dispatch(closeHistory(view.state.tr));
  return true;
}

/** 投影和菜单内部编辑不触发文章正文、自动保存或模板实体变更。 */
export function isNavigationMenuOnly(codec: Codec, transaction: Transaction) {
  return (
    transaction.docChanged &&
    transaction.doc !== transaction.before &&
    JSON.stringify(docToTree(codec, transaction.before)) ===
      JSON.stringify(docToTree(codec, transaction.doc))
  );
}
