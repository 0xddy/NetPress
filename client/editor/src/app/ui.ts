/**
 * 外壳的界面状态（同 WordPress 的 core/interface 与 core/editor 的界面部分）：左侧次栏开的是什么（插入器 / 列表视图，互斥）、
 * 右侧栏开没开与当前标签、发布面板、全屏、设备预览、可视化 / 代码编辑器。几项偏好记在 localStorage（同 WP 的 preferences）。
 */
import { createContext } from "preact";
import { useLayoutEffect, useState } from "preact/hooks";
import { DEFAULT_VIEWPORT_BREAKPOINTS, type ViewportBreakpoints } from "../schema/viewport-styles";
import type { TemplatePartPickerRequest } from "./template-part-actions";
import type { ContentTemplate } from "./data";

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

/** 原生偏好页控制的作者界面行为；不写进文章内容。 */
export interface EditorPreferences {
  readonly showListViewByDefault: boolean;
  readonly showBlockBreadcrumbs: boolean;
  readonly allowRightClickOverrides: boolean;
  readonly enableChoosePatternModal: boolean;
  readonly themeStyles: boolean;
  readonly keepCaretInsideBlock: boolean;
  readonly showIconLabels: boolean;
  readonly mostUsedBlocks: boolean;
  readonly hiddenBlockTypes: readonly string[];
  readonly inactivePanels: readonly string[];
  readonly isPublishSidebarEnabled: boolean;
  readonly customFieldsEnabled: boolean;
}

