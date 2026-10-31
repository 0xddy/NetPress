/**
 * 次栏里的区块插入器（照 WordPress 的 editor-inserter-sidebar）：把区块库（inserter/InserterLibrary）接到外壳的服务上——
 * 页签记在界面状态里（ui.inserterTab），插入点来自 ui.insertAt（区块之间的「+」、追加器），插完清掉插入点。
 * 分类面板滑出来时右侧栏自动收起（同 WP：插入器变宽到 630，设置栏让位）。
 */
import { useCallback } from "preact/hooks";
import { InserterLibrary } from "../../inserter/InserterLibrary";
import { useApp, usePost } from "../services";
import { useUi, type InserterTab } from "../ui";

/** 插入器面板。 */
export function InserterPanel({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const ui = useUi(app.ui);
  const post = usePost(app.post);

  const onPanel = useCallback(
    (mounted: boolean) => {
      if (mounted && app.ui.get().sidebarOpen) app.ui.set({ sidebarOpen: false });
    },
    [app],
  );

  return (
    <div class="npe-secondary__fill npe-inserter-panel">
      <InserterLibrary
        store={app.store}
        at={ui.insertAt ?? undefined}
        tab={ui.inserterTab}
        onTab={(tab: InserterTab) => app.ui.set({ inserterTab: tab })}
        onClose={onClose}
        announce={app.announce}
        contentId={post.record.id}
        onInserted={() => {
          if (app.ui.get().insertAt !== null) app.ui.set({ insertAt: null });
        }}
        onPanel={onPanel}
      />
    </div>
  );
}
