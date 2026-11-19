/**
 * 左侧次栏（照 WordPress 的 interface-interface-skeleton__secondary-sidebar）：区块插入器或文档概览（列表视图 / 大纲），
 * 二选一。开合时外层宽度 0 ↔ 350、里层从 -100% 滑到 0（.25s cubic-bezier(.6,0,.4,1)）；收起过渡完才卸载，
 * 收起过程中仍画收起前的那个面板。关闭插入器和文档概览时回各自的顶部触发按钮。
 */
import { __ } from "@netpress/editor-sdk";
import { useCallback, useLayoutEffect, useRef } from "preact/hooks";
import { usePresence } from "../components/presence";
import { useApp } from "../services";
import { LIST_VIEW_SHORTCUT_EVENT, useUi, type SecondaryPanel } from "../ui";
import { InserterPanel } from "./InserterPanel";
import { ListViewPanel } from "./ListViewPanel";
import "./secondary.css";

/** 次栏。 */
export function SecondarySidebar({ covered = false }: { readonly covered?: boolean } = {}) {
  const app = useApp();
  const ui = useUi(app.ui);
  const root = useRef<HTMLDivElement>(null);
  const { mounted, isOpen } = usePresence(ui.secondary !== null, 250, root);
  const last = useRef<SecondaryPanel>(ui.secondary);
  if (ui.secondary !== null) last.current = ui.secondary;
  const panel = ui.secondary ?? last.current;
  const close = useCallback(() => {
    app.ui.set({ secondary: null, insertAt: null });
    const selector = panel === "inserter" ? ".npe-header__inserter-toggle" : ".npe-header__overview-toggle";
    const header = root.current?.closest(".npe-app")?.querySelector(":scope > .npe-app__header");
    const toggle = header?.querySelector<HTMLButtonElement>(selector) ??
      header?.querySelector<HTMLButtonElement>(".npe-more-menu > button");
    if (toggle && !toggle.disabled && !toggle.closest("[inert], [hidden]")) {
      toggle.focus({ preventScroll: true });
      if (toggle.ownerDocument.activeElement === toggle) return;
    }
    app.store.canvas.view.focus();
  }, [app, panel]);
  useLayoutEffect(() => {
    if (ui.secondary !== "listView" || covered) return;
    const focusOverview = () => {
      const region = root.current;
      if (!region || region.closest("[inert], [hidden]")) return;
      if (region.contains(region.ownerDocument.activeElement)) {
        close();
        return;
      }
      const target = region.querySelector<HTMLElement>('.npe-lv__button[tabindex="0"]') ??
        region.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]');
      target?.focus({ preventScroll: true });
    };
    const { events } = app.store.canvas;
    events.addEventListener(LIST_VIEW_SHORTCUT_EVENT, focusOverview);
    return () => events.removeEventListener(LIST_VIEW_SHORTCUT_EVENT, focusOverview);
  }, [app, close, covered, ui.secondary]);
  if (!mounted) return null;
  return (
    <div
      ref={root}
      inert={covered || ui.secondary === null}
      class={`npe-app__secondary${isOpen ? " is-open" : ""}`}
      role="region"
      aria-label={
        panel === "inserter" ? __("SecondarySidebar.BlockLibrary") : __("Header.DocumentOverview")
      }
      tabIndex={-1}
      onKeyDown={(event) => {
        if (event.key !== "Escape" || event.defaultPrevented) return;
        event.preventDefault();
        close();
      }}
    >
      <div class="npe-app__secondary-inner">
        {panel === "inserter" ? (
          <InserterPanel onClose={close} />
        ) : (
          <ListViewPanel onClose={close} />
        )}
      </div>
    </div>
  );
}
