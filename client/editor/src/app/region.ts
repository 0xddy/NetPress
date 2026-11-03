/**
 * 区域编辑（42 第 4 周）：同一个外壳编辑主题的一个区域。读写走区域的 REST（`GET / PUT {apiBase}/admin/themes/{id}/regions/{region}`），
 * 外面看起来是一条「已发布」的内容（顶栏右上是「保存」、没有「保存草稿」与发布面板），所以实现成与 PostStore 一样的接口。
 * 没在后台存过的区域打开时是主题的缺省内容。
 */
import { __, ApiError, apiFetch, type BlockTree } from "@netpress/editor-sdk";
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

interface RegionJson {
  readonly body?: BlockTree;
  readonly version?: number;
  readonly updatedAt?: string;
}

/** 区域当前的内容：存过的，没有就主题缺省，再没有就空。 */
export async function loadRegion(
  context: MountContext,
  region: RegionInfo,
  fetcher?: typeof fetch,
): Promise<PostRecord> {
  let body: BlockTree = region.defaultBody ?? { v: 1, blocks: [] };
  let version = 0;
  let updatedAt: string | null = null;
  if (region.saved) {
    try {
      const json = await apiFetch<RegionJson>(context, `${context.apiBase}${region.apiPath}`, {
        fetcher,
      });
      body = json.body ?? body;
      version = json.version ?? 0;
      updatedAt = json.updatedAt ?? null;
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 404)) throw error;
    }
  }
  return {
    ...emptyPost("region"),
    title: region.label,
    status: "published",
    body,
    version,
    updatedAt,
  };
}

export interface RegionStoreOptions {
  readonly context: MountContext;
  readonly region: RegionInfo;
  readonly initial: PostRecord;
  readonly getBody: () => BlockTree;
  readonly fetcher?: typeof fetch | undefined;
}

/** 建区域存取（PostStore 接口）。 */
export function createRegionStore(options: RegionStoreOptions): PostStore {
  const listeners = new Set<() => void>();
  let state: PostState = {
    record: options.initial,
    edits: {},
    bodyDirty: false,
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
  const save = async (): Promise<SaveOutcome> => {
    if (state.saving) return { ok: false };
    set({ saving: "save", error: null });
    const sent = generation;
    try {
      const json = await apiFetch<RegionJson>(
        options.context,
        `${options.context.apiBase}${options.region.apiPath}`,
        {
          method: "PUT",
          body: { body: options.getBody() },
          fetcher: options.fetcher,
        },
      );
      set({
        record: {
          ...state.record,
          body: json.body ?? state.record.body,
          version: json.version ?? state.record.version,
          updatedAt: json.updatedAt ?? null,
        },
        bodyDirty: generation !== sent,
        saving: null,
        savedAt: Date.now(),
      });
      return { ok: true, status: "published" };
    } catch (error) {
      const message = error instanceof Error ? error.message : __("Post.SavingFailed");
      set({ saving: null, error: message });
      return { ok: false, message };
    }
  };
  return {
    get: () => state,
    current: () => ({ ...state.record, ...state.edits }),
    edit(edits) {
      set({ edits: { ...state.edits, ...edits } });
    },
    markBodyChanged() {
      generation++;
      if (!state.bodyDirty) set({ bodyDirty: true });
    },
    markFieldsChanged: () => false,
    isDirty: () => state.bodyDirty,
    save: () => save(),
    trash: () =>
      Promise.resolve({ ok: false, message: __("Region.RegionsCannotBeMovedToTheTrash") }),
    setFieldsProvider(provider: (() => Promise<FieldsResult>) | null) {
      void provider;
    },
    clearConflict() {},
    rebase() {},
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  };
}
