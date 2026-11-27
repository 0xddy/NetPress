import { shortcodeMedia, shortcodePlugin } from "./shortcode";
import { fileMediaScopes, filePlugin } from "./file";
import { finiteBlocked, finitePlugin } from "./finite";
import { postLinkPlugin } from "../toolbar/PostLinkAutocomplete";
import { syncNativeTextSelection } from "./native-selection";
/**
 * 画布：在一个元素里起 ProseMirror 视图。第 1 周只有内核——schema、序列化、历史、键盘、输入规则、拖放、块级抓手；
 * 插入器 / 列表视图 / 工具栏 / 检查器第 5、6 周加。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { SiteIdentityStore } from "../site-identity";
import type { BlockTree } from "@netpress/editor-sdk";
import {
  baseKeymap,
  chainCommands,
  exitCode,
  joinBackward,
  selectNodeBackward,
  toggleMark,
} from "prosemirror-commands";
import { dropCursor } from "prosemirror-dropcursor";
import { gapCursor } from "prosemirror-gapcursor";
import { closeHistory, history, redo, undo } from "prosemirror-history";
import { dispatchLinkedHistory } from "./linked-history";
import { type InputRule, inputRules } from "prosemirror-inputrules";
import { keydownHandler, keymap } from "prosemirror-keymap";
import type { Schema } from "prosemirror-model";
import { liftListItem, sinkListItem, splitListItem, wrapInList } from "prosemirror-schema-list";
import {
  EditorState,
  Plugin,
  TextSelection,
  type Command,
  type Transaction,
} from "prosemirror-state";
import { EditorView } from "prosemirror-view";
import { CellSelection, cellAround, nextCell, tableEditing } from "prosemirror-tables";
import { isInitialMathProjection } from "./math-projection";
import { nullMediaService, type MediaService } from "../media/service";
import { nullPatternService, type PatternService } from "../patterns/service";
import { indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema, canvasKind, nodeName } from "../schema/schema";
import { emptyGroupAppenderPlugin } from "./group-appender";
import { socialLinksAppenderPlugin } from "./views/social-links";
import { socialColorsPlugin } from "./social-colors";
import { newId } from "../serialize/ids";
import { createCodec, docToTree, treeToDoc, type Codec } from "../serialize/json";
import {
  blockRange,
  duplicateBlocks,
  extendBlockSelection,
  insertAdjacentBlock,
  removeBlocks,
  wrapBlocks,
} from "./blocks";
import { splitHeadingToParagraph, toggleTopLevelBlockSelection } from "./commands";
import { joinListItemTextBackward } from "./lists";
import { clearFormats, removeLink } from "./marks";
import { blockMarksPlugin, decorationsPlugin } from "./decorations";
import { blockHtmlPlugin } from "./inline-html";
import { createUploadTracker } from "./uploads";
import { imageCaptionPlugin, leaveHiddenImageCaption } from "./image-caption";
import { imageDimensionHistoryPlugin, prepareImageDimensionHistory } from "./image-dimensions";
import { quoteCitationPlugin } from "./quote-citation";
import { tableCaptionPlugin } from "./table-caption";
import { preformattedPlugin } from "./preformatted";
import { readMorePlugin } from "./read-more";
import { footnotesPlugin, syncFootnotes } from "./footnotes";
import { visibilityPlugin } from "./visibility";
import { layoutPlugin, setCanvasResponsivePalette, syncGridLayout } from "./layout";
import { queryPreviewPlugin } from "./query";
import { createQueryCompatibilityPlugin, identifyWordPressQueries, queryCompatibilityKey } from "./query-navigation";
import { filesPlugin } from "./files";
import { dragCopies } from "./inserter-drag";
import { toolbarDropPlugin } from "./toolbar-drop";
import { animateMove, captureMove, moveBlocksAnimated } from "./move";
import { blockLocksPlugin } from "./locks";
import { allowedBlocksPlugin } from "./allowed-blocks";
import { ancestorPlugin } from "./ancestors";
import { bindingsPlugin } from "./bindings";
import { setTextblockType, textblockRule, wrappingRule } from "./conversions";
import {
  enterNavigationMode,
  exitNavigationMode,
  navigationPlugin,
  removeSelectedBlock,
  selectFirstChildBlock,
  selectParentBlock,
  selectSiblingBlock,
} from "./navigation";
import { tableKeymap } from "./table";
import { insertedBlockFocusPlugin } from "./inserted-block-focus";
import { createNodeViews, type NodeViewMap, type PluginSupport } from "./views";
import { unknownBlockActionsPlugin } from "./views/unknown-block";
import { navigationMenus, isNavigationMenuOnly } from "../navigation-menus";
import {
  BEFORE_BODY_HISTORY,
  FieldEdit,
  isFieldEditOnly,
  writeFieldEdits,
} from "../bindings/field-edits";
import { QueryFieldDrafts } from "../bindings/query-field-drafts";
import { createPastePlugin } from "../paste";
import type { PostTextEditor } from "../post-text";
import type { PostDiscussionEditor } from "../post-discussion";
import type { RelatedDiscussions } from "../related-discussions";
import { buildCatalog, pushRecent, searchCatalog } from "../inserter/catalog";
import { canvasPreferences, canvasPreferencesPlugin } from "./preferences";
import { editingModePlugin, isTemplatePartContentOnly } from "./editing-mode";
import { slashPlugin, type SlashOptions } from "../inserter/slash";
import { fitTextPlugin } from "./fit-text";
import { canvasPalette, duotonePaletteChanged, setCanvasPalette } from "./views/image-duotone";
import { setButtonWidths } from "./views/button";
import { setShadowPalette } from "../schema/shadow";
import type { FeaturedImageState } from "./featured-media";

/** 起画布的参数。 */
export interface CanvasOptions {
  readonly readOnly?: boolean;
  readonly projectViews?: (views: NodeViewMap) => NodeViewMap;
  /** 独立实体编辑器不把普通样板标记隐式当作内容区段；显式模板锁仍生效。 */
  readonly isIsolatedEditor?: boolean;
  readonly partContentOnly?: boolean;
  readonly inlinePatternSections?: boolean | undefined;
  /** 区域画布按自身的预览宽度展示导航折叠。 */
  readonly regionNavigation?: boolean | undefined;
  readonly postText?: PostTextEditor | undefined;
  readonly relatedDiscussions?: RelatedDiscussions | undefined;
  readonly discussion?: PostDiscussionEditor | undefined;
  readonly queryDiscussion?: PostDiscussionEditor | undefined;
  /** 独立实体宿主可限定根区块，不改变普通文章的内容模型。 */
  readonly topLevelBlocks?: readonly string[];
  readonly siteIdentity?: SiteIdentityStore | undefined;
  readonly bindingForm?: HTMLFormElement | null | undefined;
  readonly editQueryFields?: boolean;
  readonly queryFieldDrafts?: QueryFieldDrafts | undefined;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId?: ((id: number | null) => void) | undefined;
  readonly featuredImage?: (() => FeaturedImageState) | undefined;
  readonly setFeaturedImage?: ((next: FeaturedImageState) => void) | undefined;
  /** 区块定义（第 2 周起来自 GET /blocks）。 */
  readonly definitions: readonly BlockDefinition[];
  /** 初始内容。 */
  readonly tree?: BlockTree | null;
  /** 文档变了（每个事务之后）。 */
  readonly onChange?: (tree: BlockTree) => void;
  /** 事务派发后（量延迟用）。 */
  readonly onTransaction?: (transaction: Transaction) => void;
  /** 媒体服务（节点视图、拖入 / 粘贴上传）；没有就是空服务。 */
  readonly media?: MediaService | undefined;
  /** 读屏播报（上传结果等）。 */
  readonly announce?: ((text: string) => void) | undefined;
  /** 插件区块的依赖（服务端预览、编辑模块、宿主信息）；没有宿主时不给。 */
  readonly plugins?: PluginSupport | undefined;
  /** 样板服务（插入器的「样板」页签、同步样板、创建样板）；没有就是空服务。 */
  readonly patterns?: PatternService | undefined;
  /** 实例投影只接受原件开放的属性，正文事务保存在外层引用。 */
  readonly patternInstance?: {
    readonly fields: ReadonlySet<string>;
    accepts(before: BlockTree, after: BlockTree): boolean;
  } | undefined;
}

