import { navigationMenus } from "../navigation-menus";
import { useLayoutEffect } from "preact/hooks";
import { blockRange, blockTarget } from "../canvas/blocks";
import { canRenameBlock } from "../canvas/names";
import { visibilityTargets } from "../canvas/visibility";
import { styleTargets } from "../canvas/styles";
import { pasteStyles } from "../toolbar/styles";
import { isPublished, saveDraft, saveNavigationOverlay, switchEditorMode, update } from "./actions";
import { blockGlobals } from "./block-global";
import { navigationOverlays } from "./navigation-overlays";
import type { AppServices } from "./services";

/** 外壳级快捷键（同 WP 的 core/editor、core/edit-post 注册的那些）。 */
export function useShortcuts(app: AppServices, active: boolean) {
  useLayoutEffect(() => {
    if (!active) return;
    const onKey = (event: KeyboardEvent) => {
      const mod = event.ctrlKey || event.metaKey;
      const key = event.key.toLowerCase();
      const ui = app.ui.get();
      const rename = mod && event.altKey && !event.shiftKey && event.code === "KeyR";
      const visibility = mod && !event.altKey && event.shiftKey && event.code === "KeyH";
      const styles = mod && event.altKey && !event.shiftKey && event.code === "KeyV";
      if (rename || visibility || styles) {
        if (
          ui.modal ||
          ui.lockBlockId ||
          ui.renameBlockId ||
          ui.visibilityBlockIds ||
          ui.mode !== "visual"
        )
          return;
        const element = event.target instanceof Element ? event.target : null;
        // 列表视图按键盘光标所在行处理，可能不同于画布当前选区。
        if (element?.closest(".npe-lv")) return;
        if (!element?.closest('.npe-doc, .npe-wbt, .npe-lv, .npe-breadcrumb, [role="menu"]'))
          return;
        const { view, codec } = app.store.canvas;
        if (styles) {
          const selected = styleTargets(view.state);
          if (!selected.length) return;
          event.preventDefault();
          event.stopImmediatePropagation();
          void pasteStyles(app.store, selected, (text) => {
            app.notices.notify(text);
            app.announce(text);
          });
          return;
        }
        const target = blockRange(view.state) ? null : blockTarget(view.state);
        const targets = visibilityTargets(codec, view.state);
        if (rename ? !target || !canRenameBlock(codec, target.node) : targets.length === 0) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        app.ui.set(
          rename
            ? { renameBlockId: String(target!.node.attrs.id) }
            : { visibilityBlockIds: targets.map((item) => item.id) },
        );
        return;
      }
      if (
        mod &&
        !event.shiftKey &&
        !event.altKey &&
        key === "k" &&
        !app.store.canvas.view.dom.contains(event.target as Node)
      ) {
        event.preventDefault();
        event.stopImmediatePropagation();
        app.ui.set({ modal: ui.modal === "commands" ? null : "commands" });
        return;
      }
      if (mod && event.shiftKey && !event.altKey && event.code === "Backslash") {
        event.preventDefault();
        app.ui.set({ distractionFree: !ui.distractionFree });
        return;
      }
      if (mod && !event.shiftKey && !event.altKey && key === "s") {
        event.preventDefault();
        if (app.overlayRoot) { void saveNavigationOverlay(app); return; }
        if (app.post.get().saving || blockGlobals(app.store).busy || app.store.canvas.relatedDiscussions?.busy) return;
        if (navigationMenus(app.context).pending.length || app.siteIdentity?.pending.length || blockGlobals(app.store).pending || navigationOverlays(app).pending.length || app.store.canvas.relatedDiscussions?.pending.length || ui.publishPanel === "save") {
          app.ui.set({ publishPanel: "save" });
          return;
        }
        if (isPublished(app.post.get().record.status)) {
          if (app.post.isDirty()) void update(app);
        } else void saveDraft(app);
        return;
      }
      if (mod && event.shiftKey && !event.altKey && (event.code === "Comma" || key === ",")) {
        event.preventDefault();
        app.ui.set({ sidebarOpen: !ui.sidebarOpen });
        return;
      }
      if (mod && event.shiftKey && event.altKey && event.code === "KeyM") {
        event.preventDefault();
        switchEditorMode(app, ui.mode === "visual" ? "code" : "visual");
        return;
      }
      if (mod && event.shiftKey && event.altKey && event.code === "KeyF") {
        event.preventDefault();
        app.ui.set({ fullscreen: !ui.fullscreen });
        return;
      }
      if (!mod && event.shiftKey && event.altKey && event.code === "KeyO") {
        event.preventDefault();
        app.ui.toggleSecondary("listView");
        return;
      }
      if (!mod && event.shiftKey && event.altKey && event.code === "KeyH") {
        event.preventDefault();
        app.ui.set({ modal: "keyboard-shortcuts" });
      }
    };
    const openCommands = (event: MouseEvent) => {
      if (!(event.target instanceof Element) || !event.target.closest("[data-np-cmdk-open]"))
        return;
      event.preventDefault();
      event.stopImmediatePropagation();
      app.ui.set({ modal: "commands" });
    };
    document.addEventListener("keydown", onKey, true);
    document.addEventListener("click", openCommands, true);
    return () => {
      document.removeEventListener("keydown", onKey, true);
      document.removeEventListener("click", openCommands, true);
    };
  }, [app, active]);
}