/** 界面状态。 */
export interface UiState extends EditorPreferences {
  readonly secondary: SecondaryPanel;
  /** 插入器开着时：插到哪个文档位置（区块之间的「+」、追加器）；null 按当前区块算。 */
  readonly insertAt: number | null;
  readonly insertParentId: string | null;
  readonly inserterTab: InserterTab;
  readonly sidebarOpen: boolean;
  readonly sidebarTab: SidebarTab;
  /** 当前批注区域；瞬态，不进入偏好或文章。 */
  readonly notesArea: "all" | "floating" | null;
  readonly notesAvailable: boolean;
  /** 将所有批注入口固定到顶栏，按站点和账号保存。 */
  readonly notesPinned: boolean;
  readonly publishPanel: PublishPanel;
  readonly fullscreen: boolean;
  readonly fixedToolbar: boolean;
  readonly distractionFree: boolean;
  readonly spotlight: boolean;
  /** 当前文档的区段缩小视图，不写入用户偏好。 */
  readonly zoomedOut: boolean;
  /** 当前内容的模板显示布局，独立于正在编辑的正文。 */
  readonly contentTemplate: ContentTemplate | null | undefined;
  /** 按站点、账号、主题和内容类型记住的模板显示开关。 */
  readonly showContentTemplate: boolean;
  readonly device: DeviceType;
  /** 当前主题启用的预览设备，随调色板更新。 */
  readonly viewportBreakpoints: ViewportBreakpoints;
  /** 仅本次编辑会话按设备设置排版。 */
  readonly responsiveStyles: boolean;
  /** 拖动预览后的自定义宽度，null 使用当前设备的默认宽度。 */
  readonly canvasPreviewWidth: number | null;
  readonly mode: "visual" | "code";
  /** 打开的对话框（「keyboard-shortcuts」等）。 */
  readonly modal: string | TemplatePartPickerRequest | null;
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

const PREFERENCE_KEYS = ["sidebarOpen", "fullscreen", "fixedToolbar", "distractionFree", "spotlight",
  "showListViewByDefault", "showBlockBreadcrumbs", "allowRightClickOverrides", "enableChoosePatternModal",
  "themeStyles", "keepCaretInsideBlock", "showIconLabels", "mostUsedBlocks", "hiddenBlockTypes", "inactivePanels",
  "isPublishSidebarEnabled", "customFieldsEnabled", "notesPinned"] as const;
type Prefs = Partial<Pick<UiState, typeof PREFERENCE_KEYS[number]>>;

function readPrefs(key: string): Prefs {
  try {
    const raw = window.localStorage.getItem(key) ?? (key === PREFS_KEY ? null : window.localStorage.getItem(PREFS_KEY));
    const parsed: unknown = raw ? JSON.parse(raw) : {};
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return {};
    const result: Record<string, unknown> = {};
    for (const name of PREFERENCE_KEYS) {
      const value = (parsed as Record<string, unknown>)[name];
      if (name === "hiddenBlockTypes" || name === "inactivePanels") {
        if (Array.isArray(value)) result[name] = [...new Set(value.filter((item): item is string => typeof item === "string"))];
      } else if (typeof value === "boolean") result[name] = value;
    }
    if (result.isPublishSidebarEnabled === undefined)
      result.isPublishSidebarEnabled = window.localStorage.getItem("npe.prepublish") !== "off";
    return result as Prefs;
  } catch {
    return {};
  }
}

function writePrefs(key: string, prefs: Prefs): void {
  try {
    window.localStorage.setItem(key, JSON.stringify(prefs));
  } catch {
    // 无痕模式之类：记不住就算了
  }
}

/** 紧凑视口的侧栏覆盖画布，进入编辑器时先让出写作空间。 */
function compactViewport(): boolean {
  return window.matchMedia?.("(max-width: 782px)").matches ?? false;
}

/** 建界面状态源；sidebar、fullscreen 从偏好里读（缺省都开）。 */
export function createUiStore(initial: Partial<UiState> = {}, preferenceScope?: string, templateScope?: string): UiStore {
  const key = preferenceScope ? `${PREFS_KEY}:${preferenceScope}` : PREFS_KEY;
  const prefs = readPrefs(key);
  const templateKey = preferenceScope && templateScope ? `${key}:template:${templateScope}` : undefined;
  let showContentTemplate = false;
  try {
    showContentTemplate = templateKey !== undefined && window.localStorage.getItem(templateKey) === "on";
  } catch {
    // 浏览器禁用存储时仍可在当前会话切换。
  }
  let state: UiState = {
    secondary: !compactViewport() && prefs.showListViewByDefault && !prefs.distractionFree ? "listView" : null,
    insertAt: null,
    insertParentId: null,
    inserterTab: "blocks",
    sidebarOpen: !compactViewport() && (prefs.sidebarOpen ?? true),
    sidebarTab: "post",
    notesArea: null,
    notesAvailable: false,
    notesPinned: prefs.notesPinned ?? true,
    publishPanel: null,
    fullscreen: prefs.fullscreen ?? true,
    fixedToolbar: prefs.fixedToolbar ?? false,
    distractionFree: prefs.distractionFree ?? false,
    spotlight: prefs.spotlight ?? false,
    zoomedOut: false,
    contentTemplate: undefined,
    showContentTemplate,
    device: "desktop",
    viewportBreakpoints: DEFAULT_VIEWPORT_BREAKPOINTS,
    responsiveStyles: false,
    canvasPreviewWidth: null,
    mode: "visual",
    modal: null,
    lockBlockId: null,
    renameBlockId: null,
    visibilityBlockIds: null,
    showListViewByDefault: prefs.showListViewByDefault ?? false,
    showBlockBreadcrumbs: prefs.showBlockBreadcrumbs ?? true,
    allowRightClickOverrides: prefs.allowRightClickOverrides ?? true,
    enableChoosePatternModal: prefs.enableChoosePatternModal ?? true,
    themeStyles: prefs.themeStyles ?? true,
    keepCaretInsideBlock: prefs.keepCaretInsideBlock ?? false,
    showIconLabels: prefs.showIconLabels ?? false,
    mostUsedBlocks: prefs.mostUsedBlocks ?? false,
    hiddenBlockTypes: prefs.hiddenBlockTypes ?? [],
    inactivePanels: prefs.inactivePanels ?? [],
    isPublishSidebarEnabled: prefs.isPublishSidebarEnabled ?? true,
    customFieldsEnabled: prefs.customFieldsEnabled ?? false,
    ...initial,
  };
  const listeners = new Set<() => void>();
  const store: UiStore = {
    get: () => state,
    set(patch) {
      const next = { ...state, ...patch };
      if (next.device !== "desktop" && next.viewportBreakpoints[next.device] === undefined) {
        next.device = "desktop";
        next.canvasPreviewWidth = null;
      }
      if ("insertAt" in patch && !("insertParentId" in patch)) next.insertParentId = null;
      const compact = compactViewport();
      // 手机设置栏会覆盖已打开的概览，关闭设置后恢复先前的次栏。
      if (PREFERENCE_KEYS.some((name) => name in patch))
        writePrefs(key, {
          ...Object.fromEntries(PREFERENCE_KEYS.map((name) => [name, next[name]])),
          sidebarOpen: compact ? (readPrefs(key).sidebarOpen ?? true) : next.sidebarOpen,
        });
      if (templateKey && "showContentTemplate" in patch) {
        try {
          window.localStorage.setItem(templateKey, next.showContentTemplate ? "on" : "off");
        } catch {
          // 浏览器禁用存储时仍保留当前会话的选择。
        }
      }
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
  useLayoutEffect(() => store.subscribe(() => setTick((t) => t + 1)), [store]);
  return store.get();
}

/** 跨弹出层与画布工具栏共享的按钮标签偏好。 */
export const IconLabelsContext = createContext(false);

export const LIST_VIEW_SHORTCUT_EVENT = "npe:list-view-shortcut";
export const SETTINGS_SHORTCUT_EVENT = "npe:settings-shortcut";
