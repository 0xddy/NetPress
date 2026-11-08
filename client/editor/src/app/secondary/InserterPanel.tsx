/**
 * 次栏里的区块插入器（照 WordPress 的 editor-inserter-sidebar）：把区块库（inserter/InserterLibrary）接到外壳的服务上——
 * 页签记在界面状态里（ui.inserterTab），插入点来自 ui.insertAt（区块之间的「+」、追加器），插完清掉插入点。
 * 分类面板滑出来时右侧栏自动收起（同 WP：插入器变宽到 630，设置栏让位）。
 */
import { useCallback, useEffect } from "preact/hooks";
import { insertFocusTarget } from "../../canvas/inserted-block-focus";
import { groupInsertAt } from "../../canvas/group-appender";
import { useEditorState } from "../../ui/store";
import { InserterLibrary } from "../../inserter/InserterLibrary";
import { useApp, usePost } from "../services";
import { openTemplatePartInserter, templateParts, TEMPLATE_PART_BLOCK } from "../template-part-actions";
import { useUi, type InserterTab } from "../ui";
import { useViewportMatch } from "../components/useViewportMatch";

/** 插入器面板。 */
export function InserterPanel({ onClose }: { readonly onClose: () => void }) {
  const app = useApp();
  const ui = useUi(app.ui);
  const post = usePost(app.post);
  const compact = useViewportMatch("(max-width: 781px)");
  useEditorState(app.store);
  const anchoredAt = ui.insertParentId
    ? groupInsertAt(app.store.canvas.view, ui.insertParentId)
    : ui.insertAt;
  const invalidAnchor = ui.insertParentId !== null && anchoredAt === null;
  useEffect(() => {
    if (invalidAnchor) app.ui.set({ secondary: null, insertAt: null });
  }, [invalidAnchor, app]);

  const onPanel = useCallback(
    (mounted: boolean) => {
      if (mounted && app.ui.get().sidebarOpen) app.ui.set({ sidebarOpen: false });
    },
    [app],
  );

  if (invalidAnchor) return null;
  return (
    <div class="npe-secondary__fill npe-inserter-panel">
      <InserterLibrary
        store={app.store}
        at={anchoredAt ?? undefined}
        tab={ui.inserterTab}
        onTab={(tab: InserterTab) => app.ui.set({ inserterTab: tab })}
        onClose={onClose}
        announce={app.announce}
        contentId={post.record.id}
        blockChooser={templateParts(app).length ? {
          type: TEMPLATE_PART_BLOCK,
          open: (at, onInserted) => openTemplatePartInserter(app, at, onInserted),
        } : undefined}
        onInserted={(origin) => {
          if (compact && (origin || insertFocusTarget(app.store.canvas.view))) {
            // 插入后焦点交给区块配置。手动收起时才回工具栏入口。
            app.ui.set({ secondary: null, insertAt: null });
          } else if (app.ui.get().insertAt !== null) app.ui.set({ insertAt: null });
        }}
        onPanel={onPanel}
      />
    </div>
  );
}
