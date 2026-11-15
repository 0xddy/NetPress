import { canCreateNote, requestNote } from "../canvas/editor-notes";
import { postTitleLevels } from "../inspector/PostLeafSettingsPanel";
import { SocialLinksTools } from "./SocialLinksTools";
import { postTemplateAllowsWidth } from "../canvas/query-navigation";
import { blockEditingMode, editedSectionId, editingSection, enterDesignEditing, exitDesignEditing, isTemplatePartContentOnly } from "../canvas/editing-mode";
import { IconToolbar } from "./IconToolbar";
import { POST_COMMENTS, transformPostComments } from "../canvas/post-comments";
import { activeBlockVariation } from "../canvas/names";
import { closeHistory } from "prosemirror-history";
import { gifImageId, isGifVideo } from "../canvas/gif-video";
import type { MediaInfo } from "../media/service";
/**
 * 区块工具栏（照 WordPress 7.1 的 block-editor-block-contextual-toolbar）：浮在当前区块左上方，
 * 随选中区块一起滚动。白底、1px 深色边、圆角 2、高 48，组之间一条 1px 竖线。
 * 从左到右：（嵌套时左边另挂一个父级选择器）区块图标（点开「变换为 / 包进」）、拖动把手、上移下移（两个 36×20 叠放）
 * ｜ 这个区块自己的控件（对齐 / 宽度 + 按区块换的那一段）｜ 文字格式（加粗、斜体、链接、更多）｜ 选项 ⋮。
 * 多选时换成：数量 + 把手 + 移动 ｜ 组合 ｜ 选项。
 * 键盘：Alt F10 把焦点放进工具栏，← → 在按钮之间走。
 */
