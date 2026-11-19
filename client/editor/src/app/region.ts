/**
 * 区域编辑（42 第 4 周）：同一个外壳编辑主题的一个区域。读写走区域的 REST（`GET / PUT {apiBase}/admin/themes/{id}/regions/{region}`），
 * 外面看起来是一条「已发布」的内容（顶栏右上是「保存」、没有「保存草稿」与发布面板），所以实现成与 PostStore 一样的接口。
 * 没在后台存过的区域打开时是主题的缺省内容。
 */
import { __, ApiError, apiFetch, sprintf, type BlockTree } from "@netpress/editor-sdk";
import type { MountContext } from "../context";
import type { RegionInfo } from "./data";
import {
  emptyPost,
  type FieldsResult,
  type PostRecord,
  type PostState,
  type PostStore,
  type SaveOutcome,
} from "./post";

/** 模板工作台为已保存的模板或组件返回的实体版本。 */
export interface RegionEntityVersion {
  readonly id: number;
  readonly version: number;
}

export interface RegionRecord extends PostRecord {
  readonly entityVersion?: RegionEntityVersion | null;
}

/** 从通用文章存取接口取出区域的版本令牌。 */
export function readRegionEntityVersion(record: RegionRecord): RegionEntityVersion | null {
  return record.entityVersion ?? null;
}

interface RegionJson {
  readonly body?: BlockTree;
  readonly title?: string | null;
  readonly entityVersion?: RegionEntityVersion | null;
  readonly version?: number;
  readonly updatedAt?: string | null;
}

/** 区域当前的内容：存过的，没有就主题缺省，再没有就空。 */
export async function loadRegion(
  context: MountContext,
  region: RegionInfo,
  fetcher?: typeof fetch,
): Promise<RegionRecord> {
  let json: RegionJson = {};
  if (region.versioned || region.saved) {
    try {
      json = await apiFetch<RegionJson>(context, `${context.apiBase}${region.apiPath}`, {
        fetcher,
      });
    } catch (error) {
      if (region.versioned || !(error instanceof ApiError && error.status === 404)) throw error;
    }
  }
  const base = emptyPost("region");
  return {
    ...base,
    title: region.partHistory ? json.title ?? region.label : region.label,
    status: "published",
    body: json.body ?? region.defaultBody ?? base.body,
    version: json.version ?? 0,
    updatedAt: json.updatedAt ?? null,
    ...(region.versioned && { entityVersion: json.entityVersion ?? null }),
  };
}

export interface RegionStoreOptions {
  readonly context: MountContext;
  readonly region: RegionInfo;
  readonly initial: PostRecord;
  readonly getBody: () => BlockTree;
  readonly fetcher?: typeof fetch | undefined;
}

export interface LinkedPartWrite {
  readonly slug: string;
  readonly body: BlockTree;
  readonly entityVersion: RegionEntityVersion | null;
}

export interface LinkedPartSnapshot {
  readonly body: BlockTree;
  readonly entityVersion: RegionEntityVersion | null;
  readonly version: number;
  readonly updatedAt: string | null;
}

export interface LinkedTemplateSave {
  readonly write: {
    readonly path: string;
    readonly draftQuery: string;
    readonly body: BlockTree;
    readonly entityVersion: RegionEntityVersion | null;
  };
  accept(snapshot: LinkedPartSnapshot): void;
  release(): void;
}

export interface LinkedSaveOutcome extends SaveOutcome {
  readonly parts?: Readonly<Record<string, LinkedPartSnapshot>>;
}

export interface RegionStore extends PostStore {
  acceptSaved(snapshot: LinkedPartSnapshot, sentBody: BlockTree, title?: string): void;
  overwritePart(): Promise<SaveOutcome>;
}

