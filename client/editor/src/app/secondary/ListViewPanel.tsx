/**
 * 次栏里的文档概览（照 WordPress 的 editor-list-view-sidebar）：页签「列表显示 / 大纲」+ ×，
 * 下面是整篇的区块树或标题大纲。页签与关闭按钮同一行（48 高），内容区自己滚。
 */
import { toggleBlockHtml } from "../../canvas/inline-html";
import { __ } from "@netpress/editor-sdk";
import { useState } from "preact/hooks";
import { ListView } from "../../list-view/ListView";
import { DocumentOutline } from "../../list-view/DocumentOutline";
import { CreatePatternDialog } from "../../patterns/CreatePatternDialog";
import { Button } from "../components/Button";
import { TabPanel, Tabs } from "../components/Tabs";
import { useApp } from "../services";

/** 文档概览面板。 */
export function ListViewPanel({ onClose }: { readonly onClose: () => void }) {
  const TABS = [
    { id: "list", label: __("ListViewPanel.ListView") },
    { id: "outline", label: __("ListViewPanel.Outline") },
  ];
  const app = useApp();
  const [tab, setTab] = useState("list");
  const [creating, setCreating] = useState<{ from: number; to: number } | null>(null);
  return (
    <div class="npe-list-view-panel">
      <div class="npe-secondary__head">
        <Tabs
          tabs={TABS}
          selected={tab}
          onSelect={setTab}
          label={__("Header.DocumentOverview")}
          idPrefix="npe-lv-tab"
        />
        <Button size="compact" icon="close-small" label={__("Common.Close")} onClick={onClose} />
      </div>
      <TabPanel idPrefix="npe-lv-tab" id={tab} class="npe-list-view-panel__body">
        {tab === "list" && (
          <ListView
            store={app.store}
            announce={app.announce}
            onCreatePattern={setCreating}
            onLockBlock={(lockBlockId) => app.ui.set({ lockBlockId })}
            onRenameBlock={(renameBlockId) => app.ui.set({ renameBlockId })}
            onEditBlockHtml={(id) =>
              toggleBlockHtml(app.store.canvas.view, app.store.canvas.codec, id)
            }
            onVisibilityBlock={(visibilityBlockIds) => app.ui.set({ visibilityBlockIds })}
            onBrowseAll={(at) => app.ui.toggleSecondary("inserter", at)}
          />
        )}
        {tab === "outline" ? <DocumentOutline store={app.store} /> : null}
      </TabPanel>
      {creating && (
        <CreatePatternDialog
          store={app.store}
          from={creating.from}
          to={creating.to}
          onClose={() => setCreating(null)}
          announce={app.announce}
        />
      )}
    </div>
  );
}