/** 同一正文的附加视图，不另建文档与撤销栈。 */
export interface CanvasMirror {
  /** 同一正文的另一处视图；事务仍由原画布提交，保存与历史没有副本。 */
  readonly view: EditorView;
  readonly events: EventTarget;
  destroy(): void;
}

/** 画布句柄。 */
export interface Canvas {
  readonly postText?: PostTextEditor | undefined;
  readonly discussion?: PostDiscussionEditor | undefined;
  readonly relatedDiscussions?: RelatedDiscussions | undefined;
  readonly queryFieldDrafts?: QueryFieldDrafts | undefined;
  readonly bindingForm?: HTMLFormElement | null | undefined;
  readonly siteIdentity?: SiteIdentityStore | undefined;
  readonly featuredMediaId?: (() => number | null) | undefined;
  readonly setFeaturedMediaId?: ((id: number | null) => void) | undefined;
  readonly featuredImage?: (() => FeaturedImageState) | undefined;
  readonly setFeaturedImage?: ((next: FeaturedImageState) => void) | undefined;
  readonly view: EditorView;
  readonly schema: Schema;
  readonly codec: Codec;
  /** 斜杠菜单的参数（菜单组件按它取候选与插入）。 */
  readonly slash: SlashOptions;
  /** 媒体服务。 */
  readonly media: MediaService;
  /** 画布事件总线（工具栏 ↔ 节点视图，见 views/types.ts）。 */
  readonly events: EventTarget;
  /** 插件区块的依赖；没有宿主时 null。 */
  readonly plugins: PluginSupport | null;
  /** 样板服务；没有宿主时是空服务。 */
  readonly patterns: PatternService;
  /** 当前文档的区块树。 */
  getTree(): BlockTree;
  /** 换一棵树（撤销历史清空）。 */
  setTree(tree: BlockTree | null): void;
  /** 用可撤销的独立历史事务替换整棵文档树（代码模式应用源码时保留编辑历史）。 */
  replaceTree(tree: BlockTree | null): void;
  /** 当前画布（含未删除区块的在途上传）是否仍有未完成的媒体上传。 */
  hasPendingUploads(): boolean;
  /** 订阅在途上传状态变化。 */
  subscribeUploads(listener: () => void): () => void;
  /** 在模板正文槽内显示同一份文档，调用方负责核对实体归属与递归边界。 */
  createMirror(element: HTMLElement): CanvasMirror;
  destroy(): void;
}

