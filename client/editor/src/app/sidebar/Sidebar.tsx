/**
 * 右侧设置栏（照 WordPress 的 editor-sidebar / interface-complementary-area）：顶上「文章 | 区块」两个标签 + ×，
 * 下面各自的面板。开合时外层宽度 0 ↔ 280 过渡（.3s cubic-bezier(.6,0,.4,1)），里层固定 280；收起过渡完才卸载。
 * 选中区块时切到「区块」，点标题 / 画布空白处切回「文章」（同 WP 的 useAutoSwitchEditorSidebars）。
 * 「发布前检查」「发布之后」面板开着时占住整个侧栏（同 WP 的 PostPublishPanel 盖在侧栏上）。
 */
import { useEffect } from "preact/hooks";
import { blockTarget } from "../../canvas/blocks";
import { Button } from "../components/Button";
import { usePresence } from "../components/presence";
import { TabPanel, Tabs } from "../components/Tabs";
import { useApp } from "../services";
import { useUi, type SidebarTab } from "../ui";
import { BlockTab } from "./BlockTab";
import { PostTab } from "./PostTab";
import { PublishPanel } from "./PublishPanel";
import "../../tokens/wp-sidebar.css";
import "./sidebar.css";

const TABS: readonly { readonly id: SidebarTab; readonly label: string }[] = [
  { id: "post", label: "文章" },
  { id: "block", label: "区块" },
];

/** 设置栏。 */
export function Sidebar() {
  const app = useApp();
  const ui = useUi(app.ui);
  const open = ui.sidebarOpen || ui.publishPanel !== null;
  const { mounted, stage } = usePresence(open, 300);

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
  const tabs = TABS.map((tab) =>
    tab.id === "post" ? { ...tab, label: app.data.type.label } : tab,
  );
  return (
    <div
      class={`npe-app__sidebar ${stage === "open" ? "is-open" : ""}`}
      role="region"
      aria-label={ui.publishPanel ? "发布" : "编辑器设置"}
      tabIndex={-1}
    >
      <div class="npe-app__sidebar-inner">
        {ui.publishPanel ? (
          <PublishPanel />
        ) : (
          <>
            <div class="npe-sidebar__tabs">
              <Tabs
                tabs={tabs}
                selected={ui.sidebarTab}
                onSelect={(id) => app.ui.set({ sidebarTab: id as SidebarTab })}
                label="设置"
                idPrefix="npe-sidebar"
              />
              <Button
                size="compact"
                icon="close-small"
                label="关闭设置"
                onClick={() => app.ui.set({ sidebarOpen: false })}
              />
            </div>
            <TabPanel idPrefix="npe-sidebar" id={ui.sidebarTab} class="npe-sidebar__panel">
              {ui.sidebarTab === "post" ? <PostTab /> : <BlockTab />}
            </TabPanel>
          </>
        )}
      </div>
    </div>
  );
}
