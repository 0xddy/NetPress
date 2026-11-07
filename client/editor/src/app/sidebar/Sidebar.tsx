/**
 * 右侧设置栏（照 WordPress 的 editor-sidebar / interface-complementary-area）：顶上「文章 | 区块」两个标签 + ×，
 * 下面各自的面板。开合时外层宽度 0 ↔ 280 过渡（.3s cubic-bezier(.6,0,.4,1)），里层固定 280；收起过渡完才卸载。
 * 选中区块时切到「区块」，点标题 / 画布空白处切回「文章」（同 WP 的 useAutoSwitchEditorSidebars）。
 * 「发布前检查」「发布之后」不在这里：它们是外壳级的覆盖层（App.tsx 的 .npe-app__actions），盖在侧栏与顶栏右侧之上。
 */
import { __, _x } from "@netpress/editor-sdk";
import { useEffect, useRef } from "preact/hooks";
import { blockTarget } from "../../canvas/blocks";
import { Button } from "../components/Button";
import { usePresence } from "../components/presence";
import { TabPanel, Tabs } from "../components/Tabs";
import { useApp } from "../services";
import { useUi, type SidebarTab } from "../ui";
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
  const { mounted, isOpen } = usePresence(open, 300, root);

  // 选中区块就切到「区块」标签；没有选中的区块回「文章」
  useEffect(
    () =>
      app.store.subscribe((transaction) => {
        if (!transaction?.selectionSet && !transaction?.docChanged) return;
        const hasBlock = blockTarget(app.store.state) !== null;
        const current = app.ui.get().sidebarTab;
        if (hasBlock && current !== "block" && app.store.canvas.view.hasFocus())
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
      inert={covered}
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
            onClick={() => app.ui.set({ sidebarOpen: false })}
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
