/**
 * 画布区（照 WordPress 的 editor-visual-editor）：白底、可滚动；设备预览为平板 / 手机时画布收窄居中、四周灰底。
 * 画布根 .npe-canvas（主题样式表的作用域）里先是标题、再是 ProseMirror 文档；浮层（区块工具栏、区块间插入点、
 * 缺省追加器、斜杠菜单、创建样板对话框）定位在 .npe-body 里，随画布一起滚。正在打字时给 .npe-body 挂 is-typing。
 * 代码编辑器模式下画布藏起来（不卸载，撤销历史还在），换成代码编辑器。
 */
import { useViewportMatch } from "../components/useViewportMatch";
import { __ } from "@netpress/editor-sdk";
import { createPortal } from "preact";
import { useEffect, useId, useLayoutEffect, useMemo, useState } from "preact/hooks";
import { closeHistory } from "prosemirror-history";
import { GapInserter } from "../../inserter/GapInserter";
import { SlashMenu } from "../../inserter/SlashMenu";
import { CreatePatternDialog } from "../../patterns/CreatePatternDialog";
import { BlockTools } from "../../toolbar/BlockTools";
import { QuoteFormatToolbar } from "../../toolbar/QuoteFormatToolbar";
import { GroupAppender } from "../../inserter/GroupAppender";
import { DefaultAppender } from "../../toolbar/DefaultAppender";
import { toggleBlockHtml } from "../../canvas/inline-html";
import { isTypingTransaction } from "../../ui/typing";
import { BLOCK_CONTEXT_MENU_EVENT, canvasPreferences, type BlockContextMenuRequest } from "../../canvas/preferences";
import { blockSpan, selectBlockAt, blockTarget, definitionOf } from "../../canvas/blocks";
import { bindingsOf } from "../../bindings/service";
import { bindingControl } from "../../bindings/control";
import { findById } from "../../serialize/ids";
import { canLink, linkAt } from "../../canvas/marks";
import { syncNativeTextSelection } from "../../canvas/native-selection";
import { setVisibilityViewport } from "../../canvas/visibility";
import { viewportBreakpointPixels } from "../../schema/viewport-css";
import type { ViewportBreakpoints } from "../../schema/viewport-styles";
import { useApp } from "../services";
import { useUi, type DeviceType } from "../ui";
import { CodeEditor } from "./CodeEditor";
import { PostTitle } from "./PostTitle";
import { ContentTemplateCanvas } from "./ContentTemplateCanvas";
import { MIN_PREVIEW_WIDTH, RegionResizeHandle, useCanvasLimits } from "./RegionResizeHandle";
import { SectionOverview } from "./SectionOverview";

export interface CanvasProps {
  /** createCanvas 起好视图的那个元素（.npe-canvas）。 */
  readonly canvasHost: HTMLElement;
  readonly inactive?: boolean;
  readonly inlinePart?: boolean;
}

function devicePreviewWidth(device: DeviceType, breakpoints: ViewportBreakpoints): number | undefined {
  if (device === "desktop") return undefined;
  const upper = breakpoints[device];
  if (upper === undefined) return undefined;
  const width = viewportBreakpointPixels(upper);
  const lower = device === "tablet" && breakpoints.mobile !== undefined
    ? viewportBreakpointPixels(breakpoints.mobile) : 0;
  return width - Math.min(1, (width - lower) / 2);
}

function deviceAtWidth(width: number, breakpoints: ViewportBreakpoints): DeviceType {
  if (breakpoints.mobile !== undefined && width <= viewportBreakpointPixels(breakpoints.mobile)) return "mobile";
  if (breakpoints.tablet !== undefined && width <= viewportBreakpointPixels(breakpoints.tablet)) return "tablet";
  return "desktop";
}

/** 画布越窄越接近竖屏比例，宽预览最多铺满舞台的可用高度。 */
function previewHeight(width: number, available: { width: number; height: number }): number {
  const progress = Math.max(0, Math.min(1, (width - MIN_PREVIEW_WIDTH) / (available.width - MIN_PREVIEW_WIDTH)));
  const aspect = (1 - progress) * 9 / 16 + progress * available.width / available.height;
  return Math.min(Math.round(width / aspect), available.height);
}

