/**
 * 界面层的状态源：画布每派发一个事务就通知一次，Preact 组件用 useEditorState 订阅重画。
 * 画布之外的界面状态（插入器开没开、列表视图开没开）各组件自己拿着，不进这里。
 */
import type { EditorState, Transaction } from "prosemirror-state";
import { useLayoutEffect, useState } from "preact/hooks";
import type { UiStore } from "../app/ui";
import type { Canvas } from "../canvas/create";
import { setCanvasResponsivePalette } from "../canvas/layout";
import type { MountContext } from "../context";
import { setCanvasPalette } from "../canvas/views/image-duotone";
import { setButtonWidths } from "../canvas/views/button";
import { setShadowPalette } from "../schema/shadow";
import { DEFAULT_VIEWPORT_BREAKPOINTS } from "../schema/viewport-styles";
import { EMPTY_PALETTE, type ThemePalette } from "../inspector/controls/types";
import { nullMediaService, type MediaService } from "../media/service";

/** 编辑器状态源。 */
export interface EditorStore {
  readonly canvas: Canvas;
  /** 宿主给的上下文（API 基址、防伪令牌）；验证页与测试里可以没有。 */
  readonly context: MountContext | null;
  /** 媒体服务（媒体库、上传、嵌入解析、选择器）；没有宿主时是空服务。 */
  readonly media: MediaService;
  /** 当前文档状态。 */
  readonly state: EditorState;
  /** 正文已有作者选中的区块或光标，供画布之外的控件定位。 */
  readonly hasBlockSelection: boolean;
  setBlockSelectionActive(active: boolean): void;
  /** 当前主题的预设（异步取回，取回前是空的）。 */
  readonly palette: ThemePalette;
  /** 换一份预设并通知。 */
  setPalette(palette: ThemePalette): void;
  /** 订阅事务；返回退订函数。整棵树换掉（setTree）时没有事务，参数是 undefined。 */
  subscribe(listener: (transaction?: Transaction) => void): () => void;
  /** 通知订阅者（画布的 onTransaction 调）。 */
  notify(transaction?: Transaction): void;
}

/** 建状态源。 */
export function createStore(
  canvas: Canvas,
  context: MountContext | null,
  media: MediaService = nullMediaService,
  ui?: UiStore,
): EditorStore {
  const listeners = new Set<(transaction?: Transaction) => void>();
  let palette: ThemePalette = EMPTY_PALETTE;
  let hasBlockSelection = false;
  return {
    canvas,
    context,
    media,
    get state() {
      return canvas.view.state;
    },
    get hasBlockSelection() {
      return hasBlockSelection;
    },
    setBlockSelectionActive(active) {
      if (hasBlockSelection === active) return;
      hasBlockSelection = active;
      for (const listener of listeners) listener();
    },
    get palette() {
      return palette;
    },
    setPalette(next) {
      if (canvas.view.isDestroyed) return;
      palette = next;
      canvas.view.dom.classList.toggle(
        "supports-sticky-position",
        next.supportsStickyPosition === true,
      );
      setButtonWidths(canvas.view, next.buttonWidths);
      setShadowPalette(canvas.view.dom, next.shadows);
      setCanvasResponsivePalette(canvas.view, next);
      setCanvasPalette(canvas.events, next);
      if (ui) {
        const current = ui.get().viewportBreakpoints;
        const viewportBreakpoints = next.viewportBreakpoints ?? DEFAULT_VIEWPORT_BREAKPOINTS;
        if (current.mobile !== viewportBreakpoints.mobile || current.tablet !== viewportBreakpoints.tablet)
          ui.set({ viewportBreakpoints });
      }
      for (const listener of listeners) listener();
    },
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    notify(transaction) {
      if (transaction?.selectionSet) hasBlockSelection = true;
      for (const listener of listeners) listener(transaction);
    },
  };
}

/** 订阅文档状态：每个事务之后重画。 */
export function useEditorState(store: EditorStore): EditorState {
  const [, setTick] = useState(0);
  useLayoutEffect(() => store.subscribe(() => setTick((t) => t + 1)), [store]);
  return store.state;
}