/** 新插入的区块没有 id：每个事务后给缺 id 的节点补上（复制粘贴出来的重复 id 也换掉）。 */
function identifyBlocks(state: EditorState): Transaction | null {
  const seen = new Set<string>();
  let tr: Transaction | null = null;
  state.doc.descendants((node, pos) => {
    if (!node.isBlock || !("id" in node.attrs)) return true;
    const id = node.attrs.id as string | null;
    if (id && !seen.has(id)) {
      seen.add(id);
      return true;
    }
    const fresh = newId();
    seen.add(fresh);
    tr ??= state.tr;
    tr.setNodeMarkup(pos, undefined, { ...node.attrs, id: fresh });
    return true;
  });
  tr ??= state.tr;
  identifyWordPressQueries(tr);
  return tr.docChanged ? tr : null;
}

export function idsPlugin(): Plugin {
  return new Plugin({
    appendTransaction: (transactions, _old, state) =>
      transactions.some((tr) => tr.docChanged) ? identifyBlocks(state) : null,
  });
}

/** 打开旧正文时先补齐 ID，使第一次编辑和锁定检查也有稳定的区块身份。 */
function identifyInitialState(state: EditorState, codec: Codec, editable = true): EditorState {
  const tr = identifyBlocks(state);
  const identified = tr ? EditorState.create({ doc: tr.doc, plugins: state.plugins }) : state;
  const grid = editable ? syncGridLayout(codec, identified) : null;
  const laidOut = grid ? EditorState.create({ doc: grid.doc, plugins: state.plugins }) : identified;
  const footnotes = syncFootnotes(laidOut);
  const initial = footnotes
    ? EditorState.create({ doc: footnotes.doc, plugins: state.plugins })
    : laidOut;
  const selection = leaveHiddenImageCaption(initial);
  return selection ? initial.apply(selection) : initial;
}

/**
 * 顶层多选的块数变了、或往画布里拖放落位时说一句（第 10 周）。
 * 放在插件数组最后：文件拖入由 filesPlugin 先接住（它自己播「正在上传…」），这里不会重复播。
 */
function announcePlugin(announce: (text: string) => void): Plugin {
  let count = 0;
  return new Plugin({
    props: {
      handleDrop(_view, _event, _slice, moved) {
        announce(moved ? __("Create.Moved") : __("Create.Dropped"));
        return false;
      },
    },
    view() {
      return {
        update(view, previous) {
          if (view.state.selection === previous.selection) return;
          const next = blockRange(view.state)?.count ?? 0;
          if (next === count) return;
          count = next;
          if (next > 1) announce(sprintf(__("Create.BlocksSelected"), next));
        },
      };
    },
  });
}