import type { ComponentChildren } from "preact";
import { useContext, useEffect, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import type { Command, EditorState } from "prosemirror-state";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import {
  blockRange,
  blockSpan,
  blockTarget,
  columnsGridVariation,
  containerTransformOptions,
  definitionOf,
  duplicateBlocks,
  insertParagraph,
  removeBlocks,
  selectBlockAt,
  ungroupBlocks,
  setBlockAttr,
  setBlockAttrs,
  transformBlock,
  transformGifImage,
  transformColumnsToGrid,
  transformOptions,
  wrapBlocks,
  type BlockTarget,
} from "../canvas/blocks";
import { markDragging } from "../canvas/decorations";
import { SiblingSelection } from "../canvas/block-selection";
import { canChangeBlocks, canRemoveBlock, lockAt } from "../canvas/locks";
import { canRenameBlock } from "../canvas/names";
import { htmlDraft, htmlField } from "../canvas/inline-html";
import { editableHtmlTag } from "../canvas/block-html";
import { currentViewport, isBlockHidden, visibilityTargets } from "../canvas/visibility";
import { styleTargets } from "../canvas/styles";
import { AppContext } from "../app/services";
import { templatePartReplaceOption } from "../app/template-part-actions";
import { usePatternActions } from "../patterns/ResolvedPatternActions";
import { patternCreationSpan } from "../patterns/commands";
import type { CreatePatternRequest } from "../patterns/CreatePatternDialog";
import { styleMenu } from "./styles";
import { isBlockMoving, moveBlocksAnimated } from "../canvas/move";
import { BLOCK_CONTEXT_MENU_EVENT, canvasPreferences, type BlockContextMenuRequest } from "../canvas/preferences";
import type { MenuGroup } from "../app/components/DropdownMenu";
import type { AttributeSchema } from "../schema/definitions";
import { px, relativeRect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import { BlockFormats } from "./BlockFormats";
import { bindingsOf, boundContent, hasBindings } from "../bindings/service";
import { copyBlocks, copyBlocksHtml } from "./clipboard";
import { BlockSegment, buttonLinkEdit, navigationLinkEdit, type LinkEdit } from "./segments";
import { ToolbarButton, ToolbarGroup, ToolbarMenu, useToolbarRoving } from "./ToolbarParts";
import { WpLinkPopover } from "./WpLinkPopover";
import { groupChoices, groupLayout, groupMode } from "../inspector/layout/group-layout";
import { LayoutToolbar } from "./LayoutToolbar";
import { ButtonGroupLayout, canvasWidthHint, canvasWidthOptions } from "./ButtonGroupLayout";
import { TermTools } from "./TermTools";
import { RssTools } from "./RssTools";
import { LatestPostsTools } from "./LatestPostsTools";
import { QueryDesignTools } from "./QueryDesignTools";
import { canReplaceQueryDesign } from "../patterns/commands";
import { LAYOUT_STYLE_BLOCKS, toolbarBlockStyles } from "./section-styles";
import "./wp-block-tools.css";
import "./block-html.css";

/** 工具栏高度与它离区块的距离（同 WP：48 高、margin 8）。 */
const BAR_HEIGHT = 48;
const BAR_GAP = 8;

/** 对齐 / 宽度的名字与图标（同 WP 的「更改对齐方式」菜单）。 */
const ALIGNS: Readonly<Record<string, { readonly label: string; readonly icon: string }>> = {
  none: {
    get label() {
      return __("BlockToolbar.AlignNone");
    },
    icon: "align-none",
  },
  left: {
    get label() {
      return __("Main.AlignLeft");
    },
    icon: "position-left",
  },
  center: {
    get label() {
      return __("BlockTools.AlignCenter");
    },
    icon: "position-center",
  },
  right: {
    get label() {
      return __("Main.AlignRight");
    },
    icon: "position-right",
  },
  wide: {
    get label() {
      return __("LayoutPanel.WideWidth");
    },
    icon: "stretch-wide",
  },
  full: {
    get label() {
      return __("BlockTools.FullWidth");
    },
    icon: "stretch-full-width",
  },
};

const PLACEMENTS: readonly string[] = ["none", "left", "center", "right"];
const WIDTHS: readonly string[] = ["wide", "full"];

/** 段落与标题的 align 是文本对齐，独立于其他区块的版式宽度。 */
const TEXT_ALIGNS: typeof ALIGNS = {
  left: {
    get label() {
      return __("BlockTools.AlignTextLeft");
    },
    icon: "align-left",
  },
  center: {
    get label() {
      return __("BlockTools.AlignTextCenter");
    },
    icon: "align-center",
  },
  right: {
    get label() {
      return __("BlockTools.AlignTextRight");
    },
    icon: "align-right",
  },
};

export interface BlockToolsProps {
  readonly contextRequest?: BlockContextMenuRequest | null | undefined;
  readonly onContextClose?: (() => void) | undefined;
  readonly store: EditorStore;
  /** 定位用的容器（position: relative 的那一层）。 */
  readonly container: HTMLElement | null;
  /** 顶部工具栏模式，由外壳放进顶栏。 */
  readonly fixed?: boolean | undefined;
  /** 手机工具栏停在顶栏下方，使用横排移动按钮。 */
  readonly mobile?: boolean | undefined;
  /** Alt+F10 来自画布；工具栏挂载后接管焦点，并允许 Escape 返回。 */
  readonly focusFrom?: HTMLElement | null | undefined;
  readonly onFocusHandled?: (() => void) | undefined;
  readonly announce: (text: string) => void;
  /** 打开「创建样板」（工具栏会随焦点进出卸掉，对话框挂在外壳里）。 */
  readonly onCreatePattern?: ((request: CreatePatternRequest) => void) | undefined;
  /** 按稳定 ID 交给外壳打开锁定弹窗。 */
  readonly onLockBlock?: ((id: string) => void) | undefined;
  readonly onRenameBlock?: ((id: string) => void) | undefined;
  readonly onEditBlockHtml?: ((id: string) => void) | undefined;
  readonly onVisibilityBlock?: ((ids: readonly string[]) => void) | undefined;
  /** 外壳保留 Ctrl K 的打开请求，直到链接浮层关闭。 */
  readonly linkRequested?: boolean | "pointer" | undefined;
  readonly onLinkClose?: (() => void) | undefined;
}

interface Placement {
  readonly top: number;
  readonly left: number;
}

/** 区块工具栏。 */
export function BlockTools(props: BlockToolsProps) {
  const { store, container, announce, fixed = false, mobile = false } = props;
  const docked = fixed || mobile;
  const app = useContext(AppContext);
  const notifyStyle = (text: string) => {
    app?.notices.notify(text);
    announce(text);
  };
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const range = blockRange(state);
  const target = range ? null : blockTarget(state);
  const patternActions = usePatternActions(store, target?.node ?? null, announce, app?.data?.urls?.patterns);
  const htmlId =
    target && htmlDraft(state, target.node.attrs.id) ? String(target.node.attrs.id) : null;
  const anchorPos = range ? range.from : target?.pos;
  const [placement, setPlacement] = useState<Placement | null>(null);
  const root = useRef<HTMLDivElement>(null);
  const returnFocus = useRef<HTMLElement | null>(null);
  const roving = useToolbarRoving(root);
  const [requestedContext, setRequestedContext] = useState<BlockContextMenuRequest | null>(null);
  const contextRequest = props.contextRequest ?? requestedContext;
  const closeContext = () => { setRequestedContext(null); props.onContextClose?.(); };
  useLayoutEffect(() => {
    const open = (event: Event) => {
      if (!view.editable || !canvasPreferences(view.state).allowRightClickOverrides || !blockSpan(view.state)) return;
      setRequestedContext((event as CustomEvent<BlockContextMenuRequest>).detail);
    };
    store.canvas.events.addEventListener(BLOCK_CONTEXT_MENU_EVENT, open);
    return () => store.canvas.events.removeEventListener(BLOCK_CONTEXT_MENU_EVENT, open);
  }, [store, view]);

  // 滚动时重新测量位置，以便跟随具有 sticky 定位的区块本体。
  const scroller = useMemo(
    () => (docked ? null : (container?.closest<HTMLElement>(".npe-app__canvas") ?? null)),
    [container, docked],
  );

  useLayoutEffect(() => {
    if (docked) return;
    if (anchorPos === undefined || !container) {
      setPlacement(null);
      return;
    }
    let nextFrame = 0;
    const measure = () => {
      cancelAnimationFrame(nextFrame);
      const dom = (htmlId && htmlField(view, htmlId)) || view.nodeDOM(anchorPos);
      if (!(dom instanceof HTMLElement)) {
        setPlacement(null);
        return;
      }
      const rect = relativeRect(dom, container);
      if (isBlockMoving(dom)) nextFrame = requestAnimationFrame(measure);
      const above = rect.top - BAR_HEIGHT - BAR_GAP;
      const viewportTop = scroller ? relativeRect(scroller, container).top : above;
      // 首块仍在视区内时，工具栏不能落到外壳顶栏后面。
      const next: Placement = { top: rect.top < viewportTop ? above : Math.max(above, viewportTop), left: rect.left };
      setPlacement((current) =>
        current && current.top === next.top && current.left === next.left ? current : next,
      );
    };
    measure();
    if (!nextFrame) nextFrame = requestAnimationFrame(measure);
    // 侧栏开合、设备预览换宽度时重新量，已滚出视区的区块仍带走工具栏。
    scroller?.addEventListener("scroll", measure);
    const observer = typeof ResizeObserver !== "undefined" ? new ResizeObserver(measure) : null;
    observer?.observe(container);
    return () => {
      cancelAnimationFrame(nextFrame);
      scroller?.removeEventListener("scroll", measure);
      observer?.disconnect();
    };
  }, [htmlId, state, anchorPos, container, view, scroller, docked]);

  // 每次重画后让工具栏里有一个按钮能用 Tab 停进来
  useLayoutEffect(() => {
    roving.sync();
    if (props.focusFrom && roving.focusFirst()) {
      returnFocus.current = props.focusFrom;
      props.onFocusHandled?.();
    }
  });

  const onToolbarKey = (event: KeyboardEvent) => {
    const source = returnFocus.current;
    if (event.key === "Escape" && !event.defaultPrevented && source) {
      returnFocus.current = null;
      event.preventDefault();
      event.stopPropagation();
      if (source.isConnected && source !== view.dom && !source.closest("[inert], [hidden]"))
        source.focus({ preventScroll: true });
      else view.focus();
      return;
    }
    roving.onKeyDown(event);
  };

  if (anchorPos === undefined || (!docked && !placement)) return null;

  const run = (command: Command, said?: string) => {
    if (!command(view.state, view.dispatch, view)) return;
    view.focus();
    if (said) announce(said);
  };
  const can = (command: Command) => command(view.state);
  const focus = () => view.focus();
  const span = blockSpan(state);
  const moveLocked = span !== null && !canChangeBlocks(state, span.from, span.to, "move");
  const removable =
    span !== null && canChangeBlocks(state, span.from, span.to, "remove") && can(removeBlocks);
  const baseDefinition = target ? definitionOf(codec, target.node.type) : undefined;
  const activeVariation = baseDefinition && target ? activeBlockVariation(baseDefinition, target.node) : undefined;
  const definition = activeVariation && baseDefinition
    ? { ...baseDefinition, title: activeVariation.title, icon: activeVariation.icon ?? baseDefinition.icon }
    : baseDefinition;
  const lock = target ? lockAt(state, target.pos) : null;
  const blockId = target?.node.attrs.id;
  const defaultEditing = span !== null && (() => {
    for (let pos = span.from; pos < span.to;) {
      if (blockEditingMode(state, pos) !== "default") return false;
      pos += state.doc.nodeAt(pos)!.nodeSize;
    }
    return true;
  })();
  const designCommand = target && typeof blockId === "string" && editingSection(state, target.pos)?.id === blockId
    ? editedSectionId(state) === blockId ? exitDesignEditing : enterDesignEditing(blockId) : null;
  const designLabel = editedSectionId(state) === blockId ? __("DesignSection.ExitPattern") : __("DesignSection.EditPattern");
  const replacePart = target ? templatePartReplaceOption(app, target.node, target.pos) : null;
  const visibilitySelection = visibilityTargets(codec, state);
  const hidden =
    visibilitySelection.length > 0 &&
    visibilitySelection.every((item) => isBlockHidden(codec, item.node, currentViewport(state)));
  const multiTransforms = range && !hidden
    ? ["core/pullquote", "core/playlist", "core/columns", "core/details", "core/quote"].flatMap((name) => {
        const definition = codec.definitions.get(name);
        const command = transformBlock(codec, name);
        return definition && can(command) ? [{
          id: name,
          label: definition.title,
          icon: definition.icon,
          onSelect: () => run(command, sprintf(__("BlockTools.TransformedTo"), definition.title)),
        }] : [];
      })
    : [];
  const openVisibility =
    visibilitySelection.length > 0 && props.onVisibilityBlock
      ? () => props.onVisibilityBlock?.(visibilitySelection.map((item) => item.id))
      : undefined;
  const openRename =
    target &&
    canRenameBlock(codec, target.node) &&
    typeof blockId === "string" &&
    props.onRenameBlock
      ? () => props.onRenameBlock?.(blockId)
      : undefined;
  const openLock =
    definition &&
    definition.supports?.lock !== false &&
    typeof blockId === "string" &&
    props.onLockBlock
      ? () => props.onLockBlock?.(blockId)
      : undefined;
  const openHtml =
    target &&
    (htmlId || editableHtmlTag(codec, target.node) !== null) &&
    typeof blockId === "string" &&
    props.onEditBlockHtml
      ? () => props.onEditBlockHtml?.(blockId)
      : undefined;
  const openCreate =
    view.editable && store.canvas.patterns.canCreate && props.onCreatePattern && patternCreationSpan(codec, state)
      ? (opener?: HTMLElement, closeMenu?: () => void) => {
          const span = patternCreationSpan(codec, view.state);
          if (span) props.onCreatePattern?.({ from: span.from, to: span.to, opener, closeMenu });
        }
      : undefined;
  const copy = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce(
      (await copyBlocks(view, span))
        ? __("BlockToolbar.Copied")
        : __("BlockToolbar.CouldNotCopyUseCtrlC"),
    );
    view.focus();
  };
  const cut = async () => {
    const before = view.state;
    const span = blockSpan(before);
    if (
      !span ||
      !canChangeBlocks(before, span.from, span.to, "remove") ||
      !removeBlocks(before)
    )
      return;
    if (!(await copyBlocks(view, span))) {
      announce(__("BlockTools.CouldNotCopyPleaseUseCtrlX"));
      return;
    }
    // 剪贴板写入期间选区或文档可能变化，避免删除另一块或刚锁定的区块。
    if (view.state.doc !== before.doc || !view.state.selection.eq(before.selection)) return;
    run(removeBlocks, __("BlockTools.CutToClipboard"));
  };
  const copyHtml = async () => {
    const span = blockSpan(view.state);
    if (!span) return;
    announce(
      (await copyBlocksHtml(store, span))
        ? __("BlockToolbar.HTMLCopied")
        : __("BlockToolbar.CouldNotCopy"),
    );
    view.focus();
  };

  /** 「选项」⋮ 菜单（同 WP 的区块设置菜单，只列我们支持的）。 */
  const fullOptionGroups = (title: string): readonly MenuGroup[] => [
    {
      items: [
        {
          id: "copy",
          label: __("PublishPanel.Copy"),
          shortcut: "Ctrl+C",
          onSelect: () => void copy(),
        },
        ...(removable
          ? [
              {
                id: "cut",
                label: __("BlockTools.Cut"),
                shortcut: "Ctrl+X",
                onSelect: () => void cut(),
              },
            ]
          : []),
        {
          id: "duplicate",
          label: __("ListView.Duplicate"),
          shortcut: "Ctrl+Shift+D",
          disabled: !can(duplicateBlocks),
          onSelect: () => run(duplicateBlocks, __("Create.Duplicated")),
        },
        {
          id: "before",
          label: __("ListView.AddBefore"),
          shortcut: "Ctrl+Alt+T",
          disabled: !can(insertParagraph("before")),
          onSelect: () => run(insertParagraph("before"), __("BlockTools.ParagraphInsertedBefore")),
        },
        {
          id: "after",
          label: __("ListView.AddAfter"),
          shortcut: "Ctrl+Alt+Y",
          disabled: !can(insertParagraph("after")),
          onSelect: () => run(insertParagraph("after"), __("BlockTools.ParagraphInsertedAfter")),
        },
      ],
    },
    ...(app && canCreateNote(app) ? [{ items: [{ id: "add-note", label: __("Notes.Add"), shortcut: "Ctrl+Alt+M", onSelect: () => requestNote(app) }] }] : []),
    styleMenu(store, styleTargets(view.state), notifyStyle),
    {
      items: [
        ...(replacePart ? [replacePart] : []),
        ...(can(wrapBlocks(codec, "core/group"))
          ? [
              {
                id: "group",
                label: __("BlockToolbar.Group"),
                onSelect: () => run(wrapBlocks(codec, "core/group"), __("BlockTools.Grouped")),
              },
            ]
          : []),
        ...(target && can(ungroupBlocks)
          ? [
              {
                id: "ungroup",
                label: __("BlockToolbar.Ungroup"),
                onSelect: () => run(ungroupBlocks, __("BlockTools.Ungrouped")),
              },
            ]
          : []),
        ...(openLock
          ? [
              {
                id: "lock",
                label: lock?.move || lock?.remove ? __("ListView.Unlock") : __("ListView.Locked"),
                icon: lock?.move || lock?.remove ? "unlock" : "lock-outline",
                onSelect: openLock,
              },
            ]
          : []),
        ...(openRename
          ? [
              {
                id: "rename",
                label: __("ListView.Rename"),
                shortcut: "Ctrl+Alt+R",
                closeOnSelect: false,
                onSelect: openRename,
              },
            ]
          : []),
        ...(openHtml
          ? [
              {
                id: "edit-html",
                label: htmlId ? __("BlockHtml.Visual") : __("BlockHtml.Edit"),
                onSelect: openHtml,
              },
            ]
          : []),
        ...(openVisibility
          ? [
              {
                id: "visibility",
                label: hidden ? __("QueryPanel.Show") : __("ListView.Hide"),
                shortcut: "Ctrl+Shift+H",
                closeOnSelect: false,
                onSelect: openVisibility,
              },
            ]
          : []),
        ...(openCreate
          ? [{ id: "pattern", label: __("ListView.CreatePattern"), hasPopup: "dialog" as const, closeOnSelect: false, onSelect: openCreate }]
          : []),
        ...(store.context
          ? [{ id: "html", label: __("BlockToolbar.CopyAsHTML"), onSelect: () => void copyHtml() }]
          : []),
      ],
    },
    { items: target ? patternActions.items(target.node, target.pos) : [] },
    {
      items: removable
        ? [
            {
              id: "remove",
              label: __("Common.Delete"),
              shortcut: "Shift+Alt+Z",
              destructive: true,
              onSelect: () => run(removeBlocks, sprintf(__("ListView.Deleted"), title)),
            },
          ]
        : [],
    },
  ];

  const partContent = isTemplatePartContentOnly(state);
  const optionGroups = (title: string): readonly MenuGroup[] => defaultEditing ? fullOptionGroups(title)
    : fullOptionGroups(title).map(group => ({
      ...group, items: group.items.filter(item =>
        ["copy", "html", "add-note"].includes(item.id ?? "") ||
        partContent && ["remove", "cut", "duplicate", "before", "after"].includes(item.id ?? "") && !item.disabled),
    })).filter(group => group.items.length > 0);

  const horizontal =
    definition?.name === "core/column" ||
    (definition?.name === "core/button" && target?.parent.attrs.layout?.orientation !== "vertical");
  const movers = (defaultEditing || partContent) && (
    <>
      {defaultEditing && openLock && (lock?.move || lock?.remove) && (
        <ToolbarButton
          label={__("ListView.Unlock")}
          icon="lock"
          aria-haspopup="dialog"
          onClick={(event) => {
            event.currentTarget.focus();
            openLock();
          }}
        />
      )}
      {!moveLocked && (
        <div class="npe-wbt__mover-group">
          {!docked && <DragHandle store={store} announce={announce} />}
          <div class={horizontal ? "npe-wbt__mover is-horizontal" : "npe-wbt__mover"}>
            <ToolbarButton
              label={horizontal ? __("Gallery.MoveLeft") : __("ListView.MoveUp")}
              icon={horizontal ? "chevron-left" : "chevron-up"}
              class="npe-wbt__mover-btn"
              disabled={!can(moveBlocksAnimated(-1))}
              accessibleWhenDisabled
              onClick={() =>
                run(
                  moveBlocksAnimated(-1),
                  horizontal ? __("Gallery.MovedLeft") : __("Create.MovedUp"),
                )
              }
            />
            <ToolbarButton
              label={horizontal ? __("Gallery.MoveRight") : __("ListView.MoveDown")}
              icon={horizontal ? "chevron-right" : "chevron-down"}
              class="npe-wbt__mover-btn"
              disabled={!can(moveBlocksAnimated(1))}
              accessibleWhenDisabled
              onClick={() =>
                run(
                  moveBlocksAnimated(1),
                  horizontal ? __("Gallery.MovedRight") : __("Create.MovedDown"),
                )
              }
            />
          </div>
        </div>
      )}
    </>
  );

  // 嵌套区块：左边挂一个父级选择器（点它选中父区块）
  const overview = app?.ui.get().zoomedOut;
  const overviewStyles = overview && target && definition ? toolbarBlockStyles(store, definition, target.node, run) : null;
  const parent =
    !overview && !docked && target && target.depth > 1 ? parentOf(store, target) : null;
  const label = range
    ? sprintf(__("Create.BlocksSelected"), range.count)
    : __("BlockTools.BlockTools");

  return (
    <div
      class={`npe-wbt-wrap ${mobile ? "is-mobile" : fixed ? "is-fixed" : ""}`}
      style={
        !docked && placement ? { top: px(placement.top), left: px(placement.left) } : undefined
      }
    >
      {parent && (
        <div class="npe-wbt__parent">
          <ToolbarButton
            label={sprintf(__("BlockTools.Select"), parent.title)}
            icon={parent.icon}
            onClick={() =>
              run(selectBlockAt(parent.pos), sprintf(__("BlockTools.Selected"), parent.title))
            }
          />
        </div>
      )}
      <div
        class={`npe-wbt ${parent ? "has-parent" : ""}`}
        role="toolbar"
        aria-orientation="horizontal"
        aria-label={label}
        ref={root}
        onKeyDown={onToolbarKey}
      >
        <div class="npe-wbt__bar">
          {designCommand && designCommand(state, undefined, view) && <ToolbarGroup>
            <ToolbarButton label={designLabel} onClick={() => run(designCommand)}>{designLabel}</ToolbarButton>
          </ToolbarGroup>}
          {target && blockEditingMode(state, target.pos) === "disabled" ? null : <>
          {overview && defaultEditing && target && definition ? (
            <>
              <ToolbarGroup class="npe-wbt__group--block">
                {overviewStyles?.items.length ? (
                  <ToolbarMenu
                    label={definition.title}
                    icon={definition.icon}
                    groups={[{ label: __("BlockStyles.Styles"), items: overviewStyles.items }]}
                    onClose={focus}
                  />
                ) : (
                  <ToolbarButton
                    label={definition.title}
                    icon={definition.icon}
                    disabled
                    accessibleWhenDisabled
                  />
                )}
                {movers}
              </ToolbarGroup>
              {overviewStyles?.shuffle && (
                <ToolbarGroup>
                  <ToolbarButton
                    label={__("Zoom.ShuffleStyles")}
                    icon="color"
                    onClick={() => run(overviewStyles.shuffle!)}
                  />
                </ToolbarGroup>
              )}
              <ToolbarGroup>
                <ToolbarMenu
                  contextRequest={contextRequest}
                  onContextClose={closeContext}
                  label={__("MoreMenu.Options")}
                  icon="more-vertical"
                  placement="bottom-end"
                  groups={() => optionGroups(definition.title)}
                  onClose={focus}
                />
              </ToolbarGroup>
            </>
          ) : htmlId && openHtml ? (
            <>
              <ToolbarGroup>
                <ToolbarButton
                  class="npe-wbt__visual"
                  label={__("BlockHtml.Visual")}
                  onClick={openHtml}
                >
                  {__("BlockHtml.Visual")}
                </ToolbarButton>
              </ToolbarGroup>
              <ToolbarGroup>
                <ToolbarMenu
                  contextRequest={contextRequest}
                  onContextClose={closeContext}
                  label={__("MoreMenu.Options")}
                  icon="more-vertical"
                  placement="bottom-end"
                  groups={() => optionGroups(definitionOf(codec, target!.node.type)?.title ?? "")}
                  onClose={() => htmlField(view, htmlId)?.querySelector("textarea")?.focus()}
                />
              </ToolbarGroup>
            </>
          ) : range ? (
            <>
              <ToolbarGroup class="npe-wbt__group--block">
                <span class="npe-wbt__count">
                  {sprintf(__("BlockToolbar.Blocks"), range.count)}
                </span>
                {multiTransforms.length > 0 && (
                  <ToolbarMenu
                    label={__("BlockToolbar.TransformTo")}
                    icon={multiTransforms[0]!.icon}
                    groups={[{ items: multiTransforms }]}
                    onClose={focus}
                  />
                )}
                {hidden ? (
                  <ToolbarButton
                    label={__("ListView.Hide")}
                    icon="unseen"
                    onClick={(event) => {
                      event.currentTarget.focus();
                      openVisibility?.();
                    }}
                    aria-haspopup="dialog"
                  />
                ) : (
                  movers
                )}
              </ToolbarGroup>
              {!hidden && can(wrapBlocks(codec, "core/group")) && (
                <ToolbarGroup>
                  {groupChoices("multiSelection").map((item) => (
                    <ToolbarButton
                      key={item.value}
                      label={item.label}
                      icon={item.icon}
                      onClick={() =>
                        run(
                          wrapBlocks(codec, "core/group", groupLayout(null, item.value)!),
                          __("BlockTools.Grouped"),
                        )
                      }
                    />
                  ))}
                </ToolbarGroup>
              )}
              <ToolbarGroup>
                <ToolbarMenu
                  contextRequest={contextRequest}
                  onContextClose={closeContext}
                  label={__("MoreMenu.Options")}
                  icon="more-vertical"
                  placement="bottom-end"
                  groups={() => optionGroups(sprintf(__("BlockToolbar.Blocks"), range.count))}
                  onClose={focus}
                />
              </ToolbarGroup>
            </>
          ) : (
            target && (
              <SingleBlockTools
                store={store}
                state={state}
                target={target}
                hidden={hidden}
                onVisibility={openVisibility}
                movers={movers}
                run={run}
                can={can}
                announce={announce}
                optionGroups={optionGroups}
                contextRequest={contextRequest}
                onContextClose={closeContext}
                linkRequested={props.linkRequested}
                onLinkClose={props.onLinkClose}
              />
            )
          )}
          </>}
        </div>
      </div>
      {patternActions.dialog}
    </div>
  );
}

/** 父区块（标题与图标，点了要选中的位置）。 */
function parentOf(
  store: EditorStore,
  target: BlockTarget,
): { readonly pos: number; readonly title: string; readonly icon: string } | null {
  const { view, codec } = store.canvas;
  const $pos = view.state.doc.resolve(target.pos);
  if ($pos.depth === 0) return null;
  const pos = $pos.before($pos.depth);
  const node = view.state.doc.nodeAt(pos);
  if (!node) return null;
  const definition = definitionOf(codec, node.type);
  return {
    pos,
    title: definition?.title ?? __("BlockTools.ParentBlock"),
    icon: definition?.icon ?? "block-default",
  };
}

interface SingleProps {
  readonly hidden: boolean;
  readonly onVisibility?: (() => void) | undefined;
  readonly store: EditorStore;
  readonly state: EditorState;
  readonly target: BlockTarget;
  readonly movers: ComponentChildren;
  readonly run: (command: Command, said?: string) => void;
  readonly can: (command: Command) => boolean;
  readonly announce: (text: string) => void;
  readonly optionGroups: (title: string) => readonly MenuGroup[];
  readonly contextRequest?: BlockContextMenuRequest | null | undefined;
  readonly onContextClose?: (() => void) | undefined;
  readonly linkRequested?: boolean | "pointer" | undefined;
  readonly onLinkClose?: (() => void) | undefined;
}

/** 单个区块的几组控件。 */
function SingleBlockTools(props: SingleProps) {
  const { store, target, run, can, announce } = props;
  const { view, codec } = store.canvas;
  const definition = definitionOf(codec, target.node.type);
  const section = editingSection(props.state, target.pos);
  const defaultEditing = blockEditingMode(props.state, target.pos) === "default" && (!section || editedSectionId(props.state) === section.id);
  const variation =
    definition?.name === "core/group"
      ? groupChoices().find((item) => item.value === groupMode(target.node.attrs.layout))
      : undefined;
  const termsVariation = definition ? activeBlockVariation(definition, target.node) : undefined;
  const title =
    variation?.label ??
    termsVariation?.title ??
    definition?.title ??
    String(target.node.attrs.type ?? __("InserterLibrary.Blocks"));
  const icon = variation?.icon ?? termsVariation?.icon ?? definition?.icon ?? "block-default";
  const focus = () => view.focus();

  // 属性模式的链接浮层（图片的链接、按钮的地址）：换了区块就关
  const [localLink, setLinkEdit] = useState<LinkEdit | null>(null);
  const button = definition?.name === "core/button";
  const navigationItem = ["core/navigation-link", "core/navigation-submenu"].includes(
    definition?.name ?? "",
  );
  const quote = ["core/quote", "core/pullquote"].includes(definition?.name ?? "");
  const buttonEdit = button ? buttonLinkEdit(store, target, run) : null;
  const linkEdit =
    (button
      ? localLink && target.node.attrs.tagName !== "button" && buttonEdit?.editable
        ? buttonEdit
        : null
      : localLink) ??
    (((button && target.node.attrs.tagName !== "button") || navigationItem) &&
    props.linkRequested &&
    (button ? buttonEdit?.editable : !bindingsOf(target.node).url)
      ? navigationItem
        ? navigationLinkEdit(store, target, run)
        : buttonEdit
      : null);
  const [linkHost, setLinkHost] = useState<HTMLDivElement | null>(null);
  const buttonDom = button ? view.nodeDOM(target.pos) : null;
  const buttonAnchor =
    buttonDom instanceof HTMLElement
      ? buttonDom.matches(".npe-button, .np-button")
        ? buttonDom
        : buttonDom.querySelector<HTMLElement>(".npe-button, .np-button")
      : null;
  const targetId = String(target.node.attrs.id ?? target.pos);
  const urlBinding = JSON.stringify(button ? bindingsOf(target.node) : bindingsOf(target.node).url);
  useLayoutEffect(() => setLinkEdit(null), [targetId, target.node.attrs.tagName, urlBinding]);

  // 「变换为 / 包进」
  const removable = canRemoveBlock(props.state, target.pos);
  const gifId = definition?.name === "core/image" ? gifImageId(target.node.attrs) : null;
  const [gifMedia, setGifMedia] = useState<MediaInfo | null>(null);
  useEffect(() => {
    if (gifId === null) return;
    let current = true;
    void store.media.get(gifId).then(item => {
      if (current) setGifMedia(item);
    }).catch(() => { if (current) setGifMedia(null); });
    return () => { current = false; };
  }, [store.media, gifId]);
  const gifTransform = gifMedia?.id === gifId && removable ? transformGifImage(codec, gifMedia) : null;
  const toGifVideo = gifTransform && can(gifTransform) ? gifTransform : null;
  const videoVariation = definition?.name === "core/video" && removable
    ? definition.variations?.find(item => item.name === (isGifVideo(target.node.attrs) ? "video" : "gif")) : undefined;
  const videoTransform = videoVariation && !Object.keys(videoVariation.attributes).some(name => bindingsOf(target.node)[name])
    ? setBlockAttrs(videoVariation.attributes) : null;
  const videoChange = videoTransform && can(videoTransform) ? videoTransform : null;
  const comments = POST_COMMENTS.some(name => name === definition?.name);
  const transform = (name: string) => comments && POST_COMMENTS.some((item) => item === name)
    ? transformPostComments(codec, name) : transformBlock(codec, name);
  const commentTransforms = comments ? POST_COMMENTS.flatMap((name) => {
    const item = codec.definitions.get(name);
    return item && name !== definition?.name ? [item] : [];
  }) : [];
  const layoutStyles = definition && LAYOUT_STYLE_BLOCKS.has(definition.name);
  const directTransforms = comments ? commentTransforms : transformOptions(codec, target);
  const transforms = definition
    ? [...(layoutStyles ? directTransforms.filter(option => option.name === "core/cover") : directTransforms), ...containerTransformOptions(codec, target)].filter(
        (option) =>
          (option.name === definition.name || removable) && ((!comments && definition.name !== "core/shortcode") || view.editable) && can(transform(option.name)),
      )
    : [];
  const group = codec.definitions.get("core/group");
  const wrapInGroup = wrapBlocks(codec, "core/group");
  const canWrapInGroup = group && definition?.name !== group.name &&
    !transforms.some(option => option.name === group.name) && can(wrapInGroup);
  const toGrid = transformColumnsToGrid(codec);
  const gridVariation = columnsGridVariation(codec, target);
  const grid = gridVariation && can(toGrid) ? gridVariation : undefined;
  const heading = definition?.name === "core/heading";
  const headingLevels = heading && removable ? (definition.variations ?? []).filter((item) =>
    /^h[1-6]$/.test(item.name) && item.attributes.level !== target.node.attrs.level) : [];
  const styles = definition && (heading || layoutStyles) ? toolbarBlockStyles(store, definition, target.node, run) : null;
  const sectionShuffle = section?.pos === target.pos && !editedSectionId(props.state) ? styles?.shuffle : null;
  const variationAttribute = definition?.name === "core/social-link" ? "service" : definition?.name === "core/post-navigation-link" ? "type" : "displayMode";
  const switcherGroups: readonly MenuGroup[] = [
    {
      label: transforms.length > 0 || headingLevels.length > 0 || grid || videoChange || toGifVideo ? __("BlockToolbar.TransformTo") : undefined,
      items: [
        ...(videoVariation && videoChange ? [{
          id: `variation:${videoVariation.name}`, label: videoVariation.title, icon: videoVariation.icon ?? "video",
          iconPosition: "leading" as const,
          onSelect: () => run((state, dispatch, editor) => videoChange(state,
            dispatch ? tr => dispatch(closeHistory(tr)) : undefined, editor)),
        }] : []),
        ...headingLevels.map((item) => {
          const change = setBlockAttr("level", item.attributes.level);
          return {
            id: `variation:${item.name}`, label: item.title, icon: item.icon ?? definition?.icon,
            iconPosition: "leading" as const,
            disabled: !view.editable || !can(change),
            onSelect: () => run((state, dispatch, editor) => change(state,
              dispatch ? (tr) => dispatch(closeHistory(tr)) : undefined, editor)),
          };
        }),
        ...(definition?.name === "core/group"
          ? groupChoices().filter(item => item.value === "group" || item.value !== groupMode(target.node.attrs.layout)).map((item) => ({
              id: `layout:${item.value}`,
              label: item.label,
              radio: true,
              checked: groupMode(target.node.attrs.layout) === item.value,
              icon: item.icon,
              iconPosition: "leading" as const,
              disabled: !can(
                setBlockAttr("layout", groupLayout(target.node.attrs.layout, item.value)),
              ),
              onSelect: () =>
                run(setBlockAttr("layout", groupLayout(target.node.attrs.layout, item.value))),
            }))
          : []),
        ...(["core/post-time-to-read", "core/post-navigation-link", "core/social-link"].includes(definition?.name ?? "") ? (definition?.variations ?? []).map(item => ({
          id: `variation:${item.name}`, label: item.title, icon: item.icon ?? definition?.icon,
          iconPosition: "leading" as const, radio: true,
          checked: target.node.attrs[variationAttribute] === item.attributes[variationAttribute],
          disabled: !view.editable || !!bindingsOf(target.node)[variationAttribute] || !can(setBlockAttr(variationAttribute, item.attributes[variationAttribute])),
          onSelect: () => {
            if (!view.editable || bindingsOf(target.node)[variationAttribute]) return;
            run((state, dispatch) => setBlockAttr(variationAttribute, item.attributes[variationAttribute])(state,
              dispatch ? tr => dispatch(closeHistory(tr)) : undefined));
            view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
          },
        })) : []),
        ...transforms
          .filter((option) => option.name !== definition?.name ||
            !["core/heading", "core/group", "core/post-time-to-read", "core/post-navigation-link", "core/query-title", "core/social-link"].includes(definition.name))
          .map((option) => ({
            id: option.name,
            label: option.title,
            icon: option.icon,
            iconPosition: "leading" as const,
            radio: true,
            checked: option.name === definition?.name,
            onSelect: () =>
              run(
                transform(option.name),
                definition?.name === "core/shortcode" ? undefined : sprintf(__("BlockTools.TransformedTo"), option.title),
              ),
          })),
        ...(toGifVideo ? [{
          id: "core/video", label: __("Video.Video"), icon: "video", iconPosition: "leading" as const,
          onSelect: () => run(toGifVideo, sprintf(__("BlockTools.TransformedTo"), __("Video.Video"))),
        }] : []),
        ...(grid ? [{
          id: grid.name,
          label: grid.title,
          icon: grid.icon ?? "grid",
          iconPosition: "leading" as const,
          onSelect: () => run(toGrid, sprintf(__("BlockTools.TransformedTo"), grid.title)),
        }] : []),
      ],
    },
    {
      label: canWrapInGroup ? __("BlockPanel.WrapIn") : undefined,
      items: canWrapInGroup ? [{
        id: "wrap:core/group",
        label: group.title,
        onSelect: () =>
          run(wrapInGroup, sprintf(__("BlockTools.WrappedIn"), group.title)),
      }] : [],
    },
    ...(styles?.items.length ? [{
      label: __("BlockStyles.Styles"),
      items: styles.items,
    }] : []),
  ];
  const switchable =
    headingLevels.length > 0 || !!styles?.items.length || !!grid || !!videoChange || !!toGifVideo ||
    ["core/post-time-to-read", "core/post-navigation-link", "core/social-link"].includes(definition?.name ?? "") || transforms.some((option) => option.name !== definition?.name) || canWrapInGroup;

  // 文字对齐与区块宽度独立；代码仅开放定义声明的宽幅。
  const separateTextAlign = ["core/post-title", "core/post-excerpt", "core/post-author", "core/post-author-name", "core/comments-title", "core/comment-author-name", "core/comment-date", "core/comment-content", "core/comment-edit-link", "core/comment-reply-link", "core/post-navigation-link", "core/query-title", "core/site-title", "core/site-tagline", "core/verse", "core/term-name", "core/term-description", "core/post-author-biography", "core/post-time-to-read", "core/post-comments-form", ...POST_COMMENTS].includes(definition?.name ?? "");
  const media =
    quote ||
    separateTextAlign ||
    ["core/search", "core/video", "core/audio", "core/playlist", "core/embed", "core/separator"].includes(definition?.name ?? "");
  const alignAttr = button ? "textAlign" : "align";
  const align: AttributeSchema | undefined = definition?.attributes[alignAttr];
  const textAlign =
    button || definition?.name === "core/paragraph" || definition?.name === "core/heading";
  const aligns = textAlign ? TEXT_ALIGNS : ALIGNS;
  const buttonLabels: Record<string, string> = button
    ? {
        left: __("ButtonAlign.Left"),
        center: __("ButtonAlign.Center"),
        right: __("ButtonAlign.Right"),
      }
    : {};
  const values = (
    quote
      ? ["none", ...(definition?.supports?.align ?? []).filter((value) => value !== "center")]
      : (align?.values ?? definition?.supports?.align ?? [])
  ).filter((value) => value in aligns && (definition?.name !== "core/post-template" || value === "none" || postTemplateAllowsWidth(view.state, target.pos, codec)));
  const defaultAlign = textAlign ? "left" : "none";
  const nativeAudioAlign = definition?.name === "core/audio" || definition?.name === "core/playlist";
  const implicitAlign = !align?.values && !!definition?.supports?.align?.length;
  if ((nativeAudioAlign || implicitAlign) && !values.includes("none")) values.unshift("none");
  const current =
    String(target.node.attrs[alignAttr] ?? align?.default ?? defaultAlign) || defaultAlign;
  const alignItem = (value: string) => ({
    id: `align:${value}`,
    label:
      buttonLabels[value] ??
      (media && value === "full" ? __("ButtonGroupLayout.FullWidth") : aligns[value]!.label),
    info:
      media && (value === "none" || value === "wide") ? canvasWidthHint(store, value) : undefined,
    icon: aligns[value]!.icon,
    iconPosition: "leading" as const,
    radio: true,
    checked: textAlign ? target.node.attrs[alignAttr] === value : current === value,
    disabled: !can(setBlockAttr(alignAttr, value === "none" ? null : value)),
    onSelect: () =>
      run(
        setBlockAttr(
          alignAttr,
          ((nativeAudioAlign || implicitAlign) && value === "none") || (((textAlign && !button) || quote) &&
            (value === "none" || target.node.attrs[alignAttr] === value))
            ? null
            : value,
        ),
        aligns[value]!.label,
      ),
  });
  const alignGroups: readonly MenuGroup[] = media
    ? [
        {
          items: ["none", "wide", "full"].filter((value) => values.includes(value)).map(alignItem),
        },
        {
          items: ["left", "center", "right"]
            .filter((value) => values.includes(value))
            .map(alignItem),
        },
      ]
    : [
        { items: values.filter((value) => PLACEMENTS.includes(value)).map(alignItem) },
        { items: values.filter((value) => WIDTHS.includes(value)).map(alignItem) },
      ];
  const hasAlign = alignGroups.some((group) => group.items.length > 0);
  const hasTextWidth =
    !button &&
    !!definition?.attributes.blockWidth &&
    (target.parent.type.name === "doc" ||
      (definitionOf(codec, target.parent.type)?.supports?.layout === true &&
        target.parent.attrs.layout?.type === "constrained"));
  const legacyWidth = String(target.node.attrs.className ?? "")
    .split(/\s+/)
    .find((name) => name === "alignwide" || name === "alignfull")
    ?.slice(5);
  const textWidth = target.node.attrs.blockWidth ?? legacyWidth ?? "none";
  const widths = canvasWidthOptions(store).filter(
    (item) =>
      item.value === "none" || definition?.attributes.blockWidth?.values?.includes(item.value),
  );
  // 清除旧宽度类，避免清空属性后旧 className 又把宽度带回来；绑定类名不得覆写。
  const widthCommand =
    (value: string): Command =>
    (state, dispatch, view) => {
      const selected = blockTarget(state);
      if (!selected) return false;
      if (Object.hasOwn(bindingsOf(selected.node), "blockWidth")) return false;
      const className = String(selected.node.attrs.className ?? "");
      const classes = className.split(/\s+/).filter(Boolean);
      const clean = classes.filter((name) => name !== "alignwide" && name !== "alignfull");
      const hasLegacy = clean.length !== classes.length;
      if (hasLegacy && Object.hasOwn(bindingsOf(selected.node), "className")) return false;
      return setBlockAttrs({
        blockWidth: value === "none" || value === textWidth ? null : value,
        ...(hasLegacy ? { className: clean.join(" ") || null } : {}),
      })(state, dispatch, view);
    };

  return (
    <>
      <ToolbarGroup class={`npe-wbt__group--block${hasBindings(target.node) ? " is-bound" : ""}`}>
        {defaultEditing && switchable && !props.hidden ? (
          <ToolbarMenu
            label={sprintf(__("BlockTools.ChangeBlockTypeOrStyle"), title)}
            icon={icon}
            class="npe-wbt__switcher"
            groups={switcherGroups}
            onClose={focus}
          />
        ) : (
          <ToolbarButton
            label={title}
            icon={icon}
            class="npe-wbt__switcher-static"
            disabled
            accessibleWhenDisabled
          />
        )}
        {defaultEditing && props.hidden ? (
          <ToolbarButton
            label={__("ListView.Hide")}
            icon="unseen"
            onClick={(event) => {
              event.currentTarget.focus();
              props.onVisibility?.();
            }}
            aria-haspopup="dialog"
          />
        ) : (
          props.movers
        )}
      </ToolbarGroup>
      {!props.hidden && (
        <>
          {sectionShuffle && <ToolbarGroup>
            <ToolbarButton label={__("Zoom.ShuffleStyles")} icon="color" onClick={() => run(sectionShuffle)} />
          </ToolbarGroup>}
          <ToolbarGroup class="npe-wbt__group--controls">
            {defaultEditing && <ButtonGroupLayout store={store} target={target} run={run} />}
            {view.editable && canReplaceQueryDesign(props.state, target.pos) && (
              <QueryDesignTools key={String(target.node.attrs.id)} store={store} node={target.node} />
            )}
            {defaultEditing && definition?.name === "core/query-total" && (
              <ToolbarMenu
                label={__("QueryTotal.Display")}
                icon="list-view"
                groups={[{ items: [
                  { value: "total-results", label: __("QueryTotal.Total") },
                  { value: "range-display", label: __("QueryTotal.Range") },
                ].map(({ value, label }) => ({
                  id: `query-total:${value}`,
                  label,
                  radio: true,
                  checked: (target.node.attrs.displayType ?? "total-results") === value,
                  disabled: !can(setBlockAttr("displayType", value)),
                  onSelect: () => {
                    if ((target.node.attrs.displayType ?? "total-results") === value) return;
                    run((state, dispatch) => setBlockAttr("displayType", value)(state,
                      dispatch ? (tr) => dispatch(closeHistory(tr)) : undefined));
                    view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
                  },
                })) }]}
                onClose={focus}
              />
            )}
            {defaultEditing && definition?.name === "core/post-title" && <ToolbarMenu label={__("PostLeafSettings.Level")} icon="heading"
              groups={[{ items: postTitleLevels(target.node).map(level => ({ id: `post-level:${level}`,
                label: level ? `H${level}` : __("PostLeafSettings.Paragraph"), radio: true, checked: target.node.attrs.level === level,
                disabled: !can(setBlockAttr("level", level)), onSelect: () => run(setBlockAttr("level", level)),
              })) }]} onClose={focus} />}

            {defaultEditing && hasTextWidth && (
              <ToolbarMenu
                label={__("Announce.Alignment")}
                icon={widths.find((item) => item.value === textWidth)?.icon ?? "align-none"}
                disabled={!can(widthCommand("none"))}
                groups={[
                  {
                    items: widths.map((item) => ({
                      id: `width:${item.value}`,
                      label: item.label,
                      info: item.info,
                      icon: item.icon,
                      iconPosition: "leading",
                      radio: true,
                      checked: textWidth === item.value,
                      disabled: !can(widthCommand(item.value)),
                      onSelect: () => run(widthCommand(item.value), item.label),
                    })),
                  },
                ]}
                onClose={focus}
              />
            )}
            {defaultEditing && hasAlign && (
              <ToolbarMenu
                label={
                  textAlign
                    ? __("BlockTools.AlignText")
                    : media
                      ? __("Announce.Alignment")
                      : __("BlockTools.ChangeAlignment")
                }
                icon={aligns[current]?.icon ?? aligns[defaultAlign]!.icon}
                groups={alignGroups}
                onClose={focus}
              />
            )}
            {defaultEditing && (quote || separateTextAlign) && definition?.attributes.textAlign?.type === "enum" && (
              <ToolbarMenu
                label={__("BlockTools.AlignText")}
                icon={TEXT_ALIGNS[String(target.node.attrs.textAlign)]?.icon ?? "align-left"}
                disabled={!can(setBlockAttr("textAlign", null))}
                groups={[
                  {
                    items: (definition.attributes.textAlign.values ?? [])
                      .filter((value) => value in TEXT_ALIGNS)
                      .map((value) => ({
                        id: `textAlign:${value}`,
                        label: TEXT_ALIGNS[value]!.label,
                        icon: TEXT_ALIGNS[value]!.icon,
                        iconPosition: "leading" as const,
                        radio: true,
                        checked: target.node.attrs.textAlign === value,
                        onSelect: () =>
                          run(
                            setBlockAttr(
                              "textAlign",
                              target.node.attrs.textAlign === value ? null : value,
                            ),
                          ),
                      })),
                  },
                ]}
                onClose={focus}
              />
            )}
            {["core/query-title", "core/term-name", "core/term-count"].includes(definition?.name ?? "") && <TermTools store={store} node={target.node} />}
            {definition?.name === "core/icon" && <IconToolbar store={store} node={target.node} />}
            {defaultEditing && definition?.name === "core/social-links" && <SocialLinksTools store={store} node={target.node} />}
            {defaultEditing && definition?.name === "core/rss" && <RssTools store={store} node={target.node} />}
            {defaultEditing && (definition?.name === "core/latest-posts" ? <LatestPostsTools store={store} node={target.node} /> : definition && definition.name !== "core/social-links" && (
              <LayoutToolbar
                definition={definition}
                node={target.node}
                onChange={(value) => run(setBlockAttr("layout", value))}
                onClose={focus}
              />
            ))}
            <div class="npe-wbt__slot" ref={setLinkHost}>
              {definition && (
                <BlockSegment
                  contentOnly={!defaultEditing}
                  store={store}
                  target={target}
                  definition={definition}
                  run={run}
                  can={can}
                  announce={announce}
                  openLink={setLinkEdit}
                />
              )}
            </div>
            {linkEdit && (
              <WpLinkPopover
                key={`${targetId}:${urlBinding}`}
                store={store}
                anchor={buttonAnchor ?? linkHost}
                label={linkEdit.label}
                value={linkEdit.value}
                newTab={linkEdit.newTab}
                newTabDisabled={linkEdit.newTabDisabled}
                nofollow={linkEdit.nofollow}
                nofollowDisabled={linkEdit.nofollowDisabled}
                advancedOptions={linkEdit.advancedOptions}
                onApply={linkEdit.onApply}
                onRemove={linkEdit.onRemove}
                announce={announce}
                onClose={() => {
                  setLinkEdit(null);
                  props.onLinkClose?.();
                }}
              />
            )}
          </ToolbarGroup>
          {(target.node.inlineContent ||
            ["np_details_summary", "np_tab_label"].includes(props.state.selection.$from.parent.type.name) ||
            (navigationItem && props.state.selection.$from.parent.inlineContent)) &&
            definition?.name !== "core/query-pagination-previous" &&
            definition?.name !== "core/query-pagination-next" &&
            !(
              definition?.name === "core/image" &&
              (target.node.attrs.isDecorative === true ||
                props.state.selection.$from.parent !== target.node)
            ) &&
            !(
              definition?.name === "core/video" && !props.state.selection.$from.parent.inlineContent
            ) &&
            (!definition || !boundContent(target.node, definition)) && (
              <BlockFormats
                store={store}
                state={props.state}
                withoutInteractiveFormatting={["np_details_summary", "np_tab_label", "core_accordion_heading"].includes(props.state.selection.$from.parent.type.name)}
                hideLink={button || navigationItem || definition?.name === "core/read-more"}
                linkRequested={!button && !navigationItem && props.linkRequested}
                onLinkClose={props.onLinkClose}
                announce={announce}
              />
            )}
        </>
      )}
      <span data-npe-note-indicator />
      <ToolbarGroup>
        <ToolbarMenu
          contextRequest={props.contextRequest}
          onContextClose={props.onContextClose}
          label={__("MoreMenu.Options")}
          icon="more-vertical"
          placement="bottom-end"
          groups={() => props.optionGroups(title)}
          onClose={focus}
        />
      </ToolbarGroup>
    </>
  );
}

/**
 * 拖动把手（同 WP：拖动从工具栏的把手开始，区块左边不再挂抓手）。
 * 自己起一次 HTML5 拖拽：把 ProseMirror 的 dragging 设成当前这一段、move 为真，落在画布里就是「移动」。
 */
function DragHandle({
  store,
  announce,
}: {
  readonly store: EditorStore;
  readonly announce: (text: string) => void;
}) {
  const { view } = store.canvas;
  const chip = useRef<HTMLElement | null>(null);

  const clear = () => {
    view.dragging = null;
    markDragging(view, null);
    chip.current?.remove();
    chip.current = null;
  };
  useLayoutEffect(
    () => () => {
      // 锁状态变化会卸载把手，正在进行的拖动也要一起清理。
      if (chip.current) clear();
    },
    [view],
  );

  return (
    <button
      type="button"
      class="npe-wbt__btn npe-wbt__drag"
      aria-label={__("BlockTools.Drag")}
      title={__("BlockTools.Drag")}
      draggable
      tabIndex={-1}
      data-npe-tb-item="1"
      onMouseDown={(event) => event.currentTarget.focus({ preventScroll: true })}
      onDragStart={(event) => {
        const span = blockSpan(view.state);
        if (
          !span ||
          !event.dataTransfer ||
          !canChangeBlocks(view.state, span.from, span.to, "move")
        ) {
          event.preventDefault();
          return;
        }
        // ProseMirror 通过删除当前选区完成移动，光标或文字选区都须先扩成整块。
        view.dispatch(
          view.state.tr.setSelection(
            SiblingSelection.fromJSON(view.state.doc, { anchor: span.from, head: span.to }),
          ),
        );
        view.dragging = { slice: view.state.doc.slice(span.from, span.to), move: true };
        event.dataTransfer.effectAllowed = "move";
        event.dataTransfer.setData("text/plain", "");
        // 跟着光标的小卡片（同 WP 的 draggable chip）
        const node = document.createElement("div");
        node.className = "npe-wbt__chip";
        node.textContent =
          span.count > 1
            ? sprintf(__("BlockToolbar.Blocks"), span.count)
            : __("InserterLibrary.Blocks");
        document.body.appendChild(node);
        chip.current = node;
        event.dataTransfer.setDragImage(node, 0, 0);
        markDragging(view, { from: span.from, to: span.to });
        announce(__("BlockTools.StartDragging"));
      }}
      onDragEnd={clear}
    >
      <WpIcon name="drag-handle" size={24} />
    </button>
  );
}
