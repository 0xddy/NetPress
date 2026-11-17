/**
 * 发布前检查的偏好与顶栏「发布」按钮的去向（同 WordPress 的 isPublishSidebarEnabled）：
 * 勾着「总是显示发布前检查」时点「发布」先开面板，取消勾选后点一下就直接发。偏好记在 localStorage。
 */
import { flushCodeDraft } from "../code-draft";
import { publish } from "../actions";
import type { AppServices } from "../services";

import type { UiStore } from "../ui";

const KEY = "npe.prepublish";

/** 要不要先出发布前检查（默认要）。 */
export function prePublishEnabled(ui?: UiStore): boolean {
  if (ui) return ui.get().isPublishSidebarEnabled;
  try {
    return window.localStorage.getItem(KEY) !== "off";
  } catch {
    return true;
  }
}

/** 记下偏好。 */
export function setPrePublishEnabled(enabled: boolean, ui?: UiStore): void {
  if (ui) { ui.set({ isPublishSidebarEnabled: enabled }); return; }
  try {
    window.localStorage.setItem(KEY, enabled ? "on" : "off");
  } catch {
    // 无痕模式之类：记不住就算了
  }
}

/**
 * 顶栏「发布」按钮该做什么：开着偏好就打开「发布前检查」，关了就直接发。
 * 顶栏只要 `onClick={() => openPublish(app)}`。
 */
export function openPublish(app: AppServices): void {
  if (!flushCodeDraft(app.ui)) return;
  if ((window.matchMedia?.("(max-width: 782px)").matches ?? false) || prePublishEnabled(app.ui)) {
    app.ui.set({ publishPanel: "pre" });
    return;
  }
  void publish(app);
}