function buildKeymap(schema: Schema, announce: (text: string) => void, codec: Codec) {
  const paragraph = schema.nodes[nodeName("core/paragraph")]!;
  const heading = schema.nodes[nodeName("core/heading")];
  const listItem = schema.nodes[nodeName("core/list-item")];
  // 命令成了就说一句（键盘走的这条路上没有按钮可看）
  const said =
    (command: Command, text: () => string): Command =>
    (state, dispatch, view) => {
      if (!command(state, dispatch, view)) return false;
      if (dispatch && (!view || view.state !== state)) announce(text());
      return true;
    };
  const bindings: Record<
    string,
    (state: EditorState, dispatch?: (tr: Transaction) => void, view?: EditorView) => boolean
  > = {
    "Mod-z": said(undo, () => __("Header.Undone")),
    "Shift-Mod-z": said(redo, () => __("Header.Redone")),
    "Mod-y": said(redo, () => __("Header.Redone")),
    "Mod-b": toggleMark(schema.marks.strong!),
    "Mod-i": toggleMark(schema.marks.em!),
    "Mod-u": toggleMark(schema.marks.underline!),
    "Mod-e": toggleMark(schema.marks.code!),
    "Shift-Alt-x": toggleMark(schema.marks.code!),
    "Mod-\\": clearFormats,
    "Mod-g": (state, dispatch, view) => {
      const range = blockRange(state);
      if (!view?.editable || !view.hasFocus() || view.composing || !range || range.count < 2) return false;
      for (let pos = range.from; pos < range.to;) {
        if (finiteBlocked(state, pos, true)) return false;
        pos += state.doc.nodeAt(pos)!.nodeSize;
      }
      return wrapBlocks(codec, "core/group")(state, dispatch ? tr => dispatch(closeHistory(tr)) : undefined, view);
    },
    "Shift-Mod-Space": (state, dispatch, view) => {
      const selection = state.selection;
      if (!view?.editable || !view.hasFocus() || view.composing || !(selection instanceof TextSelection) ||
        !selection.$from.sameParent(selection.$to) || !selection.$from.parent.inlineContent ||
        selection.$from.parent.type.spec.code || finiteBlocked(state, selection.$from.before())) return false;
      dispatch?.(closeHistory(state.tr).insertText("\u00a0").scrollIntoView());
      return true;
    },
    "Shift-Mod-0": setTextblockType(paragraph),
    "Shift-Alt-0": setTextblockType(paragraph),
    "Shift-Alt-7": setTextblockType(paragraph),
    Backspace: chainCommands(removeSelectedBlock, joinBackward, selectNodeBackward),
  };
  // Esc：进导航模式（整块选中）；再按一次回到编辑（同 WordPress）
  bindings.Escape = chainCommands(enterNavigationMode, toggleTopLevelBlockSelection());
  bindings.Enter = chainCommands(
    exitNavigationMode,
    exitCaption(schema),
    splitHeadingToParagraph(schema),
  );
  // 导航模式里的方向键：同级前后、父级、第一个子区块；删掉整块
  bindings.ArrowUp = selectSiblingBlock(-1);
  bindings.ArrowDown = selectSiblingBlock(1);
  bindings.ArrowLeft = selectParentBlock;
  bindings.ArrowRight = selectFirstChildBlock;
  bindings.Delete = removeSelectedBlock;
  // 区块级（同 WP 的「区块快捷键」一节）：移动、副本、前后插入、删除、整块多选
  bindings["Ctrl-Alt-ArrowUp"] = said(moveBlocksAnimated(-1), () => __("Create.MovedUp"));
  bindings["Ctrl-Alt-ArrowDown"] = said(moveBlocksAnimated(1), () => __("Create.MovedDown"));
  bindings["Shift-Ctrl-Alt-t"] = said(moveBlocksAnimated(-1), () => __("Create.MovedUp"));
  bindings["Shift-Ctrl-Alt-y"] = said(moveBlocksAnimated(1), () => __("Create.MovedDown"));
  bindings["Shift-Mod-d"] = said(duplicateBlocks, () => __("Create.Duplicated"));
  const announceInsertion = (title: string) => announce(sprintf(__("InserterLibrary.Inserted"), title));
  bindings["Ctrl-Alt-t"] = insertAdjacentBlock(codec, "before", announceInsertion);
  bindings["Ctrl-Alt-y"] = insertAdjacentBlock(codec, "after", announceInsertion);
  bindings["Shift-Alt-z"] = said(removeBlocks, () => __("Create.BlockDeleted"));
  bindings["Shift-ArrowUp"] = extendBlockSelection(-1);
  bindings["Shift-ArrowDown"] = extendBlockSelection(1);
  // 文字格式（同 WP）：删除线、去掉链接
  if (schema.marks.strike) {
    bindings["Shift-Mod-x"] = toggleMark(schema.marks.strike);
    bindings["Shift-Alt-d"] = toggleMark(schema.marks.strike);
  }
  bindings["Shift-Mod-k"] = removeLink;
  if (listItem) {
    bindings.Backspace = chainCommands(
      removeSelectedBlock,
      joinListItemTextBackward(listItem),
      joinBackward,
      selectNodeBackward,
    );
    bindings.Enter = chainCommands(
      exitNavigationMode,
      exitCaption(schema),
      splitListItem(listItem),
      splitHeadingToParagraph(schema),
    );
    bindings.Tab = sinkListItem(listItem);
    bindings["Shift-Tab"] = liftListItem(listItem);
  }
  if (heading) {
    for (let level = 1; level <= 6; level++) {
      bindings[`Shift-Mod-${level}`] = setTextblockType(heading, { level });
      bindings[`Shift-Alt-${level}`] = setTextblockType(heading, { level });
    }
  }
  const code = schema.nodes[nodeName("core/code")];
  if (code)
    bindings["Shift-Enter"] = chainCommands(exitCode, (state, dispatch) => {
      const br = schema.nodes.hard_break!;
      dispatch?.(state.tr.replaceSelectionWith(br.create()).scrollIntoView());
      return true;
    });
  return keymap(bindings);
}

