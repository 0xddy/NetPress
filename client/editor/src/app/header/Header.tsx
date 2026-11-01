/**
 * 顶栏（照 WordPress 的 editor-header）：五列网格——返回 ‹ | 文档工具（插入器 + 撤销 / 重做 + 文档概览）|
 * 文档栏（「标题 · 文章」，点开命令面板）| 保存状态、预览、设置、主按钮、⋮。
 * 插入器开关开着时图标转 45° 变 ×（200ms cubic-bezier(.165,.84,.44,1)）。按钮 mousedown 不抢画布焦点。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { useEditorState } from "../../ui/store";
import { Button } from "../components/Button";
import { useApp, usePost } from "../services";
import { useUi } from "../ui";
import { MoreMenu } from "./MoreMenu";
import { PreviewDropdown } from "./PreviewDropdown";
import { PublishButton } from "./PublishButton";
import { SavedState } from "./SavedState";

const keep = (event: MouseEvent) => event.preventDefault();

/** 文档工具。 */
function DocumentTools() {
  const app = useApp();
  const ui = useUi(app.ui);
  const state = useEditorState(app.store);
  const { view } = app.store.canvas;
  const run = (command: typeof undo, said: string) => {
    if (!command(view.state, view.dispatch)) return;
    app.announce(said);
  };
  return (
    <div class="npe-header__toolbar">
      <div
        class="npe-header__tools"
        role="toolbar"
        aria-label={__("文档工具")}
        aria-orientation="horizontal"
      >
        <Button
          class="npe-header__inserter-toggle"
          variant={ui.secondary === "inserter" ? undefined : "primary"}
          size="compact"
          icon="plus"
          label={__("区块插入器")}
          showTooltip
          pressed={ui.secondary === "inserter"}
          aria-expanded={ui.secondary === "inserter"}
          onMouseDown={keep}
          onClick={() => app.ui.toggleSecondary("inserter")}
        />
        <Button
          size="compact"
          icon="undo"
          label={__("撤销")}
          shortcut="Ctrl+Z"
          disabled={undoDepth(state) === 0}
          accessibleWhenDisabled
          onMouseDown={keep}
          onClick={() => run(undo, __("已撤销"))}
        />
        <Button
          size="compact"
          icon="redo"
          label={__("重做")}
          shortcut="Ctrl+Shift+Z"
          disabled={redoDepth(state) === 0}
          accessibleWhenDisabled
          onMouseDown={keep}
          onClick={() => run(redo, __("已重做"))}
        />
        <Button
          class="npe-header__overview-toggle"
          size="compact"
          icon="list-view"
          label={__("文档概览")}
          shortcut="Shift+Alt+O"
          pressed={ui.secondary === "listView"}
          aria-expanded={ui.secondary === "listView"}
          onMouseDown={keep}
          onClick={() => app.ui.toggleSecondary("listView")}
        />
      </div>
    </div>
  );
}

/** 文档栏：「标题 · 类型」，点开后台的命令面板（同 WP 点文档栏开命令面板）。 */
function DocumentBar() {
  const app = useApp();
  usePost(app.post);
  const title = app.post.current().title.trim();
  return (
    <div class="npe-header__center">
      <div class="npe-document-bar">
        <Button
          class="npe-document-bar__command"
          size="compact"
          onClick={() => app.ui.set({ modal: "commands" })}
          aria-label={sprintf(
            __("{0} · {1}。打开命令面板（Ctrl+K）"),
            title || __("无标题"),
            app.data.type.label,
          )}
        >
          <span class="npe-document-bar__title">
            <span class="npe-document-bar__post-title">{title || __("无标题")}</span>
            <span class="npe-document-bar__type">· {app.data.type.label}</span>
          </span>
        </Button>
      </div>
    </div>
  );
}

/** 顶栏。 */
export function Header() {
  const app = useApp();
  const ui = useUi(app.ui);
  return (
    <div class="npe-app__header" role="region" aria-label={__("编辑顶栏")} tabIndex={-1}>
      <div class="npe-header__back">
        <Button
          size="compact"
          icon="chevron-left"
          label={sprintf(__("查看{0}"), app.data.type.label)}
          href={app.data.urls.list}
          showTooltip
        />
      </div>
      <DocumentTools />
      {ui.fixedToolbar ? (
        <div id="npe-toolbar-dock" class="npe-header__block-tools" />
      ) : (
        <DocumentBar />
      )}
      <div class="npe-header__settings">
        <SavedState />
        <PreviewDropdown />
        <Button
          class="npe-header__sidebar-toggle"
          size="compact"
          icon="drawer-right"
          label={__("设置")}
          shortcut="Ctrl+Shift+,"
          pressed={ui.sidebarOpen}
          aria-expanded={ui.sidebarOpen}
          onMouseDown={keep}
          onClick={() => app.ui.set({ sidebarOpen: !ui.sidebarOpen })}
        />
        <PublishButton />
        <MoreMenu />
      </div>
    </div>
  );
}
