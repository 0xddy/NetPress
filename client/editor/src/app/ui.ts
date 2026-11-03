/**
 * 外壳的界面状态（同 WordPress 的 core/interface 与 core/editor 的界面部分）：左侧次栏开的是什么（插入器 / 列表视图，互斥）、
 * 右侧栏开没开与当前标签、发布面板、全屏、设备预览、可视化 / 代码编辑器。几项偏好记在 localStorage（同 WP 的 preferences）。
 */
import { useEffect, useState } from "preact/hooks";

/** 左侧次栏。 */
export type SecondaryPanel = "inserter" | "listView" | null;

/** 右侧栏的标签。 */
export type SidebarTab = "post" | "block";

/** 发布面板：发布前检查 / 发布之后。 */
export type PublishPanel = "pre" | "post" | "save" | null;

/** 设备预览（画布宽度）。 */
export type DeviceType = "desktop" | "tablet" | "mobile";

/** 插入器的页签。 */
export type InserterTab = "blocks" | "patterns" | "media";

/** 界面状态。 */
export interface UiState {
  readonly secondary: SecondaryPanel;
  /** 插入器开着时：插到哪个文档位置（区块之间的「+」、追加器）；null 按当前区块算。 */
  readonly insertAt: number | null;
  readonly insertParentId: string | null;
  readonly inserterTab: InserterTab;
  readonly sidebarOpen: boolean;
  readonly sidebarTab: SidebarTab;
  readonly publishPanel: PublishPanel;
  readonly fullscreen: boolean;
  readonly fixedToolbar: boolean;
  readonly distractionFree: boolean;
  readonly spotlight: boolean;
  /** 当前文档的区段缩小视图，不写入用户偏好。 */
  readonly zoomedOut: boolean;
  readonly device: DeviceType;
  readonly mode: "visual" | "code";
  /** 打开的对话框（「keyboard-shortcuts」等）。 */
  readonly modal: string | null;
  /** 正在修改锁定选项的区块。 */
  readonly lockBlockId: string | null;
  /** 正在重命名的区块。 */
  readonly renameBlockId: string | null;
  /** 正在设置发布可见性的区块。 */
  readonly visibilityBlockIds: readonly string[] | null;
}

/** 界面状态源。 */
export interface UiStore {
  get(): UiState;
  set(patch: Partial<UiState>): void;
  subscribe(listener: () => void): () => void;
  /** 开合左侧次栏（再点同一个就关）。 */
  toggleSecondary(panel: Exclude<SecondaryPanel, null>, insertAt?: number | null): void;
}

const PREFS_KEY = "npe.preferences";

interface Prefs {
  sidebarOpen?: boolean;
  fullscreen?: boolean;
  fixedToolbar?: boolean;
  distractionFree?: boolean;
  spotlight?: boolean;
}

function readPrefs(): Prefs {
  try {
    const raw = window.localStorage.getItem(PREFS_KEY);
    return raw ? (JSON.parse(raw) as Prefs) : {};
  } catch {
    return {};
  }
}

function writePrefs(prefs: Prefs): void {
  try {
    window.localStorage.setItem(PREFS_KEY, JSON.stringify(prefs));
  } catch {
    // 无痕模式之类：记不住就算了
  }
}

/** 紧凑视口的侧栏覆盖画布，进入编辑器时先让出写作空间。 */
function compactViewport(): boolean {
  return window.matchMedia?.("(max-width: 782px)").matches ?? false;
}

/** 建界面状态源；sidebar、fullscreen 从偏好里读（缺省都开）。 */
export function createUiStore(initial: Partial<UiState> = {}): UiStore {
  const prefs = readPrefs();
  let state: UiState = {
    secondary: null,
    insertAt: null,
    insertParentId: null,
    inserterTab: "blocks",
    sidebarOpen: !compactViewport() && (prefs.sidebarOpen ?? true),
    sidebarTab: "post",
    publishPanel: null,
    fullscreen: prefs.fullscreen ?? true,
    fixedToolbar: prefs.fixedToolbar ?? false,
    distractionFree: prefs.distractionFree ?? false,
    spotlight: prefs.spotlight ?? false,
    zoomedOut: false,
    device: "desktop",
    mode: "visual",
    modal: null,
    lockBlockId: null,
    renameBlockId: null,
    visibilityBlockIds: null,
    ...initial,
  };
  const listeners = new Set<() => void>();
  const store: UiStore = {
    get: () => state,
    set(patch) {
      const next = { ...state, ...patch };
      if ("insertAt" in patch && !("insertParentId" in patch)) next.insertParentId = null;
      const compact = compactViewport();
      // 手机设置栏会覆盖已打开的概览，关闭设置后恢复先前的次栏。
      if (
        patch.sidebarOpen !== undefined ||
        patch.fullscreen !== undefined ||
        patch.fixedToolbar !== undefined ||
        patch.distractionFree !== undefined ||
        patch.spotlight !== undefined
      )
        writePrefs({
          sidebarOpen: compact ? (readPrefs().sidebarOpen ?? true) : next.sidebarOpen,
          fullscreen: next.fullscreen,
          fixedToolbar: next.fixedToolbar,
          distractionFree: next.distractionFree,
          spotlight: next.spotlight,
        });
      state = next;
      for (const listener of listeners) listener();
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    toggleSecondary(panel, insertAt = null) {
      if (state.secondary === panel && insertAt === null)
        store.set({ secondary: null, insertAt: null });
      else store.set({ secondary: panel, insertAt });
    },
  };
  return store;
}

/** 订阅界面状态。 */
export function useUi(store: UiStore): UiState {
  const [, setTick] = useState(0);
  useEffect(() => store.subscribe(() => setTick((t) => t + 1)), [store]);
  return store.get();
}
