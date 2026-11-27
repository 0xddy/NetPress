import { canCreateNote, requestNote } from "../canvas/editor-notes";
import { navigationMenus } from "../navigation-menus";
import { useLayoutEffect } from "preact/hooks";
import { blockRange, blockTarget } from "../canvas/blocks";
import { canRenameBlock } from "../canvas/names";
import { visibilityTargets } from "../canvas/visibility";
import { styleTargets } from "../canvas/styles";
import { pasteStyles } from "../toolbar/styles";
import { blockedByUploads, isPublished, saveDraft, saveNavigationOverlay, switchEditorMode, update, workspaceNeedsReview } from "./actions";
import { flushCodeDraft } from "./code-draft";
import { blockGlobals } from "./block-global";
import { navigationOverlays } from "./navigation-overlays";
import type { AppServices } from "./services";
import { isEditorAccessShortcut } from "./shortcut-platform";
import { LIST_VIEW_SHORTCUT_EVENT, SETTINGS_SHORTCUT_EVENT } from "./ui";
import { openWorkspaceReview, pendingWorkspaceChanges } from "../../../site-workspace";

/** 外壳级快捷键（同 WP 的 core/editor、core/edit-post 注册的那些）。 */
export function useShortcuts(app: AppServices, active: boolean) {
  useLayoutEffect(() => {
    if (!active) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.defaultPrevented) return;
      const mod = event.ctrlKey || event.metaKey;
      const key = event.key.toLowerCase();
      const ui = app.ui.get();
      const element = event.target instanceof Element ? event.target : null;
      const { view, events } = app.store.canvas;
      const access = isEditorAccessShortcut(event);
      const panelBlocked = () => event.isComposing || view.composing || ui.modal ||
        ui.lockBlockId || ui.renameBlockId || ui.visibilityBlockIds ||
        element?.closest('[role="dialog"], dialog[open], [inert], iframe');
      const regionKey = event.ctrlKey && !event.metaKey && !event.altKey &&
        (event.code === "Backquote" || event.key === "`" || event.key === "~");
      const regionAlias = access && (event.code === "KeyN" || event.code === "KeyP");
      if (regionKey || regionAlias) {
        if (panelBlocked()) return;
        const shell = element?.closest<HTMLElement>(".npe-app");
        if (!shell) return;
        const visible = (node: HTMLElement) => {
          for (let current: HTMLElement | null = node; current; current = current.parentElement) {
            const style = getComputedStyle(current);
            if (current.hidden || current.inert || current.hasAttribute("inert") || current.getAttribute("aria-hidden") === "true" ||
              style.display === "none" || style.visibility === "hidden") return false;
          }
          return true;
        };
        const regions = [...shell.querySelectorAll<HTMLElement>('[role="region"]')]
          .filter(node => node.closest(".npe-app") === shell &&
            !node.parentElement?.closest('[role="region"]') && visible(node));
        const current = regions.findIndex(node => node === element || node.contains(element));
        if (current < 0 || regions.length < 2) return;
        const previous = regionAlias ? event.code === "KeyP" : event.shiftKey;
        const next = regions[(current + (previous ? -1 : 1) + regions.length) % regions.length]!;
        if (!next.hasAttribute("tabindex")) next.tabIndex = -1;
        next.focus();
        event.preventDefault();
        event.stopImmediatePropagation();
        return;
      }
      // 批注编辑器自己处理富文本与提交键；区域轮换仍在上方统一处理。
      if (element?.closest(".npe-notes")) return;
      if (!mod && event.altKey && !event.shiftKey && event.code === "KeyL") {
        if (ui.modal || ui.mode !== "visual" || event.isComposing || app.store.canvas.view.composing ||
          !element?.closest(".npe-doc") || element.closest('input, textarea, select, [role="dialog"], [inert]')) return;
        const collapse = new Event("npe:collapse-list-view", { cancelable: true });
        app.store.canvas.events.dispatchEvent(collapse);
        if (collapse.defaultPrevented) {
          event.preventDefault();
          event.stopImmediatePropagation();
        }
        return;
      }
      if (mod && event.altKey && !event.shiftKey && event.code === "KeyM") {
        if (event.isComposing || app.store.canvas.view.composing || !canCreateNote(app) ||
          !element?.closest('.npe-doc, .npe-wbt, .npe-breadcrumb, [role="menu"]') ||
          element.closest('input, textarea, [role="dialog"], [inert]')) return;
        event.preventDefault(); event.stopImmediatePropagation(); requestNote(app); return;
      }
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
        if (!flushCodeDraft(app.ui) || blockedByUploads(app)) return;
        if ((app.post.get().record.id !== null || app.overlayRoot) && workspaceNeedsReview(app, pendingWorkspaceChanges().length)) {
          openWorkspaceReview();
          return;
        }
        if (app.overlayRoot) { void saveNavigationOverlay(app); return; }
        if (app.post.get().saving || blockGlobals(app.store).busy || app.store.canvas.relatedDiscussions?.busy) return;
        const overlays = navigationOverlays(app);
        if (navigationMenus(app.context).pending.length || app.siteIdentity?.pending.length || blockGlobals(app.store).pending ||
            overlays.pending.length || overlays.linkedParts.size || app.store.canvas.relatedDiscussions?.pending.length || ui.publishPanel === "save") {
          app.ui.set({ publishPanel: "save" });
          return;
        }
        if (isPublished(app.post.get().record.status)) {
          if (app.post.isDirty()) void update(app);
        } else void saveDraft(app);
        return;
      }
      if (mod && event.shiftKey && !event.altKey && (event.code === "Comma" || key === ",")) {
        if (panelBlocked() || event.repeat || ui.distractionFree || ui.publishPanel) return;
        const shell = view.dom.closest(".npe-app");
        if (!element || !shell || (element.closest(".npe-app") !== shell && element !== shell.ownerDocument.body)) return;
        event.preventDefault();
        events.dispatchEvent(new Event(SETTINGS_SHORTCUT_EVENT));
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
      if (access && event.code === "KeyO") {
        const shell = view.dom.closest(".npe-app");
        if (!element || !shell || (element.closest(".npe-app") !== shell && element !== shell.ownerDocument.body) ||
          event.repeat || panelBlocked() || ui.publishPanel || ui.mode !== "visual" || ui.distractionFree) return;
        event.preventDefault();
        if (ui.secondary === "listView") events.dispatchEvent(new Event(LIST_VIEW_SHORTCUT_EVENT));
        else app.ui.toggleSecondary("listView");
        return;
      }
      if (access && event.code === "KeyH") {
        if (event.repeat || event.isComposing || view.composing) return;
        const closing = ui.modal === "keyboard-shortcuts" && element?.closest(".npe-shortcuts");
        if (!closing && (panelBlocked() || ui.publishPanel)) return;
        event.preventDefault();
        app.ui.set({ modal: closing ? null : "keyboard-shortcuts" });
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
