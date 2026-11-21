/**
 * 顶栏（照 WordPress 的 editor-header）：五列网格——返回 ‹ | 文档工具（插入器 + 撤销 / 重做 + 文档概览）|
 * 文档栏（「标题 · 文章」，点开命令面板）| 保存状态、预览、设置、主按钮、⋮。
 * 插入器开关开着时图标转 45° 变 ×（200ms cubic-bezier(.165,.84,.44,1)）。按钮 mousedown 不抢画布焦点。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { useLayoutEffect, useMemo } from "preact/hooks";
import { useEditorState } from "../../ui/store";
import { Button } from "../components/Button";
import { useViewportMatch } from "../components/useViewportMatch";
import { sectionRoot } from "../canvas/section-root";
import { useApp, usePost } from "../services";
import { editorAccessKeys, editorAccessLabel, usesAppleKeyboard } from "../shortcut-platform";
import { useUi } from "../ui";
import { MoreMenu } from "./MoreMenu";
import { PreviewDropdown } from "./PreviewDropdown";
import { PublishButton } from "./PublishButton";
import { SavedState } from "./SavedState";
import { TemplatePartsControl } from "./TemplatePartsControl";
import { useNavigationOverlays } from "../navigation-overlays";

const keep = (event: MouseEvent) => event.preventDefault();

function ZoomToggle() {
  const app = useApp();
  const overlays = useNavigationOverlays(app);
  const ui = useUi(app.ui);
  const wide = useViewportMatch("(min-width: 960px)");
  const { doc } = useEditorState(app.store);
  const eligible =
    wide &&
    !app.data.region &&
    ["post", "page"].includes(app.data.type.name) &&
    ui.mode === "visual";
  const available = useMemo(() => eligible && sectionRoot(doc) !== null, [doc, eligible]);
  useLayoutEffect(() => {
    if (!available && ui.zoomedOut) app.ui.set({ zoomedOut: false });
  }, [app, available, ui.zoomedOut]);
  useLayoutEffect(() => {
    if (!available || ui.distractionFree || (!app.overlayRoot && overlays.active)) return;
    const apple = /Mac|iPhone|iPad/.test(navigator.platform);
    const shortcut = (event: KeyboardEvent) => {
      if (
        event.isComposing ||
        event.repeat ||
        app.ui.get().modal ||
        event.code !== "Digit0" ||
        !event.shiftKey ||
        (apple
          ? !event.metaKey || event.ctrlKey || event.altKey
          : !event.ctrlKey || !event.altKey || event.metaKey)
      )
        return;
      event.preventDefault();
      app.ui.set({ zoomedOut: !app.ui.get().zoomedOut, sidebarTab: "post" });
    };
    document.addEventListener("keydown", shortcut);
    return () => document.removeEventListener("keydown", shortcut);
  }, [app, available, ui.distractionFree, overlays.active]);
  return available ? (
    <Button
      size="compact"
      icon="square"
      class="npe-header__zoom-toggle"
      label={__("Header.ZoomOut")}
      pressed={ui.zoomedOut}
      onMouseDown={keep}
      onClick={() => app.ui.set({ zoomedOut: !ui.zoomedOut, sidebarTab: "post" })}
    />
  ) : null;
}

/** 文档工具。 */
function DocumentTools({ phone }: { readonly phone: boolean }) {
  const app = useApp();
  const ui = useUi(app.ui);
  const textPhone = phone && ui.showIconLabels;
  const inserterOpen = ui.secondary === "inserter";
  const state = useEditorState(app.store);
  const { view } = app.store.canvas;
  const run = (command: typeof undo, said: string) => {
    const before = view.state;
    if (!command(before, view.dispatch) || view.state === before) return;
    app.announce(said);
  };
  return (
    <div class="npe-header__toolbar">
      <div
        class="npe-header__tools"
        role="toolbar"
        aria-label={__("Header.DocumentTools")}
        aria-orientation="horizontal"
      >
        <Button
          class="npe-header__inserter-toggle"
          variant={inserterOpen ? undefined : "primary"}
          size="compact"
          icon="plus"
          label={
            textPhone
              ? (inserterOpen ? __("Common.Close") : __("Common.Add"))
              : __("CommandPalette.BlockInserter")
          }
          showTooltip={!textPhone}
          pressed={inserterOpen}
          aria-expanded={inserterOpen}
          onMouseDown={keep}
          onClick={() => app.ui.toggleSecondary("inserter")}
        />
        <Button
          size="compact"
          class="npe-header__undo"
          icon="undo"
          label={__("Header.Undo")}
          shortcut="Ctrl+Z"
          disabled={undoDepth(state) === 0}
          accessibleWhenDisabled
          onMouseDown={keep}
          onClick={() => run(undo, __("Header.Undone"))}
        />
        <Button
          size="compact"
          class="npe-header__redo"
          icon="redo"
          label={__("Header.Redo")}
          shortcut="Ctrl+Shift+Z"
          disabled={redoDepth(state) === 0}
          accessibleWhenDisabled
          onMouseDown={keep}
          onClick={() => run(redo, __("Header.Redone"))}
        />
        {!textPhone && <Button
          class="npe-header__overview-toggle"
          size="compact"
          icon="list-view"
          label={__("Header.DocumentOverview")}
          shortcut={editorAccessLabel("O")}
          aria-keyshortcuts={`${editorAccessKeys()}+O`}
          pressed={ui.secondary === "listView"}
          aria-expanded={ui.secondary === "listView"}
          onMouseDown={keep}
          onClick={() => app.ui.toggleSecondary("listView")}
        />}
      </div>
    </div>
  );
}

