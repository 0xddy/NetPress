/**
 * 右侧设置栏（照 WordPress 的 editor-sidebar / interface-complementary-area）：顶上「文章 | 区块」两个标签 + ×，
 * 下面各自的面板。桌面宽度 0 ↔ 280，窄屏切换时直接显示或移除面板。
 * 选中区块时切到「区块」，点标题 / 画布空白处切回「文章」（同 WP 的 useAutoSwitchEditorSidebars）。
 * 「发布前检查」「发布之后」不在这里：它们是外壳级的覆盖层（App.tsx 的 .npe-app__actions），盖在侧栏与顶栏右侧之上。
 */
import { __, _x } from "@netpress/editor-sdk";
import { useEffect, useLayoutEffect, useRef } from "preact/hooks";
import { blockTarget } from "../../canvas/blocks";
import { Button } from "../components/Button";
import { usePresence } from "../components/presence";
import { TabPanel, Tabs } from "../components/Tabs";
import { useViewportMatch } from "../components/useViewportMatch";
import { useApp } from "../services";
import { SETTINGS_SHORTCUT_EVENT, useUi, type SidebarTab } from "../ui";
import { BlockTab } from "./BlockTab";
import { PostTab } from "./PostTab";
import { RegionTab } from "./RegionTab";
import { TemplatePartTab } from "./TemplatePartTab";
import "../../tokens/wp-sidebar.css";
import "./sidebar.css";

/** 设置栏。 */
export function Sidebar({ covered = false }: { readonly covered?: boolean } = {}) {
  const app = useApp();
  const ui = useUi(app.ui);
  const open = ui.sidebarOpen && ui.notesArea === null;
  const root = useRef<HTMLDivElement>(null);
  const compact = useViewportMatch("(max-width: 782px)");
  const { mounted, isOpen } = usePresence(open, compact ? 0 : 300, root);
  const returnFocus = useRef(false);
  const focusOnOpen = useRef(false);
  const wasCompact = useRef(compact);
  const restoreOnDesktop = useRef(false);

  useLayoutEffect(() => {
    const toggleSettings = () => {
      const current = app.ui.get();
      if (current.sidebarOpen && current.notesArea === null) {
        const sidebar = root.current;
        returnFocus.current = sidebar?.contains(sidebar.ownerDocument.activeElement) ?? false;
        app.ui.set({ sidebarOpen: false });
        return;
      }
      focusOnOpen.current = compact;
      const { view } = app.store.canvas;
      // ProseMirror keeps a default selection even before the author enters the canvas.
      const sidebarTab = current.mode === "visual" && (current.sidebarTab === "block" || view.hasFocus()) &&
        blockTarget(view.state) ? "block" : "post";
      app.ui.set({ sidebarOpen: true, notesArea: null, sidebarTab });
    };
    const { events } = app.store.canvas;
    events.addEventListener(SETTINGS_SHORTCUT_EVENT, toggleSettings);
    return () => events.removeEventListener(SETTINGS_SHORTCUT_EVENT, toggleSettings);
  }, [app, compact]);

  useLayoutEffect(() => {
    if (!isOpen || covered || !focusOnOpen.current) return;
    focusOnOpen.current = false;
    root.current?.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]')?.focus({ preventScroll: true });
  }, [isOpen, covered]);

  useLayoutEffect(() => {
    const changed = wasCompact.current !== compact;
    wasCompact.current = compact;
    if (compact && ui.notesArea !== null) restoreOnDesktop.current = false;
    if (!changed) return;
    if (compact && open) {
      restoreOnDesktop.current = !app.data.siteEditor && !app.data.region;
      const sidebar = root.current;
      returnFocus.current = sidebar?.contains(sidebar.ownerDocument.activeElement) ?? false;
      app.ui.set({ sidebarOpen: false });
    } else if (!compact && restoreOnDesktop.current) {
      restoreOnDesktop.current = false;
      app.ui.set({ sidebarOpen: true });
    }
  }, [app, compact, open, ui.notesArea]);

  useLayoutEffect(() => {
    if (open || !returnFocus.current) return;
    returnFocus.current = false;
    const { view } = app.store.canvas;
    const shell = view.dom.closest(".npe-app");
    if (compact && ui.secondary !== null) {
      const secondary = shell?.querySelector(":scope > .npe-app__body > .npe-app__secondary.is-open");
      const target = secondary?.querySelector<HTMLElement>('.npe-lv__button[tabindex="0"], .npe-ins input[type="search"]') ??
        secondary?.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]');
      target?.focus({ preventScroll: true });
      if (target && view.dom.ownerDocument.activeElement === target) return;
    }
    if (ui.mode === "visual" && ui.sidebarTab === "block" && blockTarget(view.state) && !view.dom.closest("[inert], [hidden]")) {
      view.focus();
      if (view.hasFocus()) return;
    }
    const header = shell?.querySelector(":scope > .npe-app__header");
    const toggle = header?.querySelector<HTMLElement>(".npe-header__sidebar-toggle") ??
      header?.querySelector<HTMLElement>(".npe-more-menu > button");
    toggle?.focus({ preventScroll: true });
  }, [app, compact, open, ui.mode, ui.secondary, ui.sidebarTab]);

  // 选中区块就切到「区块」标签；没有选中的区块回「文章」
  useEffect(
    () =>
      app.store.subscribe((transaction) => {
        if (!transaction?.selectionSet && !transaction?.docChanged) return;
        const { view } = app.store.canvas;
        const active = view.dom.ownerDocument.activeElement;
        const inList = transaction.selectionSet && active?.closest(".npe-list-view-panel") &&
          active.closest(".npe-app") === view.dom.closest(".npe-app");
        const hasBlock = blockTarget(app.store.state) !== null;
        const current = app.ui.get().sidebarTab;
        if (hasBlock && current !== "block" && (view.hasFocus() || inList))
          app.ui.set({ sidebarTab: "block" });
      }),
    [app],
  );

  if (!mounted) return null;
  const tabs: readonly { readonly id: SidebarTab; readonly label: string }[] = [
    { id: "post", label: app.data.type.label },
    { id: "block", label: _x("单个区块", "Sidebar.Block") },
  ];
  return (
    <div
      ref={root}
      inert={covered || !open}
      class={`npe-app__sidebar${isOpen ? " is-open" : ""}`}
      role="region"
      aria-label={__("Sidebar.EditorSettings")}
      tabIndex={-1}
    >
      <div class="npe-app__sidebar-inner">
        <div class="npe-sidebar__tabs">
          <Tabs
            tabs={tabs}
            selected={ui.sidebarTab}
            onSelect={(id) => app.ui.set({ sidebarTab: id as SidebarTab })}
            label={__("CommandPalette.Settings")}
            idPrefix="npe-sidebar"
          />
          <Button
            size="compact"
            icon="close-small"
            label={__("Sidebar.CloseSettings")}
            onClick={() => {
              returnFocus.current = true;
              app.ui.set({ sidebarOpen: false });
            }}
          />
        </div>
        <TabPanel idPrefix="npe-sidebar" id={ui.sidebarTab} class="npe-sidebar__panel">
          {ui.sidebarTab === "post"
            ? app.overlayRoot
              ? <TemplatePartTab />
              : app.data.region ? <RegionTab region={app.data.region} /> : <PostTab />
            : <BlockTab />}
        </TabPanel>
      </div>
    </div>
  );
}
