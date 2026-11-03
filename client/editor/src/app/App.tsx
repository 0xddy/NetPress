/**
 * 区块编辑器外壳（照 WordPress 的 EditorInterface / InterfaceSkeleton）：
 * 顶栏 | 左侧次栏（插入器 / 文档概览）+ 内容（画布 + 元框 + 提示条）+ 右侧设置栏 | 贴底面包屑；
 * 「发布前检查」「发布之后」是盖在右边、从顶到底的覆盖层（同 WP 的 interface-interface-skeleton__actions）；
 * 弹出层落在最外层的 .npe-app__popovers。外壳级的快捷键、离开页面前的提醒、冲突时先自动保存也在这里。
 */
import { useViewportMatch } from "./components/useViewportMatch";
import { __ } from "@netpress/editor-sdk";
import { BlockLockDialog } from "../toolbar/BlockLockDialog";
import { BlockRenameDialog } from "../toolbar/BlockRenameDialog";
import { BlockVisibilityDialog } from "../toolbar/BlockVisibilityDialog";
import { blockRange, blockTarget } from "../canvas/blocks";
import { canRenameBlock } from "../canvas/names";
import { visibilityTargets } from "../canvas/visibility";
import { styleTargets } from "../canvas/styles";
import { pasteStyles } from "../toolbar/styles";
import { useEffect, useLayoutEffect, useRef } from "preact/hooks";
import { OpenVisualRevisions, useRevisionNavigation } from "../revisions/visual-navigation";
import { VisualRevisionView } from "../revisions/VisualRevisionView";
import { isPublished, saveDraft, switchEditorMode, update } from "./actions";
import { Canvas } from "./canvas/Canvas";
import { ConflictDialog } from "./canvas/ConflictDialog";
import { MetaBoxes } from "./canvas/MetaBoxes";
import { Snackbars } from "./components/Snackbars";
import { ReviewNotice } from "./components/ReviewNotice";
import { Breadcrumb } from "./footer/Breadcrumb";
import { Header } from "./header/Header";
import { KeyboardShortcuts } from "./header/KeyboardShortcuts";
import { CommandPalette } from "./header/CommandPalette";
import { SecondarySidebar } from "./secondary/SecondarySidebar";
import { AppContext, usePost, type AppServices } from "./services";
import { PublishPanel } from "./sidebar/PublishPanel";
import { blockGlobals } from "./block-global";
import { Sidebar } from "./sidebar/Sidebar";
import { useUi } from "./ui";
import "../tokens/wp.css";
import "./components/components.css";
import "./app.css";

export interface AppProps {
  readonly services: AppServices;
  /** createCanvas 起好视图的元素。 */
  readonly canvasHost: HTMLElement;
}

