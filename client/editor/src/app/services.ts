/**
 * 外壳各部件共用的东西（经 Preact context 往下传，免得一层层递）：画布状态源、界面状态、文章存取、页面数据、
 * 宿主上下文、提示条、读屏播报、自动保存。
 */
import { createContext } from "preact";
import { useContext, useEffect, useState } from "preact/hooks";
import type { Autosave } from "../autosave/autosave";
import type { MountContext } from "../context";
import type { SiteIdentityStore } from "../site-identity";
import type { EditorStore } from "../ui/store";
import type { Notices } from "./components/Snackbars";
import type { EditorPageData } from "./data";
import type { PostState, PostStore } from "./post";
import type { UiStore } from "./ui";
import type { WorkspaceTemplatePart } from "./workspace-template-part";

/** 自动保存的状态（顶栏「正在保存…」）。 */
export interface AutosaveState {
  readonly saving: boolean;
  /** 失败后的显式或新编辑重试仍保留原错误，成功后再清除。 */
  readonly retrying: boolean;
  /** 最近一次自动保存成功的时间。 */
  readonly savedAt: number | null;
  readonly error: string | null;
}

/** 自动保存的状态源。 */
export interface AutosaveHub {
  get(): AutosaveState;
  set(patch: Partial<AutosaveState>): void;
  subscribe(listener: () => void): () => void;
  /** 当前的自动保存（新建的内容第一次保存后才有）。 */
  current: Autosave | null;
}

/** 建自动保存状态源。 */
export function createAutosaveHub(): AutosaveHub {
  let state: AutosaveState = { saving: false, retrying: false, savedAt: null, error: null };
  const listeners = new Set<() => void>();
  return {
    get: () => state,
    set(patch) {
      state = { ...state, ...patch };
      for (const listener of listeners) listener();
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    current: null,
  };
}

/** 外壳的服务。 */
export interface AppServices {
  readonly siteIdentity?: SiteIdentityStore;
  /** 嵌套模板保留文章服务作为独立保存实体。 */
  readonly overlayRoot?: AppServices;
  /** 画布（区块）状态源。 */
  readonly store: EditorStore;
  readonly ui: UiStore;
  readonly post: PostStore;
  readonly data: EditorPageData;
  readonly context: MountContext;
  readonly workspace?: boolean;
  readonly sharedTemplatePart?: WorkspaceTemplatePart;
  readonly sharedNavigation?: boolean;
  readonly notices: Notices;
  readonly announce: (text: string) => void;
  readonly autosave: AutosaveHub;
}

export const AppContext = createContext<AppServices | null>(null);

/** 取外壳服务（只在外壳里用）。 */
export function useApp(): AppServices {
  const app = useContext(AppContext);
  if (!app) throw new Error("useApp 只能在区块编辑器外壳里用"); // i18n: ignore — 开发者诊断。
  return app;
}

/** 订阅文章状态。 */
export function usePost(post: PostStore): PostState {
  const [, setTick] = useState(0);
  useEffect(() => post.subscribe(() => setTick((t) => t + 1)), [post]);
  return post.get();
}

/** 订阅自动保存状态。 */
export function useAutosave(hub: AutosaveHub): AutosaveState {
  const [, setTick] = useState(0);
  useEffect(() => hub.subscribe(() => setTick((t) => t + 1)), [hub]);
  return hub.get();
}

/** 订阅画布在途媒体上传状态。 */
export function usePendingUploads(canvas: EditorStore["canvas"]): boolean {
  const [, setTick] = useState(0);
  useEffect(() => canvas.subscribeUploads(() => setTick((t) => t + 1)), [canvas]);
  return canvas.hasPendingUploads();
}
