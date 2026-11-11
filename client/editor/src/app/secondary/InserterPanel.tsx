/**
 * 次栏里的区块插入器（照 WordPress 的 editor-inserter-sidebar）：把区块库（inserter/InserterLibrary）接到外壳的服务上——
 * 页签记在界面状态里（ui.inserterTab），插入点来自 ui.insertAt（区块之间的「+」、追加器），插完清掉插入点。
 * 分类面板滑出来时右侧栏自动收起（同 WP：插入器变宽到 630，设置栏让位）。
 */
import { useCallback, useEffect } from "preact/hooks";
import { isEmptyParagraph } from "../../canvas/blocks";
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
  const { doc } = useEditorState(app.store);
  const anchoredAt = ui.insertParentId
    ? groupInsertAt(app.store.canvas.view, ui.insertParentId)
    : ui.insertAt;
  const invalidAnchor = ui.insertParentId !== null && anchoredAt === null;
  // 标题与刚打开的正文没有活动区块。保留空文档首段的替换行为。
  const emptyBody = doc.childCount === 1 && doc.firstChild !== null && isEmptyParagraph(doc.firstChild);
  const at = anchoredAt ?? (app.store.hasBlockSelection || emptyBody ? undefined : doc.content.size);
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
        at={at}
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
          if (!compact) {
            if (app.ui.get().insertAt !== null) app.ui.set({ insertAt: null });
            return;
          }
          const { view } = app.store.canvas;
          const selection = view.state.selection;
          app.ui.set({ secondary: null, insertAt: null });
          // 等全屏次栏解除画布的 inert；有配置字段的区块由画布插件接手。
          if (origin || insertFocusTarget(view)) return;
          view.dom.ownerDocument.defaultView?.requestAnimationFrame(() => {
            if (!view.isDestroyed && view.state.selection.eq(selection) && !view.dom.closest("[inert], [hidden]"))
              view.focus();
          });
        }}
        onPanel={onPanel}
      />
    </div>
  );
}