/** 外壳级快捷键（同 WP 的 core/editor、core/edit-post 注册的那些）。 */
function useShortcuts(app: AppServices, active: boolean) {
  useLayoutEffect(() => {
    if (!active) return;
    const onKey = (event: KeyboardEvent) => {
      const mod = event.ctrlKey || event.metaKey;
      const key = event.key.toLowerCase();
      const ui = app.ui.get();
      const rename = mod && event.altKey && !event.shiftKey && event.code === "KeyR";
      const visibility = mod && !event.altKey && event.shiftKey && event.code === "KeyH";
      const styles = mod && event.altKey && !event.shiftKey && event.code === "KeyV";
      if (rename || visibility || styles) {
        if (
          ui.modal ||
          ui.lockBlockId ||
          ui.renameBlockId ||
          ui.visibilityBlockIds ||
          ui.mode !== "visual"
        )
          return;
        const element = event.target instanceof Element ? event.target : null;
        // 列表视图按键盘光标所在行处理，可能不同于画布当前选区。
        if (element?.closest(".npe-lv")) return;
        if (!element?.closest('.npe-doc, .npe-wbt, .npe-lv, .npe-breadcrumb, [role="menu"]'))
          return;
        const { view, codec } = app.store.canvas;
        if (styles) {
          const selected = styleTargets(view.state);
          if (!selected.length) return;
          event.preventDefault();
          event.stopImmediatePropagation();
          void pasteStyles(app.store, selected, (text) => {
            app.notices.notify(text);
            app.announce(text);
          });
          return;
        }
        const target = blockRange(view.state) ? null : blockTarget(view.state);
        const targets = visibilityTargets(codec, view.state);
        if (rename ? !target || !canRenameBlock(codec, target.node) : targets.length === 0) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        app.ui.set(
          rename
            ? { renameBlockId: String(target!.node.attrs.id) }
            : { visibilityBlockIds: targets.map((item) => item.id) },
        );
        return;
      }
      if (
        mod &&
        !event.shiftKey &&
        !event.altKey &&
        key === "k" &&
        !app.store.canvas.view.dom.contains(event.target as Node)
      ) {
        event.preventDefault();
        event.stopImmediatePropagation();
        app.ui.set({ modal: ui.modal === "commands" ? null : "commands" });
        return;
      }
      if (mod && event.shiftKey && !event.altKey && event.code === "Backslash") {
        event.preventDefault();
        app.ui.set({ distractionFree: !ui.distractionFree });
        return;
      }
      if (mod && !event.shiftKey && !event.altKey && key === "s") {
        event.preventDefault();
        if (app.post.get().saving || blockGlobals(app.store).busy) return;
        if (blockGlobals(app.store).pending || ui.publishPanel === "save") {
          app.ui.set({ publishPanel: "save" });
          return;
        }
        if (isPublished(app.post.get().record.status)) {
          if (app.post.isDirty()) void update(app);
        } else void saveDraft(app);
        return;
      }
      if (mod && event.shiftKey && !event.altKey && (event.code === "Comma" || key === ",")) {
        event.preventDefault();
        app.ui.set({ sidebarOpen: !ui.sidebarOpen });
        return;
      }
      if (mod && event.shiftKey && event.altKey && event.code === "KeyM") {
        event.preventDefault();
        switchEditorMode(app, ui.mode === "visual" ? "code" : "visual");
        return;
      }
      if (mod && event.shiftKey && event.altKey && event.code === "KeyF") {
        event.preventDefault();
        app.ui.set({ fullscreen: !ui.fullscreen });
        return;
      }
      if (!mod && event.shiftKey && event.altKey && event.code === "KeyO") {
        event.preventDefault();
        app.ui.toggleSecondary("listView");
        return;
      }
      if (!mod && event.shiftKey && event.altKey && event.code === "KeyH") {
        event.preventDefault();
        app.ui.set({ modal: "keyboard-shortcuts" });
      }
    };
    const openCommands = (event: MouseEvent) => {
      if (!(event.target instanceof Element) || !event.target.closest("[data-np-cmdk-open]"))
        return;
      event.preventDefault();
      event.stopImmediatePropagation();
      app.ui.set({ modal: "commands" });
    };
    document.addEventListener("keydown", onKey, true);
    document.addEventListener("click", openCommands, true);
    return () => {
      document.removeEventListener("keydown", onKey, true);
      document.removeEventListener("click", openCommands, true);
    };
  }, [app, active]);
}

