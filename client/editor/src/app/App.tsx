import { Notes } from "./notes/Notes";
import { PostLinkAutocomplete } from "../toolbar/PostLinkAutocomplete";
import { useRelatedDiscussions } from "./components/useRelatedDiscussions";
import { useShortcuts } from "./useShortcuts";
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
import { createPortal } from "preact";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "preact/hooks";
import { OpenVisualRevisions, useRevisionNavigation } from "../revisions/visual-navigation";
import { VisualRevisionView } from "../revisions/VisualRevisionView";
import { TemplateRevisionView } from "../revisions/TemplateRevisionView";
import { Canvas } from "./canvas/Canvas";
import { ConflictDialog } from "./canvas/ConflictDialog";
import { PreferencesModal } from "./header/PreferencesModal";
import { WelcomeGuide } from "./header/WelcomeGuide";
import { StarterPatterns } from "./header/StarterPatterns";
import { MetaBoxes } from "./canvas/MetaBoxes";
import { Snackbars } from "./components/Snackbars";
import { Button } from "./components/Button";
import { ReviewNotice } from "./components/ReviewNotice";
import { Breadcrumb } from "./footer/Breadcrumb";
import { Header } from "./header/Header";
import { KeyboardShortcuts } from "./header/KeyboardShortcuts";
import { CommandPalette } from "./header/CommandPalette";
import { SecondarySidebar } from "./secondary/SecondarySidebar";
import { AppContext, useAutosave, usePost, type AppServices } from "./services";
import { retryAutosave } from "./actions";
import { PublishPanel } from "./sidebar/PublishPanel";
import { blockGlobals } from "./block-global";
import { Sidebar } from "./sidebar/Sidebar";
import { IconLabelsContext, useUi } from "./ui";
import "../tokens/wp.css";
import "./components/components.css";
import "./app.css";
import { useNavigationMenus } from "../navigation-menus";
import { useNavigationOverlays } from "./navigation-overlays";
import { NavigationOverlayEditor } from "./NavigationOverlayEditor";
import { InlineTemplatePart, useInlineTemplateParts } from "./InlineTemplatePart";
import { TemplatePartPicker } from "./TemplatePartPicker";
import { TemplateDesignStarter } from "./TemplateDesigns";
import { useContentTemplate } from "./content-templates";
import { NavigationWorkspacePanel } from "./NavigationWorkspacePanel";
import { isRelatedEditorFrame, RelatedEditorContext, RelatedEditorFrame, useRelatedEditor, useRelatedTemplateBack } from "./related-editor";
import { useRelatedPatternBack, useRelatedPatternOpen } from "./related-patterns";

export interface AppProps {
  readonly services: AppServices;
  /** createCanvas 起好视图的元素。 */
  readonly canvasHost: HTMLElement;
  readonly navigationPanel?: HTMLElement | null;
}

function navigationBrowserUrl() {
  const url = new URL(location.href);
  ["canvas", "revision", "revisionPart", "revisionEntity"].forEach(key => url.searchParams.delete(key));
  return url;
}

function navigationCanvasOpen() {
  const query = new URL(location.href).searchParams;
  return query.get("canvas") === "edit" || query.has("revision");
}

