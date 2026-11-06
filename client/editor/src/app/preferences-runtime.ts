import { setCanvasPreferences } from "../canvas/preferences";
import type { AppServices } from "./services";

/** 把界面偏好接到当前画布；偏好事务不改变正文、历史或文章保存状态。 */
export function watchEditorPreferences(app: AppServices, canvasHost: HTMLElement): () => void {
  const { view } = app.store.canvas;
  const previousThemeStyles = canvasHost.getAttribute("data-np-theme-styles");
  const apply = () => {
    if (view.isDestroyed) return;
    const ui = app.ui.get();
    setCanvasPreferences(view, {
      keepCaretInsideBlock: ui.keepCaretInsideBlock,
      allowRightClickOverrides: ui.allowRightClickOverrides,
      hiddenBlockTypes: ui.hiddenBlockTypes,
      mostUsedBlocks: ui.mostUsedBlocks,
      scope: app.data.preferenceScope ?? "",
    });
    const enabled = String(ui.themeStyles);
    if (canvasHost.getAttribute("data-np-theme-styles") !== enabled) canvasHost.setAttribute("data-np-theme-styles", enabled);
  };
  apply();
  const unsubscribe = app.ui.subscribe(apply);
  return () => {
    unsubscribe();
    if (previousThemeStyles === null) canvasHost.removeAttribute("data-np-theme-styles");
    else canvasHost.setAttribute("data-np-theme-styles", previousThemeStyles);
  };
}