/** 外壳。 */
export function App({ services, canvasHost }: AppProps) {
  const ui = useUi(services.ui);
  const compact = useViewportMatch("(max-width: 782px)");
  const coverAll = compact && ui.publishPanel !== null;
  const post = usePost(services.post);
  const revisions = useRevisionNavigation(
    Boolean(
      services.data.urls.revisions &&
      services.data.type.supports.includes("revisions") &&
      post.record.id,
    ),
  );
  const browsing = revisions.selection !== null;
  const restored = useRef(false);
  const wasBrowsing = useRef(false);
  useShortcuts(services, !browsing);
  useLayoutEffect(() => {
    const returning = !browsing && wasBrowsing.current;
    wasBrowsing.current = browsing;
    if (!returning) return;
    // 等浏览器完成历史遍历和 iframe 的卸载，再把焦点交还给入口。
    const frame = requestAnimationFrame(() =>
      document
        .querySelector<HTMLButtonElement>(".npe-post-revisions button")
        ?.focus({ preventScroll: true }),
    );
    return () => cancelAnimationFrame(frame);
  }, [browsing]);

  // 有没存的改动时离开页面先问（同 WP 的 UnsavedChangesWarning）
  useEffect(() => {
    const warn = (event: BeforeUnloadEvent) => {
      if (restored.current) return;
      if (!services.post.isDirty() && !blockGlobals(services.store).pending) return;
      event.preventDefault();
      event.returnValue = "";
    };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [services]);

  // 冲突时先把这版自动保存一份（对话框里「对比两个版本」要用）
  useEffect(() => {
    if (!post.conflict) return;
    services.autosave.current?.markChanged();
    void services.autosave.current?.flush();
  }, [post.conflict, services]);

  const classes = [
    "npe-app",
    ui.fullscreen ? "is-fullscreen" : "",
    ui.distractionFree && !browsing ? "is-distraction-free" : "",
    ui.spotlight ? "is-spotlight" : "",
    ui.fixedToolbar ? "has-fixed-toolbar" : "",
    `is-mode-${ui.mode}`,
    ui.sidebarOpen ? "is-sidebar-opened" : "",
    services.data.metaBoxes ? "has-metaboxes" : "",
  ]
    .filter(Boolean)
    .join(" ");
  return (
    <AppContext.Provider value={services}>
      <OpenVisualRevisions.Provider value={revisions.open}>
        <div class={classes} style={browsing ? { display: "none" } : undefined} inert={browsing}>
          <Header covered={coverAll} />
          <div class="npe-app__body">
            <SecondarySidebar covered={coverAll || (compact && ui.sidebarOpen)} />
            <div
              class="npe-app__content"
              inert={
                compact && (ui.secondary !== null || ui.sidebarOpen || ui.publishPanel !== null)
              }
              role="region"
              aria-label={__("App.EditorContent")}
              tabIndex={-1}
            >
              <ReviewNotice />
              <Canvas canvasHost={canvasHost} />
              <MetaBoxes />
              <Snackbars notices={services.notices} />
            </div>
            <Sidebar covered={coverAll} />
          </div>
          <div
            class="npe-app__footer"
            inert={coverAll}
            role="region"
            aria-label={__("App.EditorFooter")}
            tabIndex={-1}
          >
            <Breadcrumb />
          </div>
          {ui.publishPanel !== null && (
            <div
              class="npe-app__actions"
              role="region"
              aria-label={ui.publishPanel === "save" ? __("Common.Save") : __("Content.Publish")}
              tabIndex={-1}
            >
              <PublishPanel />
            </div>
          )}
          <div class="npe-app__popovers" />
          {ui.modal === "keyboard-shortcuts" && (
            <KeyboardShortcuts onClose={() => services.ui.set({ modal: null })} />
          )}
          {ui.modal === "commands" && (
            <CommandPalette onClose={() => services.ui.set({ modal: null })} />
          )}
          <ConflictDialog />
          {ui.visibilityBlockIds && (
            <BlockVisibilityDialog
              store={services.store}
              blockIds={ui.visibilityBlockIds}
              onClose={() => services.ui.set({ visibilityBlockIds: null })}
            />
          )}
          {ui.renameBlockId && (
            <BlockRenameDialog
              store={services.store}
              blockId={ui.renameBlockId}
              onClose={() => services.ui.set({ renameBlockId: null })}
            />
          )}
          {ui.lockBlockId && (
            <BlockLockDialog
              store={services.store}
              blockId={ui.lockBlockId}
              onClose={() => services.ui.set({ lockBlockId: null })}
            />
          )}
        </div>
      </OpenVisualRevisions.Provider>
      {revisions.selection !== null && (
        <VisualRevisionView
          app={services}
          selection={revisions.selection}
          select={revisions.select}
          exit={revisions.exit}
          restored={() => {
            restored.current = true;
            window.location.replace(revisions.restoredUrl());
          }}
        />
      )}
    </AppContext.Provider>
  );
}