/** 原生定位可能先改 DOM、后交付 selectionchange；编辑命令须使用同一时刻的文字选区。 */
function nativeSelectionPlugin(): Plugin {
  return new Plugin({
    props: {
      handleKeyDown(view, event) {
        if (!event.isComposing && ["Enter", "Backspace", "Delete"].includes(event.key)) syncNativeTextSelection(view);
        return false;
      },
    },
  });
}

/** 说明（图片 / 图集的 figcaption）里按回车：不拆成两张图，而是在这块后面起一个段落。 */
function exitCaption(schema: Schema) {
  return (state: EditorState, dispatch?: (tr: Transaction) => void): boolean => {
    const $from = state.selection.$from;
    if (!state.selection.empty || canvasKind($from.parent.type) !== "caption") return false;
    const paragraph = schema.nodes[nodeName("core/paragraph")];
    if (!paragraph) return false;
    if (dispatch) {
      const after = $from.after();
      const tr = state.tr.insert(after, paragraph.create());
      tr.setSelection(TextSelection.create(tr.doc, after + 1));
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

function buildInputRules(schema: Schema): Plugin {
  const rules: InputRule[] = [];
  const heading = schema.nodes[nodeName("core/heading")];
  const list = schema.nodes[nodeName("core/list")];
  const quote = schema.nodes[nodeName("core/quote")];
  const code = schema.nodes[nodeName("core/code")];
  if (heading)
    rules.push(textblockRule(/^(#{1,6})\s$/, heading, (match) => ({ level: match[1]!.length })));
  if (list) {
    rules.push(wrappingRule(/^\s*([-*])\s$/, list, { ordered: false }));
    rules.push(
      wrappingRule(
        /^(\d+)\.\s$/,
        list,
        (match) => ({ ordered: true, start: Number(match[1]) }),
        (match, node) => node.childCount + (node.attrs.start as number) === Number(match[1]),
      ),
    );
  }
  if (quote) rules.push(wrappingRule(/^\s*>\s$/, quote));
  if (code) rules.push(textblockRule(/^```$/, code));
  return inputRules({ rules });
}

/** 文字格直接包含 inline 内容：补上表格库仅识别「格内段落」的键盘起选边界。 */
function tableSelectionPlugin(): Plugin {
  const extend =
    (axis: "horiz" | "vert", dir: -1 | 1): Command =>
    (state, dispatch, view) => {
      const selection = state.selection;
      if (
        !(selection instanceof TextSelection) ||
        !selection.empty ||
        selection.$head.parent.type.spec.tableRole !== "cell" ||
        !view
      )
        return false;
      const direction = axis === "horiz" ? (dir < 0 ? "left" : "right") : dir < 0 ? "up" : "down";
      if (!view.endOfTextblock(direction)) return false;
      const anchor = cellAround(selection.$head);
      const head = anchor && nextCell(anchor, axis, dir);
      if (!anchor || !head) return false;
      dispatch?.(state.tr.setSelection(new CellSelection(anchor, head)).scrollIntoView());
      return true;
    };
  return new Plugin({
    props: {
      handleKeyDown: keydownHandler({
        "Shift-ArrowLeft": extend("horiz", -1),
        "Shift-ArrowRight": extend("horiz", 1),
        "Shift-ArrowUp": extend("vert", -1),
        "Shift-ArrowDown": extend("vert", 1),
      }),
      handleDOMEvents: {
        mousedown(view, event) {
          if (
            !(view.state.selection instanceof CellSelection) ||
            event.button !== 0 ||
            event.shiftKey ||
            event.ctrlKey ||
            event.metaKey ||
            event.altKey
          )
            return false;
          const cell = event.target instanceof Element ? event.target.closest("td") : null;
          if (!cell || !view.dom.contains(cell)) return false;
          const start = view.posAtDOM(cell, 0);
          const $start = view.state.doc.resolve(start);
          if ($start.parent.type.spec.tableRole !== "cell") return false;
          const hit = view.posAtCoords({ left: event.clientX, top: event.clientY });
          const pos = Math.max(start, Math.min(hit?.pos ?? start, $start.end()));
          // 从格选区立即落下光标；不拦截原生点击或库的拖选，双击也无需等待 selectionchange。
          view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos)));
          return false;
        },
      },
    },
  });
}

/** 在元素里起画布。 */
export function createCanvas(element: HTMLElement, options: CanvasOptions): Canvas {
  const schema = buildSchema(options.definitions, options.topLevelBlocks);
  const codec = createCodec(schema, indexDefinitions(options.definitions));
  const catalog = buildCatalog(options.definitions);
  const slash: SlashOptions = {
    codec,
    search: (query) => searchCatalog(catalog.filter((item) => !canvasPreferences(activeView?.state).hiddenBlockTypes.includes(item.definition.name)), query),
    onInsert: (key) => void pushRecent(key, undefined, canvasPreferences(activeView?.state).scope),
  };
  let activeView: EditorView | undefined;
  const uploads = createUploadTracker(() => activeView?.state.doc);
  const rawMedia = options.media ?? nullMediaService;
  const media: MediaService = {
    ...rawMedia,
    get canPick() {
      return rawMedia.canPick;
    },
    upload(file, onProgress, metadata) {
      return uploads.track(rawMedia.upload(file, onProgress, metadata), metadata?.blockId ?? null);
    },
  };
  fileMediaScopes.set(codec, media);
  shortcodeMedia.set(codec, media);
  const patterns = options.patterns ?? nullPatternService;
  const announce = options.announce ?? (() => {});
  const events = new EventTarget();
  const queryFieldDrafts = options.queryFieldDrafts ?? (options.editQueryFields ? new QueryFieldDrafts() : undefined);
  const mirrors = new Set<CanvasMirror>();
  const makeNodeViews = (viewEvents: EventTarget) => createNodeViews(
    {
      media, postText: options.postText, discussion: options.discussion,
      queryDiscussion: options.queryDiscussion, relatedDiscussions: options.relatedDiscussions,
      siteIdentity: options.siteIdentity, announce, events: viewEvents,
      plugins: options.plugins, patterns, featuredMediaId: options.featuredMediaId,
      setFeaturedMediaId: options.setFeaturedMediaId,
      featuredImage: options.featuredImage,
      setFeaturedImage: options.setFeaturedImage,
      bindingForm: options.bindingForm, queryFieldDrafts, regionNavigation: options.regionNavigation,
      insidePatternInstance: !!options.patternInstance,
    }, codec, options.definitions,
  );
  const nodeViews = (viewEvents: EventTarget) => {
    const views = makeNodeViews(viewEvents);
    return options.projectViews?.(views) ?? views;
  };
  const plugins = (partContentOnly = options.partContentOnly) => [
    nativeSelectionPlugin(),
    editingModePlugin(options.isIsolatedEditor, options.patternInstance?.fields, options.inlinePatternSections, partContentOnly),
    ...(options.patternInstance ? [new Plugin({
      filterTransaction: (transaction, state) => !transaction.docChanged ||
        options.patternInstance!.accepts(docToTree(codec, state.doc), docToTree(codec, transaction.doc)),
    })] : []),
    canvasPreferencesPlugin(),
    filePlugin(),
    finitePlugin(options.definitions),
    readMorePlugin(codec),
    preformattedPlugin(codec),
    shortcodePlugin(),
    // 斜杠菜单先于键位：开着菜单时回车 / 方向键归它
    slashPlugin(slash),
    postLinkPlugin(),
    // 导航模式先于通用键位：这时方向键在区块之间走、打字不替换整块
    emptyGroupAppenderPlugin(),
    insertedBlockFocusPlugin(),
    socialLinksAppenderPlugin(codec),
    socialColorsPlugin(),
    navigationPlugin(codec),
    buildInputRules(schema),
    // 表格里的 Tab / Enter 先于通用键位
    tableKeymap(),
    tableSelectionPlugin(),
    buildKeymap(schema, announce, codec),
    keymap(baseKeymap),
    history({ newGroupDelay: 500 }),
    imageDimensionHistoryPlugin(),
    toolbarDropPlugin(announce),
    dropCursor({ class: "npe-dropcursor", width: 2 }),
    gapCursor(),
    idsPlugin(),
    blockLocksPlugin(),
    allowedBlocksPlugin(),
    unknownBlockActionsPlugin(),
    bindingsPlugin(codec),
    imageCaptionPlugin(),
    decorationsPlugin(),
    fitTextPlugin(codec),
    blockHtmlPlugin(codec),
    quoteCitationPlugin(),
    tableCaptionPlugin(),
    footnotesPlugin(),
    visibilityPlugin(codec),
    layoutPlugin(codec),
    queryPreviewPlugin(),
    createQueryCompatibilityPlugin(codec, () => !!activeView && !activeView.isDestroyed && activeView.editable),
    ancestorPlugin(),
    blockMarksPlugin(),
    // 文件先于文本粘贴：剪贴板里有图就上传
    ...(options.patternInstance ? [] : [filesPlugin({ media, announce })]),
    createPastePlugin(codec, announce, options.plugins?.host),
    announcePlugin(announce),
    // 表格的鼠标矩形选区与 Shift + 方向键放在末尾，让现有区块操作优先处理。
    ...(Object.values(schema.nodes).some((type) => type.spec.tableRole === "table")
      ? [tableEditing({ allowTableNodeSelection: true })]
      : []),
  ];
  const state = identifyInitialState(
    EditorState.create({ doc: treeToDoc(codec, options.tree), plugins: plugins() }),
    codec,
  );
  element.classList.add("npe-canvas");
  const view = new EditorView(element, {
    state,
    ...(options.readOnly && { editable: () => false }),
    dragCopies,
    nodeViews: nodeViews(events),
    attributes: {
      class: "npe-doc",
      role: "textbox",
      "aria-multiline": "true",
      "aria-label": __("Create.Content"),
    },
    dispatchTransaction(transaction) {
      if (dispatchLinkedHistory(view, transaction)) return;
      const previous = view.state;
      const fields: Transaction | undefined = transaction.getMeta(BEFORE_BODY_HISTORY);
      if (fields && (!isFieldEditOnly(fields) || !previous.doc.eq(fields.before))) return;
      const intermediate = fields ? previous.apply(prepareImageDimensionHistory(previous, fields)) : previous;
      if (fields && (intermediate === previous || !intermediate.doc.eq(transaction.before))) return;
      const applied = intermediate.apply(prepareImageDimensionHistory(intermediate, transaction));
      const next = applied === intermediate ? previous : applied;
      const moved =
        next.doc !== previous.doc &&
        transaction.getMeta("uiEvent") === "drop" &&
        transaction.steps.length > 1;
      const before = moved ? captureMove(view) : null;
      view.updateState(next);
      const compatibility = queryCompatibilityKey.getState(next);
      if (compatibility?.reset.length && compatibility !== queryCompatibilityKey.getState(previous))
        announce(__("QueryPanel.ClientNavigationUnsupported"));
      for (const mirror of mirrors) mirror.view.updateState(view.state);
      if (before) animateMove(view, before);
      if (next === previous) return;
      if (next.doc !== previous.doc) uploads.syncDoc(next.doc);
      if (options.bindingForm)
        writeFieldEdits(
          options.bindingForm,
          (fields ?? transaction).steps.filter(
            (step): step is FieldEdit => step instanceof FieldEdit,
          ),
        );
      for (const step of transaction.steps) {
        if (!(step instanceof FieldEdit)) continue;
        step.writePost(options.postText);
        step.writeSite(options.siteIdentity);
        step.writeDiscussion(options.discussion ?? options.queryDiscussion);
        step.writeRelatedDiscussion(options.relatedDiscussions);
        step.writeQueryField(queryFieldDrafts);
      }
      options.onTransaction?.(transaction);
      // 初次计算已有公式的派生 MathML 不标脏；后续用户编辑仍序列化这份最新文档。
      if (next.doc !== previous.doc && !isInitialMathProjection(transaction) && !isFieldEditOnly(transaction) && !isNavigationMenuOnly(codec, transaction)) emitChange();
    },
  });
  // 输入法合成期间 ProseMirror 把候选文字镜像进文档：这时不往外发，合成结束再发一次
  let changePending = false;
  activeView = view;
  const emitChange = () => {
    if (!options.onChange) return;
    if (view.composing || [...mirrors].some(mirror => mirror.view.composing)) {
      changePending = true;
      return;
    }
    changePending = false;
    options.onChange(docToTree(codec, view.state.doc));
  };
  view.dom.addEventListener("compositionend", () => {
    if (changePending) queueMicrotask(emitChange);
  });
  const detachMenus = options.plugins ? navigationMenus(options.plugins.host).attach(view, codec) : () => {};
  return {
    postText: options.postText,
    siteIdentity: options.siteIdentity,
    discussion: options.discussion,
    bindingForm: options.bindingForm,
    view,
    featuredMediaId: options.featuredMediaId,
    setFeaturedMediaId: options.setFeaturedMediaId,
    featuredImage: options.featuredImage,
    setFeaturedImage: options.setFeaturedImage,
    relatedDiscussions: options.relatedDiscussions,
    queryFieldDrafts,
    schema,
    codec,
    slash,
    media,
    events,
    plugins: options.plugins ?? null,
    patterns,
    getTree: () => docToTree(codec, view.state.doc),
    setTree(tree) {
      view.updateState(
        identifyInitialState(
          EditorState.create({ doc: treeToDoc(codec, tree), plugins: plugins(isTemplatePartContentOnly(view.state)) }),
          codec,
          view.editable,
        ),
      );
      uploads.syncDoc(view.state.doc);
      for (const mirror of mirrors) mirror.view.updateState(view.state);
    },
    replaceTree(tree) {
      if (view.isDestroyed) return;
      const doc = treeToDoc(codec, tree);
      const attrsChanged = Object.keys(doc.attrs).some((key) => doc.attrs[key] !== view.state.doc.attrs[key]);
      if (!attrsChanged && doc.content.eq(view.state.doc.content)) return;
      const tr = closeHistory(view.state.tr).replaceWith(0, view.state.doc.content.size, doc.content);
      for (const key of Object.keys(doc.attrs)) {
        if (doc.attrs[key] !== view.state.doc.attrs[key]) tr.setDocAttribute(key, doc.attrs[key]);
      }
      view.dispatch(tr);
      view.dispatch(closeHistory(view.state.tr).setMeta("addToHistory", false));
    },
    hasPendingUploads: () => uploads.hasPending(view.state.doc),
    subscribeUploads: (listener) => uploads.subscribe(listener),
    createMirror(host) {
      if (view.isDestroyed) throw new Error("Cannot mirror a destroyed canvas");
      const mirrorEvents = new EventTarget();
      host.classList.add("npe-canvas");
      const mirrorView = new EditorView(host, {
        ...view.props,
        state: view.state,
        nodeViews: nodeViews(mirrorEvents),
        editable: () => !view.isDestroyed && view.editable,
        dispatchTransaction(transaction) {
          // 已卸载或旧状态的回调不能改到新正文；只读镜像只允许移动选区。
          if (view.isDestroyed || mirrorView.isDestroyed || transaction.before !== view.state.doc ||
            (transaction.docChanged && !view.editable)) return;
          view.dispatch(transaction);
        },
      });
      mirrorView.dom.addEventListener("compositionend", () => {
        if (changePending) queueMicrotask(emitChange);
      });
      const refreshPalette = () => {
        const palette = canvasPalette(events);
        if (!palette || mirrorView.isDestroyed) return;
        mirrorView.dom.classList.toggle("supports-sticky-position", palette.supportsStickyPosition === true);
        setButtonWidths(mirrorView, palette.buttonWidths);
        setShadowPalette(mirrorView.dom, palette.shadows);
        setCanvasResponsivePalette(mirrorView, palette);
        setCanvasPalette(mirrorEvents, palette);
      };
      events.addEventListener(duotonePaletteChanged, refreshPalette);
      refreshPalette();
      const mirror: CanvasMirror = {
        view: mirrorView,
        events: mirrorEvents,
        destroy() {
          if (!mirrors.delete(mirror)) return;
          events.removeEventListener(duotonePaletteChanged, refreshPalette);
          mirrorView.destroy();
          host.classList.remove("npe-canvas");
        },
      };
      mirrors.add(mirror);
      return mirror;
    },
    destroy() {
      activeView = undefined;
      for (const mirror of [...mirrors]) mirror.destroy();
      detachMenus();
      view.destroy();
      element.classList.remove("npe-canvas");
    },
  };
}

/** 把选区所在的段落变成列表（验证与测试用）。 */
export function wrapSelectionInList(canvas: Canvas, ordered: boolean): boolean {
  const list = canvas.schema.nodes[nodeName("core/list")];
  if (!list) return false;
  return wrapInList(list, { ordered })(canvas.view.state, canvas.view.dispatch);
}