/** 建区域存取（PostStore 接口）。 */
export function createRegionStore(options: RegionStoreOptions): RegionStore {
  const listeners = new Set<() => void>();
  let state: PostState = {
    record: options.initial,
    edits: {},
    bodyDirty: options.region.versioned === true && options.region.newTemplate === true,
    saving: null,
    savedAt: null,
    error: null,
    conflict: false,
  };
  const set = (patch: Partial<PostState>) => {
    state = { ...state, ...patch };
    for (const listener of listeners) listener();
  };
  let generation = 0;
  let baseline = JSON.stringify(options.getBody());
  let unsaved = state.bodyDirty;
  const acceptSaved = (snapshot: LinkedPartSnapshot, sentBody: BlockTree, title = state.record.title) => {
    baseline = JSON.stringify(sentBody);
    unsaved = false;
    set({
      record: { ...state.record, ...snapshot, title },
      bodyDirty: JSON.stringify(options.getBody()) !== baseline,
      saving: null,
      savedAt: Date.now(),
      error: null,
      conflict: false,
    });
  };
  const prepareLinkedTemplate = (): LinkedTemplateSave | null => {
    const query = new URLSearchParams(options.region.apiPath.split("?", 2)[1]);
    const path = query.get("path");
    if (state.saving || !path) return null;
    query.delete("path");
    const body = options.getBody();
    const write = { path, draftQuery: query.toString(), body, entityVersion: readRegionEntityVersion(state.record) };
    set({ saving: "save", error: null });
    return {
      write,
      accept: snapshot => acceptSaved(snapshot, body),
      release: () => {
        if (state.saving === "save") set({ saving: null });
      },
    };
  };
  const save = async (parts?: readonly LinkedPartWrite[], overwrite = false): Promise<LinkedSaveOutcome> => {
    if (state.saving) return { ok: false };
    set({ saving: "save", error: null });
    try {
      const latest = overwrite ? await loadRegion(options.context, options.region, options.fetcher) : state.record;
      const entityVersion = readRegionEntityVersion(latest);
      const sent = generation;
      const body = options.getBody();
      const endpoint = `${options.context.apiBase}${options.region.apiPath}`;
      let json: RegionJson;
      let savedParts: LinkedSaveOutcome["parts"];
      if (parts) {
        const [path, query] = endpoint.split("?", 2);
        const result = await apiFetch<{ template: RegionJson; parts: LinkedSaveOutcome["parts"] }>(
          options.context, `${path}/linked${query ? `?${query}` : ""}`, {
            method: "PUT", body: { template: { body, entityVersion }, parts }, fetcher: options.fetcher,
          });
        json = result.template;
        savedParts = result.parts;
      } else {
        json = await apiFetch<RegionJson>(options.context, endpoint, {
          method: "PUT",
          body: options.region.versioned ? { body, entityVersion } : { body },
          fetcher: options.fetcher,
        });
      }
      const record: RegionRecord = {
        ...latest,
        body: json.body ?? latest.body,
        version: json.version ?? latest.version,
        updatedAt: json.updatedAt ?? null,
        ...(options.region.versioned && { entityVersion: json.entityVersion ?? null }),
      };
      baseline = JSON.stringify(body);
      unsaved = false;
      set({
        record,
        bodyDirty: generation !== sent && JSON.stringify(options.getBody()) !== baseline,
        saving: null,
        savedAt: Date.now(),
        conflict: false,
      });
      return { ok: true, status: "published", ...(savedParts ? { parts: savedParts } : {}) };
    } catch (error) {
      const conflict =
        options.region.versioned === true && error instanceof ApiError && error.status === 409;
      const unavailable = options.region.partHistory && error instanceof ApiError && error.status === 404;
      let message = error instanceof Error ? error.message : __("Post.SavingFailed");
      if (options.region.partHistory) {
        if (conflict) message = __("TemplateWorkbench.PartConflict");
        if (unavailable) message = sprintf(__("TemplateWorkbench.PartUnavailable"), options.region.name);
      }
      set({ saving: null, error: message, conflict: conflict || (overwrite && !unavailable) });
      return { ok: false, message };
    }
  };
  return {
    acceptSaved,
    get: () => state,
    current: () => ({ ...state.record, ...state.edits }),
    edit(edits) {
      set({ edits: { ...state.edits, ...edits } });
    },
    markBodyChanged(historyBody) {
      generation++;
      const dirty = unsaved || historyBody === undefined || JSON.stringify(historyBody) !== baseline;
      if (dirty !== state.bodyDirty) set({ bodyDirty: dirty });
    },
    markFieldsChanged: () => false,
    isDirty: () => state.bodyDirty,
    save: () => save(),
    overwritePart: () => options.region.partHistory && state.conflict
      ? save(undefined, true) : Promise.resolve({ ok: false }),
    ...(options.region.versioned ? { saveLinkedTemplate: (parts: readonly LinkedPartWrite[]) => save(parts), prepareLinkedTemplate } : {}),
    trash: () =>
      Promise.resolve({ ok: false, message: __("Region.RegionsCannotBeMovedToTheTrash") }),
    setFieldsProvider(provider: (() => Promise<FieldsResult>) | null) {
      void provider;
    },
    clearConflict() {
      if (state.conflict) set({ conflict: false });
    },
    rebase() {},
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}