/** 画布区。 */
export function Canvas({ canvasHost, inactive = false, inlinePart = false }: CanvasProps) {
  const app = useApp();
  const ui = useUi(app.ui);
  const { store, announce } = app;
  const { view } = store.canvas;
  const [body, setBody] = useState<HTMLDivElement | null>(null);
  const [active, setActive] = useState(false);
  const [contextRequest, setContextRequest] = useState<BlockContextMenuRequest | null>(null);
  const [titleFocused, setTitleFocused] = useState(false);
  const phone = useViewportMatch("(max-width: 781px)");
  const regionStage = Boolean(app.data.region && (!app.data.region.historyPath || app.data.region.partHistory) && !app.overlayRoot && ui.mode === "visual" && !ui.zoomedOut);
  const designRoot = app.data.siteEditor && (app.data.type.name === "template-part" ||
    !app.overlayRoot && (app.data.region?.partHistory || app.data.region?.templateSlug));
  const desktopRegion = regionStage && !phone && ui.device === "desktop";
  const [stage, setStage] = useState<HTMLDivElement | null>(null);
  const frameId = useId();
  const requestedWidth = inlinePart || ui.zoomedOut || ui.mode !== "visual" ? undefined
    : ui.canvasPreviewWidth ?? devicePreviewWidth(ui.device, ui.viewportBreakpoints);
  const previewWidth = requestedWidth === undefined ? undefined : Math.max(requestedWidth, MIN_PREVIEW_WIDTH);
  const hasDevicePreview = previewWidth !== undefined;
  const resizeCanvas = desktopRegion || hasDevicePreview;
  const limits = useCanvasLimits(resizeCanvas ? stage : null);
  const height = previewWidth !== undefined && limits.width > MIN_PREVIEW_WIDTH && limits.height > 0
    ? previewHeight(previewWidth, limits) : undefined;
  const resizePreview = (width: number, complete: boolean) => {
    // 原版在距外框 80px 时还原全宽，可用尺寸已经扣除了两侧共 48px。
    const canvasPreviewWidth = complete && width >= limits.width - 32 ? null : width;
    const device = canvasPreviewWidth === null ? "desktop" : deviceAtWidth(width, ui.viewportBreakpoints);
    if (ui.responsiveStyles && device !== ui.device) view.dispatch(closeHistory(view.state.tr));
    app.ui.set({ canvasPreviewWidth, device });
  };
  const [typing, setTyping] = useState(false);
  const [toolbarFocusFrom, setToolbarFocusFrom] = useState<HTMLElement | null>(null);
  const [sectionId, setSectionId] = useState<string | null>(null);
  const [linkRequested, setLinkRequested] = useState<boolean | "pointer">(false);
  const [creating, setCreating] = useState<{ readonly from: number; readonly to: number } | null>(
    null,
  );
  const hasTitle = app.data.type.supports.includes("title");
  const [phoneToolbar, setPhoneToolbar] = useState<HTMLDivElement | null>(null);
  const toolbarHost = useMemo(() => {
    const host = document.createElement("div");
    host.style.display = "contents";
    return host;
  }, []);
  // 断点与停靠只移动挂载点，不重建控件，保留链接弹层的暂存与焦点。
  useLayoutEffect(() => {
    // 等 Header 完成本次断点更新，再查找新挂载的顶部停靠点。
    const toolbarDock =
      ui.fixedToolbar && !phone
        ? body?.closest(".npe-app")?.querySelector<HTMLElement>("#npe-toolbar-dock")
        : null;
    const destination = ui.zoomedOut ? body : phone ? phoneToolbar : (toolbarDock ?? body);
    if (destination && toolbarHost.parentElement !== destination)
      destination.appendChild(toolbarHost);
  }, [body, phone, phoneToolbar, toolbarHost, ui.fixedToolbar, ui.zoomedOut]);
  useLayoutEffect(() => () => toolbarHost.remove(), [toolbarHost]);
  useLayoutEffect(() => {
    if (!ui.zoomedOut) setSectionId(null);
  }, [ui.zoomedOut]);

  useLayoutEffect(() => setVisibilityViewport(view, ui.device), [view, ui.device]);

  // 标题挂在画布根里、文档前面（主题的 h1 样式在 .npe-canvas 作用域里才管得到）
  const titleHost = useMemo(() => {
    const host = document.createElement("div");
    host.className = "npe-app__title";
    return host;
  }, []);
  useLayoutEffect(() => {
    if (!body) return;
    // WP 的画布 iframe 未声明语言，隔开后台语言对中文字体回退的影响。
    canvasHost.lang = "";
    if (!body.contains(canvasHost)) body.insertBefore(canvasHost, body.firstChild);
    if (hasTitle && !canvasHost.contains(titleHost))
      canvasHost.insertBefore(titleHost, canvasHost.firstChild);
    return () => titleHost.remove();
  }, [body, canvasHost, titleHost, hasTitle]);

  // 焦点在正文或其控件里才显示工具栏；标题输入不继承正文选区的工具栏。
  useEffect(() => {
    if (!body) return;
    const update = () => {
      const focused = document.activeElement;
      // 模态框暂时接管焦点，保留其来源工具栏，关闭后可回到原菜单项。
      if (focused?.closest(".npe-c-modal, .npe-image-editor, dialog.np-picker[open]")) return;
      if (view.dom.contains(focused)) store.setBlockSelectionActive(true);
      const focusedTitle = titleHost.contains(focused) || !!focused?.closest(".npe-template-context__title");
      setTitleFocused(focusedTitle);
      if (focused === null || focusedTitle) {
        setActive(false);
        return;
      }
      // 工具栏自己开的菜单与浮层画在外壳最外层的 .npe-app__popovers 里：焦点进去了也还算在画布上
      const inPopover = focused.closest(".npe-app__popovers") !== null;
      const panelToggle = focused.closest(".npe-header__overview-toggle, .npe-header__sidebar-toggle") !== null &&
        focused.closest(".npe-app") === body.closest(".npe-app");
      setActive((wasActive) =>
        body.contains(focused) ||
          inPopover ||
          focused.closest(".npe-block-tab, .npe-lv, .npe-list-view-panel, .npe-phone-tools, #npe-toolbar-dock") !== null ||
          (panelToggle && wasActive),
      );
    };
    // 浏览器在拖动把手上按下鼠标时会先 blur 画布，再 focus 按钮；等焦点转移完成再决定是否卸载工具栏。
    let focusFrame = 0;
    const onFocusOut = () => {
      cancelAnimationFrame(focusFrame);
      focusFrame = requestAnimationFrame(update);
    };
    body.addEventListener("focusin", update);
    body.addEventListener("focusout", onFocusOut);
    document.addEventListener("focusin", update);
    const unsubscribe = store.subscribe((transaction) => {
      if (!transaction) return;
      if (isTypingTransaction(transaction)) setTyping(true);
      else if (transaction.docChanged || (transaction.selectionSet && !transaction.selection.empty))
        setTyping(false);
    });
    update();
    return () => {
      cancelAnimationFrame(focusFrame);
      body.removeEventListener("focusin", update);
      body.removeEventListener("focusout", onFocusOut);
      document.removeEventListener("focusin", update);
      unsubscribe();
    };
  }, [body, store, view, titleHost]);

  // 同 WordPress：首个鼠标坐标只建立基线，随后实际移动才退出输入态。
  useEffect(() => {
    if (!body || !typing) return;
    let previous: { x: number; y: number } | null = null;
    const onMove = (event: MouseEvent) => {
      if (previous && (event.clientX !== previous.x || event.clientY !== previous.y))
        setTyping(false);
      previous = { x: event.clientX, y: event.clientY };
    };
    body.addEventListener("mousemove", onMove);
    return () => body.removeEventListener("mousemove", onMove);
  }, [body, typing]);

  // 画布里的 Ctrl K 是链接；折叠光标导航保持输入态，Escape/Tab 才退出。
  useEffect(() => {
    if (!body || inactive) return;
    const selectedLinkBlock = () => {
      const target = blockTarget(view.state);
      const type = target && definitionOf(store.canvas.codec, target.node.type)?.name;
      return type === "core/button" ||
        type === "core/navigation-link" ||
        type === "core/navigation-submenu"
        ? target
        : null;
    };
    const editableUrl = (target: NonNullable<ReturnType<typeof selectedLinkBlock>>) =>
      !bindingsOf(target.node).url ||
      (definitionOf(store.canvas.codec, target.node.type)?.name === "core/button" &&
        bindingControl(
          store.canvas,
          target.node,
          () => findById(view.state.doc, target.node.attrs.id)?.pos,
          "url",
        )?.editable() === true);
    const previewLink = (event: MouseEvent) => {
      if (!view.editable || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey ||
        !(event.target instanceof Element)) return;
      const button = selectedLinkBlock();
      if (
        button?.node.attrs.tagName !== "button" &&
        button?.node.attrs.url &&
        editableUrl(button) &&
        view.nodeDOM(button.pos)?.contains(event.target.closest(".npe-button"))
      ) {
        setLinkRequested(true);
        return;
      }
      const anchor = event.target.closest<HTMLAnchorElement>("a[href]");
      if (anchor?.closest("[contenteditable]") !== view.dom) return;
      event.preventDefault();
      syncNativeTextSelection(view);
      if (linkAt(view.state)?.href === anchor.getAttribute("href")) setLinkRequested("pointer");
    };
    const onKey = (event: KeyboardEvent) => {
      const target = event.target;
      if (event.key === "Escape" && linkRequested === "pointer" && target instanceof Node && view.dom.contains(target)) {
        setLinkRequested(false);
        return;
      }
      if (event.altKey && !event.ctrlKey && !event.metaKey && !event.shiftKey && event.key === "F10") {
        if (event.defaultPrevented || event.repeat || event.isComposing || view.composing ||
          app.ui.get().distractionFree || !(target instanceof HTMLElement)) return;
        if (titleHost.contains(target)) {
          const trigger = body.closest(".npe-app")?.querySelector<HTMLElement>(
            ":scope > .npe-app__header .npe-header__inserter-toggle",
          );
          if (trigger && !trigger.closest("[inert], [hidden]")) {
            event.preventDefault();
            trigger.focus({ preventScroll: true });
          }
        } else if (view.dom.contains(target) && blockSpan(view.state)) {
          event.preventDefault();
          setTyping(false);
          setToolbarFocusFrom(target);
        }
        return;
      }
      // 引文内嵌视图自行处理链接与选区，不能转交给正文的快捷键。
      if (event.target instanceof Element && event.target.closest('cite[contenteditable="true"],[data-richtext-editable]')) {
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
          event.preventDefault();
          event.stopPropagation();
        }
        return;
      }
      if (event.target instanceof Element && event.target.closest("input, textarea, select"))
        return;
      const mod = event.ctrlKey || event.metaKey;
      if (
        mod &&
        !event.shiftKey &&
        !event.altKey &&
        event.key.toLowerCase() === "k" &&
        view.dom.contains(document.activeElement)
      ) {
        event.preventDefault();
        event.stopPropagation();
        if (!event.isComposing) syncNativeTextSelection(view);
        const button = selectedLinkBlock();
        if (
          view.editable &&
          (button
            ? button.node.attrs.tagName !== "button" && editableUrl(button)
            : canLink(view.state) || linkAt(view.state))
        )
          setLinkRequested(true);
        return;
      }
      if (event.target instanceof Node && view.dom.contains(event.target)) {
        if (["Escape", "Tab"].includes(event.key)) setTyping(false);
        else if (
          !event.shiftKey &&
          ["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Enter", "Backspace"].includes(
            event.key,
          )
        )
          setTyping(true);
      }
    };
    // 先让 ProseMirror 处理画布按键，再拦住后台的命令面板快捷键。
    body.addEventListener("keydown", onKey);
    body.addEventListener("click", previewLink);
    return () => {
      body.removeEventListener("keydown", onKey);
      body.removeEventListener("click", previewLink);
    };
  }, [app, body, view, store, inactive, titleHost, linkRequested]);

  // 只对可操作的作者区块覆盖浏览器菜单；动态预览内部没有独立区块入口。
  useLayoutEffect(() => {
    if (inactive) return;
    const onContextMenu = (event: MouseEvent) => {
      if (!view.editable || !view.dom.ownerDocument.hasFocus() || !canvasPreferences(view.state).allowRightClickOverrides || app.ui.get().mode !== "visual" || !(event.target instanceof Node) || !view.dom.contains(event.target)) return;
      let pos: number;
      try { pos = view.posAtDOM(event.target, 0); } catch { return; }
      const resolved = view.state.doc.resolve(pos);
      let blockPos: number | null = null;
      const at = view.state.doc.nodeAt(pos);
      const atDom = at ? view.nodeDOM(pos) : null;
      if (at && atDom?.contains(event.target) && definitionOf(store.canvas.codec, at.type)) blockPos = pos;
      else for (let depth = resolved.depth; depth > 0; depth--) {
        if (definitionOf(store.canvas.codec, resolved.node(depth).type)) { blockPos = resolved.before(depth); break; }
      }
      if (blockPos === null) return;
      const span = blockSpan(view.state);
      const alreadySelected = span && (span.count > 1 ? blockPos >= span.from && blockPos < span.to : blockPos === span.from);
      if (!alreadySelected) {
        if (!selectBlockAt(blockPos)(view.state, view.dispatch, view)) return;
      }
      if (!blockSpan(view.state)) return;
      const request = { left: event.clientX, top: event.clientY, returnFocus: view.dom };
      setTyping(false); setActive(true); setTitleFocused(false); setContextRequest(request);
      store.canvas.events.dispatchEvent(new CustomEvent<BlockContextMenuRequest>(BLOCK_CONTEXT_MENU_EVENT, { detail: request }));
      event.preventDefault();
    };
    // 阻止浏览器在右键按下时先折叠多块选区；真正的菜单仍由 contextmenu 打开。
    const keepSelection = (event: MouseEvent) => {
      if (event.button !== 2 || !view.editable || !view.dom.ownerDocument.hasFocus() || !canvasPreferences(view.state).allowRightClickOverrides || app.ui.get().mode !== "visual" || !(event.target instanceof Node) || !view.dom.contains(event.target)) return;
      try {
        const pos = view.posAtDOM(event.target, 0), resolved = view.state.doc.resolve(pos);
        if (definitionOf(store.canvas.codec, view.state.doc.nodeAt(pos)?.type ?? view.state.doc.type) || Array.from({ length: resolved.depth }, (_, index) => resolved.node(index + 1)).some(node => definitionOf(store.canvas.codec, node.type))) event.preventDefault();
      } catch { /* 动态视图没有作者位置时保留浏览器行为。 */ }
    };
    view.dom.addEventListener("mousedown", keepSelection, true);
    view.dom.addEventListener("contextmenu", onContextMenu);
    return () => { view.dom.removeEventListener("mousedown", keepSelection, true); view.dom.removeEventListener("contextmenu", onContextMenu); };
  }, [view, store, app, inactive]);

  const tools = (
    <BlockTools
      store={store}
      contextRequest={contextRequest}
      onContextClose={() => setContextRequest(null)}
      focusFrom={toolbarFocusFrom}
      onFocusHandled={() => setToolbarFocusFrom(null)}
      container={body}
      announce={announce}
      fixed={!ui.zoomedOut && !phone && ui.fixedToolbar}
      mobile={!ui.zoomedOut && phone}
      onCreatePattern={setCreating}
      onLockBlock={(lockBlockId) => app.ui.set({ lockBlockId })}
      onRenameBlock={(renameBlockId) => app.ui.set({ renameBlockId })}
      onEditBlockHtml={(id) => toggleBlockHtml(view, store.canvas.codec, id)}
      onVisibilityBlock={(visibilityBlockIds) => app.ui.set({ visibilityBlockIds })}
      linkRequested={linkRequested}
      onLinkClose={() => setLinkRequested(false)}
    />
  );
  // 手机与顶部固定栏保持可用；桌面浮动栏对所有正文文字使用同一输入态。
  const fixedTools = !phone && ui.fixedToolbar && !titleFocused;
  const showTools = !inactive && (
    contextRequest !== null || linkRequested ||
    ((active || fixedTools) && (!typing || phone || ui.fixedToolbar) && !ui.distractionFree));
  const canvas = (
    <div
      class={inlinePart ? "npe-inline-part-canvas" : `npe-app__canvas is-device-${ui.device}${hasDevicePreview ? " is-device-preview" : ""}${ui.zoomedOut ? " is-zoomed-out" : ""}${regionStage ? " is-region-stage" : ""}`}
      data-npe-flow-root={inlinePart ? "inline" : designRoot ? "design" : undefined}
      ref={resizeCanvas ? setStage : null}
      style={{
        ...(previewWidth !== undefined && { "--npe-device-preview-width": `${previewWidth}px` }),
        ...(height !== undefined && { "--npe-device-preview-height": `${height}px`, "--npe-preview-viewport-height-unit": `${height / 100}px` }),
      }}
      role="region"
      aria-label={__("Canvas.EditorCanvas")}
    >
      {resizeCanvas && limits.width > MIN_PREVIEW_WIDTH && (
        <div key="region-resizers" class="npe-region-resizers">
          {(["left", "right"] as const).map((side) => (
            <RegionResizeHandle
              key={side}
              side={side}
              frameId={frameId}
              width={Math.min(limits.width, previewWidth ?? limits.width)}
              limit={limits.width}
              onChange={resizePreview}
            />
          ))}
        </div>
      )}
      {ui.mode === "code" && <CodeEditor />}
      <div
        key="frame"
        id={resizeCanvas ? frameId : undefined}
        class={`npe-app__frame npe-body ${typing ? "is-typing" : ""}`}
        ref={setBody}
        hidden={ui.mode === "code"}
      >
        {hasTitle && createPortal(<PostTitle />, titleHost)}
        {ui.showContentTemplate && ui.contentTemplate && ui.mode === "visual" && !ui.zoomedOut && body &&
          <ContentTemplateCanvas template={ui.contentTemplate} canvasHost={canvasHost} titleHost={titleHost} />}
        {ui.zoomedOut && body && (
          <SectionOverview
            frame={body}
            host={canvasHost}
            selected={sectionId}
            onSelect={setSectionId}
          />
        )}
        {creating && (
          <CreatePatternDialog
            store={store}
            from={creating.from}
            to={creating.to}
            onClose={() => setCreating(null)}
            announce={announce}
          />
        )}
        {!inactive && !ui.zoomedOut && (
          <>
            <GapInserter
              store={store}
              container={body}
              announce={announce}
              onBrowseAll={(at) => app.ui.set({ secondary: "inserter", insertAt: at })}
            />
            <GroupAppender
              store={store}
              announce={announce}
              onBrowseAll={(at, parentId) =>
                app.ui.set({ secondary: "inserter", insertAt: at, insertParentId: parentId })
              }
            />
            <DefaultAppender
              store={store}
              container={body}
              announce={announce}
              onBrowseAll={(at) => app.ui.set({ secondary: "inserter", insertAt: at })}
            />
            <SlashMenu
              store={store}
              container={body}
              options={store.canvas.slash}
              announce={announce}
            />
          </>
        )}
      </div>
    </div>
  );
  return (
    <>
      {phone && !ui.zoomedOut && ui.mode === "visual" && showTools && (
        <div class="npe-phone-tools" ref={setPhoneToolbar} />
      )}
      {canvas}
      <QuoteFormatToolbar
        store={store}
        enabled={!inactive && ui.mode === "visual" && !ui.distractionFree && !ui.zoomedOut}
        announce={announce}
      />
      {(ui.zoomedOut ? sectionId && view.editable : ui.mode === "visual" && showTools) &&
        createPortal(tools, toolbarHost)}
    </>
  );
}
