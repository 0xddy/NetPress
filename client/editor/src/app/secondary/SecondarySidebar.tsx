/**
 * 左侧次栏（照 WordPress 的 interface-interface-skeleton__secondary-sidebar）：区块插入器或文档概览（列表视图 / 大纲），
 * 二选一。开合时外层宽度 0 ↔ 350、里层从 -100% 滑到 0（.25s cubic-bezier(.6,0,.4,1)）；收起过渡完才卸载，
 * 收起过程中仍画收起前的那个面板。Esc 关闭插入器后回顶部触发按钮，文档概览回画布。
 */
import { __ } from "@netpress/editor-sdk";
import { useRef } from "preact/hooks";
import { usePresence } from "../components/presence";
import { useApp } from "../services";
import { useUi, type SecondaryPanel } from "../ui";
import { InserterPanel } from "./InserterPanel";
import { ListViewPanel } from "./ListViewPanel";
import "./secondary.css";

/** 次栏。 */
export function SecondarySidebar({ covered = false }: { readonly covered?: boolean } = {}) {
  const app = useApp();
  const ui = useUi(app.ui);
  const { mounted, stage } = usePresence(ui.secondary !== null, 250);
  const last = useRef<SecondaryPanel>(ui.secondary);
  const root = useRef<HTMLDivElement>(null);
  if (ui.secondary !== null) last.current = ui.secondary;
  if (!mounted) return null;
  const panel = ui.secondary ?? last.current;
  const close = () => {
    app.ui.set({ secondary: null, insertAt: null });
    if (panel === "inserter") {
      const ownerDocument = root.current?.ownerDocument;
      const toggle = ownerDocument?.querySelector<HTMLButtonElement>(
        ".npe-header__inserter-toggle",
      );
      if (toggle && !toggle.disabled && !toggle.closest("[inert], [hidden]")) {
        toggle.focus({ preventScroll: true });
        if (ownerDocument?.activeElement === toggle) return;
      }
    }
    app.store.canvas.view.focus();
  };
  return (
    <div
      ref={root}
      inert={covered}
      class={`npe-app__secondary ${stage === "open" ? "is-open" : ""}`}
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