/** 外壳。 */
export function App({ services, canvasHost, navigationPanel }: AppProps) {
  useRelatedDiscussions(services.store.canvas.relatedDiscussions);
  const overlays = useNavigationOverlays(services);
  const anchor = overlays.inlineAnchor;
  const inline = anchor ? overlays.active : null;
  const focusedOverlay = anchor ? null : overlays.active;
  const editor = inline?.app ?? services;
  const related = useRelatedEditor();
  const patternOpen = useRelatedPatternOpen();
  const relatedOpen = related.url !== null || patternOpen;
  const embeddedDestination = isRelatedEditorFrame();
  const relatedTemplateBack = useRelatedTemplateBack();
  const patternBack = useRelatedPatternBack();
  const menus = useNavigationMenus(services);
  const rootUi = useUi(services.ui);
  const ui = useUi(editor.ui);
  const [navigationEditing, setNavigationEditing] = useState(() => !!navigationPanel && navigationCanvasOpen());
  const navigationBrowsing = !!navigationPanel && !navigationEditing;
  const navigationOpener = useRef<HTMLElement | null>(null);
  const previousNavigationEditing = useRef(navigationEditing);
  useLayoutEffect(() => {
    const previous = previousNavigationEditing.current;
    previousNavigationEditing.current = navigationEditing;
    if (!navigationPanel || previous === navigationEditing) return;
    const frame = requestAnimationFrame(() => {
      if (navigationEditing) {
        const view = services.store.canvas.view;
        if (!view.isDestroyed) view.focus();
      } else {
        const opener = navigationOpener.current;
        const target = opener?.isConnected ? opener : navigationPanel.querySelector<HTMLButtonElement>(".npe-navigation-workspace__edit");
        target?.focus({ preventScroll: true });
      }
    });
    return () => cancelAnimationFrame(frame);
  }, [navigationPanel, navigationEditing, services.store]);
  useEffect(() => {
    if (!navigationPanel) return;
    const workspace = navigationBrowserUrl().href;
    const url = new URL(location.href);
    if (url.searchParams.has("revision") && !url.searchParams.has("canvas")) {
      url.searchParams.set("canvas", "edit");
      history.replaceState(history.state, "", url);
    }
    const sync = (event: Event) => {
      const traversal = (event as CustomEvent<PopStateEvent>).detail;
      if (!navigationPanel.isConnected || navigationBrowserUrl().href !== workspace ||
          traversal.state?.npNavigationWorkspace !== workspace) return;
      event.preventDefault();
      setNavigationEditing(navigationCanvasOpen());
    };
    window.addEventListener("np:app-popstate", sync);
    return () => window.removeEventListener("np:app-popstate", sync);
  }, [navigationPanel]);
  const editNavigation = useCallback((opener: HTMLElement | null) => {
    if (navigationCanvasOpen()) return;
    navigationOpener.current = opener;
    const url = new URL(location.href);
    const state = { ...history.state, npNavigationWorkspace: navigationBrowserUrl().href };
    history.replaceState({ ...state, npNavigationCanvas: false }, "");
    url.searchParams.set("canvas", "edit");
    history.pushState({ ...state, npNavigationCanvas: true }, "", url);
    setNavigationEditing(true);
  }, []);
  const returnToNavigation = () => {
    const url = navigationBrowserUrl();
    if (history.state?.npNavigationCanvas && history.state.npNavigationWorkspace === url.href) {
      history.back();
      return;
    }
    history.replaceState({ ...history.state, npNavigationCanvas: false }, "", url);
    setNavigationEditing(false);
  };
  useEffect(() => {
    const manager = navigationPanel?.closest<HTMLElement>("[data-np-navigation-manager]");
    if (!manager) return;
    const onEdit = (event: MouseEvent) => {
      if (event.button !== 0 || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
      const action = event.target instanceof Element ? event.target.closest("[data-nav-workspace-edit]") : null;
      if (!action) return;
      event.preventDefault();
      const menu = action.closest("details");
      if (menu) menu.open = false;
      editNavigation(menu?.querySelector("summary") ?? null);
    };
    manager.addEventListener("click", onEdit);
    return () => manager.removeEventListener("click", onEdit);
  }, [navigationPanel, editNavigation]);
  const compact = useViewportMatch("(max-width: 782px)");
  const coverAll = compact && ui.publishPanel !== null;
  const notesAreaChange = useCallback((area: "all" | "floating" | null) => {
    const current = services.ui.get();
    if (current.notesArea !== area) services.ui.set({ notesArea: area, ...(area === null ? { sidebarOpen: false } : {}) });
  }, [services.ui]);
  const notesPinnedChange = useCallback((pinned: boolean) => {
    if (services.ui.get().notesPinned !== pinned) services.ui.set({ notesPinned: pinned });
  }, [services.ui]);
  const notesAvailabilityChange = useCallback((available: boolean) => {
    if (services.ui.get().notesAvailable !== available) services.ui.set({ notesAvailable: available });
  }, [services.ui]);
  const post = usePost(services.post);
  const autosave = useAutosave(services.autosave);
  useContentTemplate(services, post, relatedOpen);
  const templateHistory = services.data.region?.historyPath;
  const revisions = useRevisionNavigation(
    Boolean(templateHistory || (
      services.data.urls.revisions &&
      services.data.type.supports.includes("revisions") &&
      post.record.id
    )),
  );
  const browsing = revisions.selection !== null;
  const historySession = revisions.part && services.data.region
    ? overlays.sessions.get(`${services.data.region.theme}//part:${revisions.part}`) : null;
  const historyTrigger = useRef<HTMLElement | null>(null);
  const openHistory = () => {
    historyTrigger.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    revisions.open(overlays.active?.part?.name ?? null);
  };
  const newerAutosave = services.data.newerAutosave;
  const restored = useRef(false);
  const wasBrowsing = useRef(false);
  const partPicker = rootUi.modal && typeof rootUi.modal === "object" ? rootUi.modal : null;
  useShortcuts(editor, !browsing && !focusedOverlay && !relatedOpen && !partPicker);
  useInlineTemplateParts(overlays, !browsing && !focusedOverlay && !relatedOpen && rootUi.mode === "visual" && !rootUi.zoomedOut);
  useEffect(() => {
    if (!revisions.part || historySession) return;
    const part = services.data.region?.parts?.find(item => item.name === revisions.part);
    const unavailable = () => {
      services.notices.notify(__("VisualRevision.Missing"));
      revisions.exit();
    };
    if (!part?.historyPath) {
      unavailable();
      return;
    }
    let active = true;
    void overlays.openPart(part.name).catch(() => { if (active) unavailable(); });
    return () => { active = false; };
  }, [revisions.part, historySession, overlays, services]);
  useLayoutEffect(() => {
    const returning = !browsing && wasBrowsing.current;
    wasBrowsing.current = browsing;
    if (!returning) return;
    // 等浏览器完成历史遍历和 iframe 的卸载，再把焦点交还给入口。
    const frame = requestAnimationFrame(() => {
      const trigger = historyTrigger.current;
      historyTrigger.current = null;
      const target = trigger?.isConnected && trigger !== document.body ? trigger :
        document.querySelector<HTMLButtonElement>(".npe-app:not([inert]) .npe-post-revisions button");
      target?.focus({ preventScroll: true });
    });
    return () => cancelAnimationFrame(frame);
  }, [browsing]);

  const hasUnsavedChanges = () => services.post.isDirty() || blockGlobals(services.store).pending ||
    !!overlays.pending.length || !!menus.pending.length || !!services.siteIdentity?.pending.length ||
    !!services.store.canvas.relatedDiscussions?.pending.length ||
    !!(services.workspace && services.store.canvas.queryFieldDrafts?.pending.length) || related.hasUnsavedChanges();

  // 有没存的改动时离开页面先问（同 WP 的 UnsavedChangesWarning）
  useEffect(() => {
    const warn = (event: BeforeUnloadEvent) => {
      if (restored.current || !hasUnsavedChanges()) return;
      event.preventDefault();
      event.returnValue = "";
    };
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [services]);

  const classes = [
    "npe-app",
    navigationPanel ? navigationBrowsing ? "npe-app--navigation-browser" : "npe-app--navigation-canvas" : "",
    ui.fullscreen || embeddedDestination ? "is-fullscreen" : "",
    embeddedDestination ? "is-related-destination" : "",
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
    <AppContext.Provider value={editor}>
    <RelatedEditorContext.Provider value={related.open}>
      <IconLabelsContext.Provider value={ui.showIconLabels}>
      <OpenVisualRevisions.Provider value={openHistory}>
        {navigationBrowsing && navigationPanel && createPortal(<NavigationWorkspacePanel target={navigationPanel} edit={editNavigation} />, navigationPanel)}
        <div class={classes} style={browsing || focusedOverlay || relatedOpen ? { display: "none" } : undefined} inert={browsing || !!focusedOverlay || relatedOpen}>
          {!navigationBrowsing && <Header covered={coverAll} onBack={patternBack ?? relatedTemplateBack ?? (navigationPanel ? returnToNavigation : undefined)} />}
          <div class="npe-app__body">
            {!navigationBrowsing && <SecondarySidebar covered={coverAll || (compact && (ui.sidebarOpen || ui.notesArea !== null))} />}
            <div
              class="npe-app__content"
              inert={
                navigationBrowsing || (compact && (ui.secondary !== null || ui.sidebarOpen || ui.notesArea !== null || ui.publishPanel !== null))
              }
              role="region"
              aria-label={__("App.EditorContent")}
              tabIndex={-1}
            >
              <AppContext.Provider value={services}>
                {autosave.error && <div class="npe-notice npe-notice--error" role="alert">
                  <span class="npe-notice__text">{autosave.error}</span>
                  <Button variant="link" busy={autosave.retrying} disabled={autosave.saving || post.saving !== null}
                    onClick={() => void retryAutosave(services)}>
                    {autosave.retrying ? __("Autosave.Retrying") : __("Autosave.Retry")}
                  </Button>
                </div>}
                {services.data.postsPage && <div class="npe-notice npe-notice--warning" role="status">
                  <span class="npe-notice__text">{__("Rows.PostsPageNotice")}</span>
                </div>}
                {newerAutosave && post.savedAt === null && <div class="npe-notice npe-notice--warning" role="status">
                  <span class="npe-notice__text">{__("ContentEdit.ThereIsAnAutosaveOfThisPostThatIsMore")}</span>
                  <Button variant="link" onClick={(event) => {
                    historyTrigger.current = event.currentTarget;
                    revisions.open(null, String(newerAutosave.revisionId));
                  }}>{__("ContentEdit.ViewAutosave")}</Button>
                </div>}
                <ReviewNotice />
                <Canvas canvasHost={canvasHost} inactive={!!inline || navigationBrowsing} />
                <MetaBoxes />
              </AppContext.Provider>
              {inline && anchor && <InlineTemplatePart overlays={overlays} session={inline} anchor={anchor} paused={relatedOpen} />}
              <Snackbars notices={services.notices} />
            </div>
            {!navigationBrowsing && <Sidebar covered={coverAll} />}
            <AppContext.Provider value={services}>
              <Notes active={!browsing && !overlays.active && !relatedOpen} area={rootUi.notesArea} onAreaChange={notesAreaChange}
                pinned={rootUi.notesPinned} onPinnedChange={notesPinnedChange} onAvailabilityChange={notesAvailabilityChange} />
            </AppContext.Provider>
          </div>
          {navigationBrowsing && !navigationPanel?.closest("[data-nav-home-preview]") && !compact && ui.publishPanel === null && (
            <button type="button" class="npe-navigation-workspace__edit-preview" aria-label={__("Common.Edit")} onClick={(event) => editNavigation(event.currentTarget)} />
          )}
          {!navigationBrowsing && ui.showBlockBreadcrumbs && ui.mode === "visual" && !ui.distractionFree && <div
            class="npe-app__footer"
            inert={coverAll}
            role="region"
            aria-label={__("App.EditorFooter")}
            tabIndex={-1}
          >
            <Breadcrumb />
          </div>}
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
          <div class="npe-app__popovers" /><PostLinkAutocomplete store={editor.store} active={!browsing && !focusedOverlay && !relatedOpen && ui.mode === "visual" && !ui.modal && !ui.lockBlockId && !ui.renameBlockId && !ui.visibilityBlockIds} />
          {ui.modal === "keyboard-shortcuts" && (
            <KeyboardShortcuts onClose={() => editor.ui.set({ modal: null })} />
          )}
          {ui.modal === "commands" && (
            <CommandPalette onClose={() => editor.ui.set({ modal: null })} />
          )}
          {ui.modal === "preferences" && <PreferencesModal onClose={() => editor.ui.set({ modal: null })} />}
          {ui.modal === "welcome-guide" && <WelcomeGuide onClose={() => editor.ui.set({ modal: null })} />}
          {partPicker && (
            <TemplatePartPicker request={partPicker} onClose={() => services.ui.set({ modal: null })}
              onChosen={() => {
                services.ui.set({ modal: null, ...(compact && ui.secondary === "listView" ? { secondary: null } : {}) });
                queueMicrotask(() => {
                  const { view } = services.store.canvas;
                  if (!view.isDestroyed && !view.dom.closest("[inert]")) view.focus();
                });
              }} />
          )}
          <AppContext.Provider value={services}>
            <StarterPatterns />
            {services.data.region?.templateDesignFallback && services.data.region.templateDesigns &&
              <TemplateDesignStarter designs={services.data.region.templateDesigns} fallbackTitle={services.data.region.templateDesignFallback} />}
            <ConflictDialog />
          </AppContext.Provider>
          {ui.visibilityBlockIds && (
            <BlockVisibilityDialog
              store={editor.store}
              blockIds={ui.visibilityBlockIds}
              onClose={() => editor.ui.set({ visibilityBlockIds: null })}
            />
          )}
          {ui.renameBlockId && (
            <BlockRenameDialog
              store={editor.store}
              blockId={ui.renameBlockId}
              onClose={() => editor.ui.set({ renameBlockId: null })}
            />
          )}
          {ui.lockBlockId && (
            <BlockLockDialog
              store={editor.store}
              blockId={ui.lockBlockId}
              onClose={() => editor.ui.set({ lockBlockId: null })}
            />
          )}
        </div>
      </OpenVisualRevisions.Provider>
      </IconLabelsContext.Provider>
      {focusedOverlay && !browsing && <OpenVisualRevisions.Provider value={openHistory}>
        <NavigationOverlayEditor key={`${focusedOverlay.record.theme}//${focusedOverlay.record.slug}`} session={focusedOverlay} paused={relatedOpen} />
      </OpenVisualRevisions.Provider>}
      {revisions.selection !== null && (revisions.part ? historySession?.part?.historyPath && (
        <TemplateRevisionView key={historySession.part.name} app={historySession.app} historyPath={historySession.part.historyPath}
          classicHistoryUrl={historySession.part.classicHistoryUrl} selection={revisions.selection} revisionEntity={revisions.entity}
          part={{ title: historySession.record.title, dirty: () => overlays.dirty(historySession),
            linked: () => overlays.linkedParts.has(historySession) || historySession.part?.shared?.hasLinkedChanges === true }}
          select={revisions.select} exit={revisions.exit} restored={(record) => {
            overlays.acceptPartRestore(historySession, record);
            revisions.exit();
            services.notices.notify(__("RevisionsApp.Restored"));
          }} />
      ) : templateHistory ? (
        <TemplateRevisionView app={services} historyPath={templateHistory} selection={revisions.selection} revisionEntity={revisions.entity}
          classicHistoryUrl={services.data.region?.classicHistoryUrl}
          select={revisions.select} exit={revisions.exit} restored={(record) => {
            if (services.sharedTemplatePart) {
              services.sharedTemplatePart.acceptRestore(record);
              revisions.exit();
              services.notices.notify(__("RevisionsApp.Restored"));
              return;
            }
            restored.current = true;
            window.location.replace(revisions.restoredUrl());
          }} />
      ) : (
        <VisualRevisionView
          app={services}
          selection={revisions.selection}
          select={revisions.select}
          exit={revisions.exit}
          dirty={hasUnsavedChanges}
          navigationWorkspace={!!navigationPanel}
          restored={() => {
            restored.current = true;
            window.location.replace(revisions.restoredUrl());
          }}
        />
      ))}
      {related.url && <RelatedEditorFrame editor={related} />}
    </RelatedEditorContext.Provider>
    </AppContext.Provider>
  );
}
