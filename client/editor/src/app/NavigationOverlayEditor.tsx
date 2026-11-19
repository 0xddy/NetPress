import { PostLinkAutocomplete } from "../toolbar/PostLinkAutocomplete";
import { __ } from "@netpress/editor-sdk";
import { useLayoutEffect } from "preact/hooks";
import { Canvas } from "./canvas/Canvas";
import { Breadcrumb } from "./footer/Breadcrumb";
import { Header } from "./header/Header";
import { SecondarySidebar } from "./secondary/SecondarySidebar";
import { AppContext } from "./services";
import { Sidebar } from "./sidebar/Sidebar";
import { SiteChangesPanel } from "./sidebar/SiteChangesPanel";
import { useUi } from "./ui";
import type { OverlaySession } from "./navigation-overlays";
import { BlockLockDialog } from "../toolbar/BlockLockDialog";
import { BlockRenameDialog } from "../toolbar/BlockRenameDialog";
import { BlockVisibilityDialog } from "../toolbar/BlockVisibilityDialog";
import { Snackbars } from "./components/Snackbars";
import { useShortcuts } from "./useShortcuts";
import { CommandPalette } from "./header/CommandPalette";
import { KeyboardShortcuts } from "./header/KeyboardShortcuts";
import { useViewportMatch } from "./components/useViewportMatch";

/** 同路由的模板组件视图；关闭时仅卸载外壳，画布与历史由会话持有。 */
export function NavigationOverlayEditor({
  session,
  paused = false,
}: {
  readonly session: OverlaySession;
  readonly paused?: boolean;
}) {
  const app = session.app;
  const ui = useUi(app.ui);
  const compact = useViewportMatch("(max-width: 782px)");
  const coverAll = compact && ui.publishPanel !== null;
  useShortcuts(app, !paused);
  useLayoutEffect(() => {
    const frame = requestAnimationFrame(() => session.store.canvas.view.focus());
    return () => cancelAnimationFrame(frame);
  }, [session, app]);
  return <AppContext.Provider value={app}>
    <div data-template-part={session.part?.name} style={paused ? { display: "none" } : undefined} inert={paused} class={`npe-app npe-app--navigation-overlay ${ui.fullscreen ? "is-fullscreen" : ""} ${ui.sidebarOpen ? "is-sidebar-opened" : ""} ${ui.fixedToolbar ? "has-fixed-toolbar" : ""} ${ui.distractionFree ? "is-distraction-free" : ""} ${ui.spotlight ? "is-spotlight" : ""} is-mode-${ui.mode}`}>
      <Header covered={coverAll} />
      <div class="npe-app__body">
        <SecondarySidebar covered={coverAll || (compact && ui.sidebarOpen)} />
        <div class="npe-app__content"
          inert={compact && (ui.secondary !== null || ui.sidebarOpen || ui.publishPanel !== null)}
          role="region" aria-label={__("App.EditorContent")} tabIndex={-1}>
          <Canvas canvasHost={session.host} />
          <Snackbars notices={app.notices} />
        </div>
        <Sidebar covered={coverAll} />
      </div>
      {ui.showBlockBreadcrumbs && ui.mode === "visual" && !ui.distractionFree &&
        <div class="npe-app__footer" inert={coverAll} role="region" aria-label={__("App.EditorFooter")} tabIndex={-1}><Breadcrumb /></div>}
      {ui.publishPanel === "save" &&
        <div class="npe-app__actions" role="region" aria-label={__("Common.Save")} tabIndex={-1}><SiteChangesPanel /></div>}
      <div class="npe-app__popovers" /><PostLinkAutocomplete store={app.store} active={!paused && ui.mode === "visual" && !ui.modal && !ui.lockBlockId && !ui.renameBlockId && !ui.visibilityBlockIds} />
      {ui.modal === "commands" && <CommandPalette onClose={() => app.ui.set({ modal: null })} />}
      {ui.modal === "keyboard-shortcuts" && <KeyboardShortcuts onClose={() => app.ui.set({ modal: null })} />}
      {ui.lockBlockId && <BlockLockDialog store={app.store} blockId={ui.lockBlockId} onClose={() => app.ui.set({ lockBlockId: null })} />}
      {ui.renameBlockId && <BlockRenameDialog store={app.store} blockId={ui.renameBlockId} onClose={() => app.ui.set({ renameBlockId: null })} />}
      {ui.visibilityBlockIds && <BlockVisibilityDialog store={app.store} blockIds={ui.visibilityBlockIds} onClose={() => app.ui.set({ visibilityBlockIds: null })} />}
    </div>
  </AppContext.Provider>;
}