/** 文档栏：「标题 · 类型」，点开后台的命令面板（同 WP 点文档栏开命令面板）。 */
function DocumentBar() {
  const app = useApp();
  usePost(app.post);
  const overlays = useNavigationOverlays(app);
  const title = app.overlayRoot
    ? (overlays.active?.record.title ?? "")
    : app.post.current().title.trim();
  return (
    <div class="npe-header__center">
      <div class="npe-document-bar">
        <Button
          class="npe-document-bar__command"
          size="compact"
          onClick={() => app.ui.set({ modal: "commands" })}
          aria-label={sprintf(
            __("Header.OpenCommandPaletteCtrlK"),
            title || __("Header.Untitled"),
            app.data.type.label,
          )}
        >
          <span class="npe-document-bar__title">
            <span class="npe-document-bar__post-title">{title || __("Header.Untitled")}</span>
            <span class="npe-document-bar__type">· {app.data.type.label}</span>
          </span>
        </Button>
      </div>
    </div>
  );
}

/** 顶栏。 */
export function Header({ covered = false, onBack }: {
  readonly covered?: boolean;
  readonly onBack?: (() => void) | undefined;
} = {}) {
  const app = useApp();
  const overlays = useNavigationOverlays(app);
  const ui = useUi(app.ui);
  const mobile = useViewportMatch("(max-width: 781px)");
  const phone = useViewportMatch("(width < 600px)");
  const templateWorkbench = !app.overlayRoot && !!app.data.region?.parts?.length;
  const workspaceBack = onBack !== undefined || app.data.siteEditor || !!app.data.region;
  const backClass = app.overlayRoot && overlays.active?.part
    ? "is-part-back" : workspaceBack ? "is-workspace-back" : "";
  return (
    <div
      inert={covered}
      class={`npe-app__header${templateWorkbench ? " is-template-workbench" : ""}`}
      role="region"
      aria-label={__("Header.EditorTopBar")}
      tabIndex={-1}
    >
      <div class={`npe-header__back ${backClass}`}>
        <Button
          size="compact"
          icon="chevron-left"
          label={
            app.overlayRoot || workspaceBack
              ? __("Navigation.Back")
              : sprintf(__("Actions.View"), app.data.type.label)
          }
          href={app.overlayRoot || onBack ? undefined : app.data.urls.list}
          onClick={onBack ?? (app.overlayRoot ? () => overlays.close(true) : undefined)}
          showTooltip
        />
      </div>
      <DocumentTools phone={phone} />
      {ui.fixedToolbar && !mobile ? (
        <div id="npe-toolbar-dock" class="npe-header__block-tools" />
      ) : (
        <DocumentBar />
      )}
      <div key="settings" class="npe-header__settings" inert={ui.publishPanel !== null}>
        {!app.overlayRoot && <SavedState />}
        {!app.overlayRoot && <PreviewDropdown />}
        {!app.overlayRoot && app.data.region?.versioned && !!app.data.region.parts?.length && <TemplatePartsControl />}
        <ZoomToggle />
        {!phone && ui.notesAvailable && ui.notesPinned && !app.overlayRoot && ui.mode === "visual" && !ui.distractionFree && <Button
          size="compact" icon="comment" label={__("Notes.AllNotes")} pressed={ui.notesArea === "all"}
          aria-expanded={ui.notesArea === "all"} onMouseDown={keep}
          onClick={() => app.ui.set({ notesArea: ui.notesArea === "all" ? null : "all", sidebarOpen: false })}
        />}
        {(!phone || !ui.showIconLabels) && <Button
          class="npe-header__sidebar-toggle"
          size="compact"
          icon="drawer-right"
          label={__("CommandPalette.Settings")}
          shortcut={usesAppleKeyboard() ? "⇧⌘," : "Ctrl+Shift+,"}
          aria-keyshortcuts={usesAppleKeyboard() ? "Shift+Meta+," : "Control+Shift+,"}
          pressed={ui.sidebarOpen && ui.notesArea === null}
          aria-expanded={ui.sidebarOpen && ui.notesArea === null}
          onClick={() => app.ui.set({ notesArea: null, sidebarOpen: ui.notesArea !== null || !ui.sidebarOpen })}
        />}
        <PublishButton />
        {!app.overlayRoot && <MoreMenu />}
      </div>
    </div>
  );
}
