/**
 * 列表视图（照 WordPress 的 block-editor-list-view）：整篇文档的区块树，一行一个区块。
 * 点一行选中画布里的区块（按住 Shift 连选同父区块），拖一行把区块搬到别处（能放进容器、也能往外提），
 * 键盘 ↑↓ 走、Home / End 到头尾、←→ 收起展开 / 进出容器、回车把焦点交给画布、空格拿起放下、Esc 关。
 * 画布里换了选区，这边自动展开祖先、滚到那一行；容器缺省收起。很长的文档只渲染看得见的那些行。
 */
import { useContext, useEffect, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import { NodeSelection, type Command, type EditorState, type Selection, type Transaction } from "prosemirror-state";
import { SiblingSelection } from "../canvas/block-selection";
import { blockEditingMode, isTemplatePartContentOnly } from "../canvas/editing-mode";
import { preparePastedFiles } from "../canvas/files";
import { canCreateNote, requestNote } from "../canvas/editor-notes";
import { finiteBlocked, finiteStructure } from "../canvas/finite";
import { closeHistory, redo, undo } from "prosemirror-history";
import { sprintf, __, _x, WpIcon, type Block } from "@netpress/editor-sdk";
import {
  blockSpan,
  blockRange,
  definitionOf,
  duplicateBlocks,
  insertBlock,
  insertAdjacentBlock,
  moveBlocks,
  removeBlocks,
  selectBlockAt,
  ungroupBlocks,
  wrapBlocks,
} from "../canvas/blocks";
import { highlightBlock } from "../canvas/decorations";
import { canRenameBlock } from "../canvas/names";
import { htmlDraft } from "../canvas/inline-html";
import { editableHtmlTag } from "../canvas/block-html";
import { AppContext } from "../app/services";
import { templatePartReplaceOption } from "../app/template-part-actions";
import { usePatternActions } from "../patterns/ResolvedPatternActions";
import { patternCreationSpan } from "../patterns/commands";
import type { CreatePatternRequest } from "../patterns/CreatePatternDialog";
import type { StyleTarget } from "../canvas/styles";
import { pasteStyles, styleMenu } from "../toolbar/styles";
import { canChangeVisibility, currentViewport, isBlockHidden } from "../canvas/visibility";
import {
  canChangeBlocks,
  canInsertChildren,
  canMoveBlock,
  lockAt,
  templateLockFor,
} from "../canvas/locks";
import { QuickInserter } from "../inserter/QuickInserter";
import { copyBlocks } from "../toolbar/clipboard";
import { scrollBehavior } from "../ui/motion";
import { animatePosition, canAnimateMove } from "../canvas/move";
import { findById } from "../serialize/ids";
import { parseBlockClipboard } from "../serialize/clipboard";
import { useEditorState, type EditorStore } from "../ui/store";
import { canvasPreferences, type BlockContextMenuRequest } from "../canvas/preferences";
import { ContextMenu } from "../app/components/DropdownMenu";
import type { MenuGroup } from "../app/components/DropdownMenu";
import { readWordPressClipboard, wordpressClipboardMarkup } from "../paste/wordpress";
import { clipboardFiles, externalClipboardNodes, pasteListBlocks, pasteListNodes } from "./clipboard";
import {
  displacement,
  dragSource,
  dropTarget,
  gapSlot,
  moveTransaction,
  INDENT,
  ROW_HEIGHT,
  type DragSource,
  type DropTarget,
} from "./drag";
import { Row } from "./Row";
import type { Node as PmNode } from "prosemirror-model";
import { usePageList, convertPageList } from "../page-list";
import { PageListConvertModal } from "../inspector/PageListPanel";
import { ancestorKeys, buildTree, SCOPED_LIST_ROOTS, selectedRows, type TreeRow } from "./tree";
import { listEntries, partDropTarget, rootDropTarget, type ListDocuments, type ListEntry, type DocumentDrop } from "./documents";
import "./list-view.css";

/** 超过这么多行就只渲染看得见的（上下各多画 OVERSCAN 行）。 */
const LONG = 300;
const OVERSCAN = 12;
/** 没量到滚动区高度时按这个算（jsdom）。 */
const VIEWPORT = 640;
const NO_EXPANSION: ReadonlySet<string> = new Set();

export interface ListViewProps {
  readonly store: EditorStore;
  readonly documents?: ListDocuments | undefined;
  /** 仅展示该父列表的子树；目标不存在时保持空视图。 */
  readonly rootId?: string;
  /** Esc 与行菜单之外的关闭（次栏的 × 自己管）。 */
  readonly onClose?: (() => void) | undefined;
  /** 把选区交还给画布；窄屏概览会先解除遮挡。 */
  readonly onFocusCanvas?: ((store: EditorStore) => void) | undefined;
  /** 独立部件打开时先展示收起的树，等待作者实际选中区块。 */
  readonly partEditor?: boolean;
  /** 说一句给读屏软件（选中、移动、删除之后）。 */
  readonly announce?: ((text: string) => void) | undefined;
  /** 创建样板的范围交给外壳，对话框独立于列表选区。 */
  readonly onCreatePattern?: ((request: CreatePatternRequest) => void) | undefined;
  /** 追加器的「浏览全部」：保留末尾插入点，打开完整插入器。 */
  readonly onBrowseAll?: ((at: number) => void) | undefined;
  /** 锁定与解锁设置交给外壳，按稳定 ID 打开。 */
  readonly onLockBlock?: ((id: string) => void) | undefined;
  readonly onRenameBlock?: ((id: string) => void) | undefined;
  readonly onEditBlockHtml?: ((id: string) => void) | undefined;
  readonly onVisibilityBlock?: ((ids: readonly string[]) => void) | undefined;
}

/** 透明的拖动影子：行自己画小片，不要浏览器那张截图。 */
let ghost: HTMLImageElement | null = null;

function dragGhost(): HTMLImageElement {
  if (!ghost) {
    ghost = new Image();
    ghost.src = "data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";
  }
  return ghost;
}

/** 列表视图。 */
export function ListView(props: ListViewProps) {
  const { store, documents } = props;
  const app = useContext(AppContext);
  const notifyStyle = (text: string) => {
    app?.notices.notify(text);
    props.announce?.(text);
  };
  const view = store.canvas.view;
  const state = useEditorState(store);
  const documentStore = documents?.root ?? store;
  const documentState = useEditorState(documentStore);
  const instance = documents?.active ?? null;
  const scoped = props.rootId !== undefined;
  const foundRoot = scoped ? findById(state.doc, props.rootId!) : null;
  const root =
    foundRoot && SCOPED_LIST_ROOTS.includes(definitionOf(store.canvas.codec, foundRoot.node.type)?.name ?? "")
      ? foundRoot
      : null;
  const scroller = useRef<HTMLDivElement>(null);
  const appender = useRef<HTMLButtonElement>(null);
  const [quickOpen, setQuickOpen] = useState(false);
  const [context, setContext] = useState<{ readonly request: BlockContextMenuRequest; readonly key: string } | null>(null);
  const [expansions, setExpansions] = useState<ReadonlyMap<string | null, ReadonlySet<string>>>(() => new Map());
  const [expandedParts, setExpandedParts] = useState<ReadonlySet<string>>(() => new Set<string>());
  const [plainCursor, setPlainCursor] = useState(0);
  const [cursorKey, setCursorKey] = useState<string | null>(null);
  const listRangeSelection = useRef<Selection | null>(null);
  const listFocus = useRef<{ store: EditorStore; reference: string | null; pos: number; id: string | null } | null>(null);
  const clipboardRequest = useRef<AbortController | null>(null);
  useLayoutEffect(() => () => clipboardRequest.current?.abort(), []);
  const [grabbed, setGrabbed] = useState(false);
  const [scrollTop, setScrollTop] = useState(0);
  const [drag, setDrag] = useState<{ source: DragSource; doc: PmNode; store: EditorStore; instance: string | null } | null>(null);
  const source = drag?.store === store && drag.doc === state.doc && drag.instance === instance ? drag.source : null;
  const dragTimer = useRef<number | undefined>(undefined);
  const [drop, setDrop] = useState<DropTarget | null>(null);
  const [documentDrop, setDocumentDrop] = useState<DocumentDrop | null>(null);
  const [chip, setChip] = useState<{ readonly x: number; readonly y: number } | null>(null);

  const hasPageList = useMemo(() => {
    let found = false;
    state.doc.descendants((node) => {
      if (node.type.name === "core_page_list") found = true;
      return !found;
    });
    return found;
  }, [state.doc]);
  const pageSnapshot = usePageList(view, store.context?.apiBase, hasPageList);
  const [pageEdit, setPageEdit] = useState<{ node: PmNode; key: string } | null>(null);
  const expansion = (reference: string | null) => expansions.get(reference) ?? NO_EXPANSION;
  const expanded = expansion(instance);
  const rootExpanded = expansion(null);
  const rows = useMemo(() =>
    buildTree(store.canvas.codec, state.doc, expanded, props.rootId, pageSnapshot.pages, state),
    [store.canvas.codec, state, expanded, props.rootId, pageSnapshot.pages]);
  const rootRows = useMemo(() => documentStore === store ? rows :
    buildTree(documentStore.canvas.codec, documentState.doc, rootExpanded, undefined, [], documentState),
    [documentStore, documentState, store, rows, rootExpanded]);
  const entries = listEntries(documentStore, rootRows, documents, expandedParts, (owner, reference) =>
    owner === store && reference === instance ? rows :
      buildTree(owner.canvas.codec, owner.state.doc, expansion(reference), undefined, [], owner.state));
  const isActive = (entry: ListEntry | undefined): boolean =>
    !!entry && entry.store === store && (entry.reference?.key ?? null) === instance;
  const activeIndices = new Map<number, number>();
  for (const [index, entry] of entries.entries()) if (isActive(entry)) activeIndices.set(entry.local, index);
  const toVisual = (index: number) => activeIndices.get(index) ?? -1;
  const cursor = documents ? Math.max(0, entries.findIndex(entry => entry.row.key === cursorKey)) : plainCursor;
  const setCursor = (index: number) => {
    if (!documents) {
      setPlainCursor(index);
      return;
    }
    const entry = entries[index];
    if (entry) setCursorKey(entry.row.key);
  };
  const moveCursor = (index: number): void => {
    setCursor(index);
    scroller.current?.querySelector<HTMLElement>(`[data-row="${index}"] .npe-lv__button`)?.focus();
  };
  const cursorEntry = entries[cursor];
  const cursorLocal = cursorEntry && isActive(cursorEntry) ? cursorEntry.local : -1;
  const selection = props.partEditor && !store.hasBlockSelection ? null : selectedRows(rows, state, props.rootId);
  const patternActions = usePatternActions(store, selection?.rows.length === 1 ? rows[selection.rows[0]!]?.node ?? null : null,
    props.announce ?? (() => {}), app?.data?.urls?.patterns);

  // 折叠其它分支时保留首个目标的完整祖先链，选区不写回画布。
  const collapseOthers = (fromCanvas = false): boolean => {
    const host = scroller.current;
    if (!host || host.closest('[inert], [hidden]') || getComputedStyle(host).display === "none") return false;
    const target = fromCanvas ? rows[selection?.rows[0] ?? -1] :
      rows[selection?.rows.includes(cursorLocal) ? selection.rows[0]! : cursorLocal];
    if (!target) return false;
    const next = new Set(ancestorKeys(view.state.doc, target.pos));
    const nextRows = buildTree(store.canvas.codec, view.state.doc, next, props.rootId, pageSnapshot.pages, view.state);
    const index = nextRows.findIndex(row => row.key === target.key);
    if (index < 0) return false;
    if (instance !== null) {
      const reference = cursorEntry?.reference ?? entries.find(isActive)?.reference;
      if (!reference) return false;
      setExpansions(new Map<string | null, ReadonlySet<string>>([
        [null, new Set(ancestorKeys(documentState.doc, reference.pos))],
        [instance, next],
      ]));
      setExpandedParts(new Set([instance]));
    } else {
      setExpansions(new Map([[null, next]]));
      setExpandedParts(new Set());
    }
    setCursor(toVisual(rows.indexOf(target)));
    setGrabbed(false);
    return true;
  };
  useLayoutEffect(() => {
    if (scoped) return;
    const collapse = (event: Event) => { if (collapseOthers(true)) event.preventDefault(); };
    store.canvas.events.addEventListener("npe:collapse-list-view", collapse);
    return () => store.canvas.events.removeEventListener("npe:collapse-list-view", collapse);
  });

  // 文档事务渲染前仍能读到旧行位置；稳定 ID 不受换序、嵌套或虚拟化索引影响。
  const previousPositions = useMemo(() => {
    const host = scroller.current;
    if (!host || !canAnimateMove(view)) return null;
    const origin = host.getBoundingClientRect();
    return new Map(
      [...host.querySelectorAll<HTMLElement>(".npe-lv__leaf[data-block-id]")]
        .filter((element) => !element.classList.contains("is-dragging"))
        .map((element) => {
          const rect = element.getBoundingClientRect();
          // 参考站提交排序时先清除拖动预览；归位弹簧以原来的行布局为起点。
          const preview = element.classList.contains("is-displaced")
            ? new DOMMatrixReadOnly(getComputedStyle(element).transform)
            : null;
          return [
            element.dataset.listKey ?? element.dataset.blockId!,
            {
              x: rect.left - origin.left - (preview?.m41 ?? 0),
              y: rect.top - origin.top - (preview?.m42 ?? 0),
            },
          ] as const;
        }),
    );
  }, [state.doc, view]);

  useLayoutEffect(() => {
    const host = scroller.current;
    if (!host || !previousPositions || !canAnimateMove(view)) return;
    const origin = host.getBoundingClientRect();
    // 先统一读布局，再播放；平铺的列表行没有画布那样的父子位移继承。
    const changes = [...host.querySelectorAll<HTMLElement>(".npe-lv__leaf[data-block-id]")].flatMap(
      (element) => {
        const before = previousPositions.get(element.dataset.listKey ?? element.dataset.blockId!);
        if (!before) return [];
        const rect = element.getBoundingClientRect();
        const x = before.x - (rect.left - origin.left);
        const y = before.y - (rect.top - origin.top);
        return Math.abs(x) < 1 && Math.abs(y) < 1 ? [] : [{ element, x, y }];
      },
    );
    const cancel = changes.map(({ element, x, y }) => animatePosition(element, x, y));
    return () => cancel.forEach((stop) => stop());
  }, [previousPositions, view]);

  useEffect(
    () => () => {
      window.clearTimeout(dragTimer.current);
      highlightBlock(view, null);
    },
    [view],
  );

  // 选中的区块藏在收起的容器里：把祖先展开
  const selectedPos = selection?.pos ?? -1;
  useEffect(() => {
    if (selectedPos < 0) return;
    const keys = ancestorKeys(state.doc, selectedPos);
    if (keys.length === 0) return;
    setExpansions((prev) => {
      const open = prev.get(instance) ?? NO_EXPANSION;
      if (keys.every((key) => open.has(key))) return prev;
      const next = new Set(open);
      for (const key of keys) next.add(key);
      return new Map(prev).set(instance, next);
    });
    // 只在选中的位置变了之后找一次祖先（文档本身变了不必重算展开）
  }, [selectedPos, state.doc, instance]);
  useEffect(() => {
    if (instance === null) return;
    const part = rootRows.find(row => row.key === instance);
    const at = part?.pos ?? (documentState.selection instanceof NodeSelection ? documentState.selection.from : -1);
    if (at >= 0) {
      const ancestors = ancestorKeys(documentState.doc, at);
      if (ancestors.length > 0) setExpansions(prev => {
        const open = prev.get(null) ?? NO_EXPANSION;
        return ancestors.every(key => open.has(key)) ? prev : new Map(prev).set(null, new Set([...open, ...ancestors]));
      });
    }
    setExpandedParts(prev => prev.has(instance) ? prev : new Set([...prev, instance]));
  }, [instance, documentState.doc]);

  // 当前行跟着画布的选区走
  const localActive =
    (state.selection.anchor > state.selection.head ? selection?.rows[0] : selection?.rows.at(-1)) ??
    -1;
  const activeRow = toVisual(localActive);
  useEffect(() => {
    if (listRangeSelection.current === state.selection) return;
    listRangeSelection.current = null;
    if (activeRow >= 0) setCursor(activeRow);
  }, [activeRow, store, instance, state.selection]);

  // 当前行滚进视野（jsdom 里没有 scrollIntoView）
  useEffect(() => {
    const row = scroller.current?.querySelector<HTMLElement>(`[data-row="${cursor}"]`);
    row?.scrollIntoView?.({ block: "nearest", behavior: scrollBehavior() });
  }, [cursor]);

  // 焦点在树里时，当前行拿着焦点（roving tabindex）
  const mounted = useRef(false);
  useLayoutEffect(() => {
    const host = scroller.current;
    if (!host) return;
    const active = host.ownerDocument.activeElement;
    const inside = host.contains(active) && active?.matches(".npe-lv__button");
    if (context) return;
    const focusOnOpen = !mounted.current && props.rootId === undefined;
    mounted.current = true;
    if (!inside && !focusOnOpen) return;
    host.querySelector<HTMLElement>(`[data-row="${cursor}"] .npe-lv__button`)?.focus();
  }, [cursor, cursorKey, props.rootId]);

  useLayoutEffect(() => {
    const next = listFocus.current;
    const host = scroller.current;
    if (!next || !host) return;
    listFocus.current = null;
    const active = host.ownerDocument.activeElement;
    if (active !== host.ownerDocument.body && !host.contains(active)) return;
    const inDocument = (entry: ListEntry) => entry.store === next.store && (entry.reference?.key ?? null) === next.reference;
    const at = entries.findIndex(entry => inDocument(entry) &&
      (next.id ? entry.row.id === next.id : entry.row.pos === next.pos));
    const index = at >= 0 ? at : entries.findIndex(inDocument);
    if (index >= 0) setCursor(index);
    (host.querySelector<HTMLElement>(`[data-row="${index}"] .npe-lv__button`) ??
      host.querySelector<HTMLElement>(".npe-lv__tree"))?.focus();
  });

  const restoreListFocus = (pos: number, entry?: ListEntry): void => {
    const owner = entry?.store ?? store;
    const reference = entry ? entry.reference?.key ?? null : instance;
    const doc = owner.canvas.view.state.doc;
    listFocus.current = { store: owner, reference, pos, id: doc.nodeAt(pos)?.attrs.id ?? null };
    const keys = ancestorKeys(doc, pos);
    setExpansions(previous => new Map(previous).set(reference, new Set([...(previous.get(reference) ?? []), ...keys])));
  };

  const run = (command: Command): boolean => command(view.state, view.dispatch);
  const positionIn = (doc: PmNode, row: TreeRow): number | null =>
    row.id ? findById(doc, row.id)?.pos ?? null : doc.nodeAt(row.pos) === row.node ? row.pos : null;
  const rowPosition = (row: TreeRow): number | null => {
    const pos = positionIn(view.state.doc, row);
    if (pos === null) return null;
    if (props.rootId !== undefined) {
      const current = findById(view.state.doc, props.rootId);
      if (
        !current ||
        !SCOPED_LIST_ROOTS.includes(definitionOf(store.canvas.codec, current.node.type)?.name ?? "") ||
        pos <= current.pos ||
        pos >= current.pos + current.node.nodeSize - 1
      )
        return null;
    }
    return pos;
  };
  const scopedDispatch = (tr: Transaction): void => {
    if (props.rootId !== undefined) {
      const current = findById(tr.doc, props.rootId);
      if (!current || !SCOPED_LIST_ROOTS.includes(definitionOf(store.canvas.codec, current.node.type)?.name ?? ""))
        return;
      tr.setSelection(NodeSelection.create(tr.doc, current.pos));
    }
    view.dispatch(tr);
  };
  const inRange = (row: TreeRow) =>
    selection !== null &&
    selection.rows.length > 1 &&
    selection.rows.some((index) => rows[index] === row);
  const selectForAction = (row: TreeRow): void => {
    if (!inRange(row)) run(selectBlockAt(row.pos));
  };

  /** 先把那一行选成当前区块，再执行区块命令。 */
  const act = (row: TreeRow, command: Command, said: string): void => {
    if (scoped) {
      if (rowPosition(row) === null) return;
      if (command(stateAt(row), scopedDispatch)) props.announce?.(said);
    } else {
      selectForAction(row);
      if (run(command)) props.announce?.(said);
    }
  };

  const withRow = (current: EditorState, pos: number): EditorState => {
    let next = current;
    selectBlockAt(pos)(current, tr => { next = current.apply(tr); });
    return next;
  };

  /** 选中那一行之后的状态（菜单项灰不灰按它算）。 */
  const stateAt = (row: TreeRow): EditorState => {
    const pos = rowPosition(row);
    return pos === null || inRange(row) ? view.state : withRow(view.state, pos);
  };

  const can = (row: TreeRow, command: Command): boolean =>
    rowPosition(row) !== null && command(stateAt(row), undefined);

  const changeListBlocks = (row: TreeRow, action: "duplicate" | "remove" | "group"): void => {
    if (rowPosition(row) === null) return;
    const before = view.state;
    const current = stateAt(row);
    const span = blockSpan(current);
    if (!span) return;
    const selection = blockSpan(before);
    const affectsSelection = selection && selection.from < span.to && span.from < selection.to;
    const start = current.doc.resolve(span.from);
    const previous = start.nodeBefore;
    const follow = action === "duplicate" ? span.to : action === "remove"
      ? previous ? span.from - previous.nodeSize : start.depth > 0 ? start.before() : 0
      : null;
    const command = action === "duplicate" ? duplicateBlocks : action === "remove"
      ? removeBlocks : wrapBlocks(store.canvas.codec, "core/group");
    if (!command(current, tr => {
      if (scoped) scopedDispatch(tr);
      else {
        if (action === "duplicate" || !affectsSelection)
          tr.setSelection(before.selection.map(tr.doc, tr.mapping));
        view.dispatch(tr);
      }
    }) || view.state.doc === before.doc) return;
    if (follow !== null) restoreListFocus(follow);
    const message = action === "duplicate" ? __("ListView.Duplicated") : action === "remove"
      ? sprintf(__("ListView.Deleted"), row.title) : __("BlockTools.Grouped");
    props.announce?.(message);
  };

  const clipboardDispatch = (entry?: ListEntry) => entry && entry.store !== store ? entry.store.canvas.view.dispatch : scopedDispatch;

  const cutToClipboard = (current: EditorState, span: NonNullable<ReturnType<typeof blockSpan>>, entry?: ListEntry): void => {
    const owner = entry?.store.canvas.view ?? view;
    const before = owner.state.doc;
    const $from = before.resolve(span.from);
    const previous = $from.nodeBefore;
    const pos = previous ? span.from - previous.nodeSize : $from.depth > 0 ? $from.before() : 0;
    removeBlocks(current, tr => clipboardDispatch(entry)(closeHistory(tr)));
    if (owner.state.doc === before) return;
    restoreListFocus(pos, entry);
    props.announce?.(__("BlockTools.CutToClipboard"));
  };

  const entryAtElement = (element: Element | null): ListEntry | undefined => {
    const item = element?.closest<HTMLElement>(".npe-lv__leaf[data-row]");
    return item ? entries[Number(item.dataset.row)] : undefined;
  };

  useLayoutEffect(() => {
    const host = scroller.current;
    if (!host) return;
    const owner = host.ownerDocument;
    const onClipboard = (event: ClipboardEvent): void => {
      const focus = owner.activeElement;
      if (event.defaultPrevented || !event.clipboardData || !host.contains(focus) ||
          !focus?.matches('.npe-lv__button, .npe-lv__menu-cell button[aria-haspopup]')) return;
      const entry = entryAtElement(focus);
      if (!entry || entry.row.dynamicPage) return;
      const target = entry.store.canvas.view;
      if (target.isDestroyed) return;
      const active = isActive(entry);
      const row = active ? rows[entry.local]! : entry.row;
      const pos = active ? rowPosition(row) : positionIn(target.state.doc, row);
      if (pos === null || blockEditingMode(target.state, pos) === "disabled") return;
      const current = active ? stateAt(row) : withRow(target.state, pos);
      const span = blockSpan(current);
      if (!span) return;
      event.preventDefault();
      if (event.type === "paste") {
        clipboardRequest.current?.abort();
        if (!target.editable) return;
        const codec = entry.store.canvas.codec;
        const apply = (paste: ReturnType<typeof pasteListNodes>, announce = true): boolean => {
          if (!paste) return false;
          clipboardDispatch(entry)(paste.tr);
          if (target.state.doc === current.doc) return false;
          restoreListFocus(paste.first, entry);
          if (announce) props.announce?.(sprintf(__("Common.PastedBlocks"), paste.count));
          return true;
        };
        const applyBlocks = (blocks: readonly Block[]) => apply(pasteListBlocks(codec, current, span, blocks));
        const tree = parseBlockClipboard(event.clipboardData.getData("text/plain"));
        if (tree) { applyBlocks(tree.blocks); return; }
        const files = clipboardFiles(event.clipboardData);
        if (files.length > 0) {
          const media = entry.store.media;
          if (!media.canUpload) {
            props.announce?.(__("Files.YouDoNotHavePermissionToUploadMedia"));
            return;
          }
          const upload = preparePastedFiles(target, files);
          if (!upload) return;
          if (apply(pasteListNodes(current, span, upload.nodes), false)) upload.start({ media, announce: props.announce });
          else upload.discard();
          return;
        }
        const markup = wordpressClipboardMarkup(event.clipboardData);
        if (!markup) {
          apply(pasteListNodes(current, span, externalClipboardNodes(codec, event.clipboardData)));
          return;
        }
        const context = entry.store.context;
        if (!context) return;
        const request = new AbortController();
        clipboardRequest.current = request;
        const selection = target.state.selection;
        const currentTarget = () => !request.signal.aborted && !target.isDestroyed && target.editable &&
          owner.activeElement === focus && target.state.doc === current.doc && target.state.selection.eq(selection);
        void readWordPressClipboard(context, markup, request.signal).then(result => {
          if (currentTarget()) applyBlocks(result.blocks);
        }).catch((error: unknown) => {
          if (currentTarget() && error instanceof Error) app?.notices.notify(error.message);
        }).finally(() => {
          if (clipboardRequest.current === request) clipboardRequest.current = null;
        });
      } else {
        void copyBlocks(target, span, event.clipboardData);
        if (event.type === "cut" && target.editable) cutToClipboard(current, span, entry);
      }
    };
    owner.addEventListener("copy", onClipboard);
    owner.addEventListener("cut", onClipboard);
    owner.addEventListener("paste", onClipboard);
    return () => {
      owner.removeEventListener("copy", onClipboard);
      owner.removeEventListener("cut", onClipboard);
      owner.removeEventListener("paste", onClipboard);
    };
  });
  const accordion = root?.node.type.name === "core_accordion";
  const adjacent = (where: "before" | "after", owner = store) => insertAdjacentBlock(owner.canvas.codec, where, title =>
    props.announce?.(sprintf(__("InserterLibrary.Inserted"), title)));
  const focusEditor = (owner: EditorStore): void => {
    if (documents) documents.focusCanvas(owner);
    else if (props.onFocusCanvas) props.onFocusCanvas(owner);
    else owner.canvas.view.focus();
  };

  const addAdjacent = (row: TreeRow, where: "before" | "after", keyboardTarget?: ListEntry): boolean => {
    const owner = keyboardTarget?.store ?? store;
    const target = owner.canvas.view;
    const active = !keyboardTarget || isActive(keyboardTarget);
    if (target.isDestroyed || !target.editable) return false;
    const pos = active ? rowPosition(row) : positionIn(target.state.doc, row);
    if (pos === null) return false;
    const current = active ? stateAt(row) : withRow(target.state, pos);
    const span = blockSpan(current);
    if (!span) return false;
    if (!adjacent(where, owner)(current, scoped ? scopedDispatch : target.dispatch, target))
      return false;
    if (target.state.doc === current.doc || scoped) return true;
    // 列表快捷键留在树里，菜单则让作者直接开始输入。
    if (keyboardTarget) {
      if (!active) documents?.activate(keyboardTarget.reference);
      restoreListFocus(where === "before" ? span.from : span.to, keyboardTarget);
    } else focusEditor(owner);
    return true;
  };
  const appendItem: Command = (current, dispatch) => {
    if (accordion && props.rootId) return finiteStructure(props.rootId, "add")(current, dispatch, view);
    const target = props.rootId === undefined ? null : findById(current.doc, props.rootId);
    const item = store.canvas.codec.definitions.get("core/list-item");
    if (
      !target ||
      definitionOf(store.canvas.codec, target.node.type)?.name !== "core/list" ||
      !item
    )
      return false;
    return insertBlock(
      store.canvas.codec,
      item,
      target.pos + target.node.nodeSize - 1,
    )(current, dispatch);
  };

  const editDynamicPage = (row: TreeRow): void => {
    if (
      !row.dynamicPage?.navigation ||
      !view.editable ||
      pageSnapshot.status !== "ready" ||
      !convertPageList(
        store.canvas.codec,
        row.dynamicPage.ownerId,
        pageSnapshot.pages,
        row.node,
      )(view.state)
    )
      return;
    setPageEdit({ node: row.node, key: row.key });
  };
  const closePageEdit = () => {
    const key = pageEdit?.key;
    setPageEdit(null);
    if (key)
      window.setTimeout(() => {
        const row = rows.findIndex((item) => item.key === key);
        if (
          row >= 0 &&
          findById(view.state.doc, String(pageEdit!.node.attrs.id))?.node.type.name ===
            pageEdit!.node.type.name
        )
          scroller.current
            ?.querySelector<HTMLElement>(`[data-row="${row}"] .npe-lv__button`)
            ?.focus();
      });
  };

  const selectEntry = (entry: ListEntry, focusCanvas = false) => {
    if (!isActive(entry) && !documents?.activate(entry.reference)) return false;
    const { view: owner } = entry.store.canvas;
    const pos = entry.row.id ? findById(owner.state.doc, entry.row.id)?.pos : entry.row.pos;
    if (pos === undefined || !selectBlockAt(pos)(owner.state, owner.dispatch)) return false;
    if (focusCanvas) focusEditor(entry.store);
    return true;
  };

  /** 跨分支的范围落在共同父级，部件内的坐标始终只用于所属文档。 */
  const selectRange = (index: number, fallback: number, fromKeyboard: boolean): void => {
    const focused = entries[fallback];
    if (!focused || focused.row.dynamicPage) return;
    const reversed = state.selection.anchor > state.selection.head;
    const anchor = reversed ? selection?.rows.at(-1) : selection?.rows[0];
    let inSelection = false;
    for (let at = fallback; at >= 0; at = entries[at]!.row.parent) {
      const ancestor = entries[at]!;
      if (isActive(ancestor) && selection?.rows.includes(ancestor.local)) {
        inSelection = true;
        break;
      }
    }
    const fromFocus = fromKeyboard && !inSelection;
    const anchorIndex = anchor === undefined || fromFocus ? -1 : toVisual(anchor);
    let start = entries[anchorIndex < 0 ? fallback : anchorIndex]!;
    let end = entries[index]!;
    moveCursor(index);
    while (start.row.depth > end.row.depth) start = entries[start.row.parent]!;
    while (end.row.depth > start.row.depth) end = entries[end.row.parent]!;
    if (start.row.parent !== end.row.parent || start.store !== end.store ||
        (!isActive(start) && !documents?.activate(start.reference))) return;
    const owner = start.store.canvas.view;
    const { doc } = owner.state;
    const from = positionIn(doc, start.row), to = positionIn(doc, end.row);
    if (from === null || to === null) return;
    const tr = owner.state.tr.setSelection(SiblingSelection.betweenBlocks(doc, from, to));
    listRangeSelection.current = tr.selection;
    owner.dispatch(tr);
    props.announce?.(start === end
      ? sprintf(__("ListView.Selected"), start.row.title)
      : sprintf(__("ListView.SelectedBlocks"), Math.abs(start.row.childIndex - end.row.childIndex) + 1));
  };

  const select = (index: number, event: MouseEvent | KeyboardEvent, fallback = index): void => {
    const entry = entries[index];
    if (!entry) return;
    const { row } = entry;
    if (event.shiftKey && !row.dynamicPage && (selection || event.type === "keydown")) {
      event.preventDefault();
      selectRange(index, fallback, event.type === "keydown");
      return;
    }
    if (!isActive(entry)) {
      if (selectEntry(entry)) {
        setCursor(index);
        props.announce?.(sprintf(__("ListView.Selected"), row.title));
      }
      return;
    }
    setCursor(index);
    if (row.dynamicPage) {
      if (event.type !== "keydown") editDynamicPage(row);
      return;
    }
    if (run(selectBlockAt(row.pos))) props.announce?.(sprintf(__("ListView.Selected"), row.title));
  };

  const setOpen = (entry: ListEntry, open: boolean): void => {
    const { row } = entry;
    if (!row.expandable) return;
    if (entry.name) {
      const name = entry.name;
      setExpandedParts((prev) => {
        const next = new Set(prev);
        if (open) next.add(row.key);
        else next.delete(row.key);
        return next;
      });
      if (open) documents?.loadPart(name);
      return;
    }
    const reference = entry.reference?.key ?? null;
    const key = entry.localKey;
    setExpansions((prev) => {
      const next = new Set(prev.get(reference));
      if (open) next.add(key);
      else next.delete(key);
      return new Map(prev).set(reference, next);
    });
  };

  /** 多选拖动按整段判断；容器内部的锁由锁契约处理。 */
  const canDrag = (index: number): boolean => {
    const row = rows[index];
    if (!row) return false;
    if (instance !== null && row.parentPos === null) return false;
    if (row.dynamicPage)
      return (
        row.dynamicPage.navigation &&
        view.editable &&
        convertPageList(
          store.canvas.codec,
          row.dynamicPage.ownerId,
          pageSnapshot.pages,
          row.node,
        )(view.state)
      );
    if (!canMoveBlock(view.state, row.pos)) return false;
    return (
      !selection?.rows.includes(index) ||
      canChangeBlocks(view.state, selection.from, selection.to, "move")
    );
  };

  /** 拿起之后 ↑↓ 移动这一行对应的区块。 */
  const nudge = (dir: -1 | 1): void => {
    const row = rows[cursorLocal];
    if (!row || !canDrag(cursorLocal)) return;
    if (scoped) {
      act(row, moveBlocks(dir), dir < 0 ? __("Create.MovedUp") : __("Create.MovedDown"));
      const moved = buildTree(store.canvas.codec, view.state.doc, expanded, props.rootId, pageSnapshot.pages, view.state).findIndex(
        (item) => item.key === row.key,
      );
      if (moved >= 0) setCursor(moved);
      return;
    }
    selectForAction(row);
    if (run(moveBlocks(dir)))
      props.announce?.(dir < 0 ? __("Create.MovedUp") : __("Create.MovedDown"));
  };

  const grab = (): void => {
    const row = rows[cursorLocal];
    if (!row) return;
    if (grabbed) {
      setGrabbed(false);
      props.announce?.(__("Create.Dropped"));
      return;
    }
    if (!canDrag(cursorLocal)) return;
    if (!scoped) selectForAction(row);
    setGrabbed(true);
    props.announce?.(sprintf(__("ListView.PickUp"), row.title));
  };

  const go = (index: number): void => moveCursor(Math.max(0, Math.min(index, entries.length - 1)));

  const visibilityRows = (row: TreeRow): TreeRow[] => {
    const selected =
      selection && selection.rows.length > 1 ? selection.rows.map((index) => rows[index]!) : [row];
    return selected.filter((item) => item.id && canChangeVisibility(store.canvas.codec, item.node));
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    if (event.defaultPrevented || event.isComposing) return;
    const target = event.target instanceof Element ? event.target : null;
    if (target?.closest('input, textarea, select, [role="menu"]')) return;
    if (target?.closest(".npe-lv__menu-cell") && event.key !== "Escape") return;
    const focusedEntry = entryAtElement(target);
    const historyView = focusedEntry?.store.canvas.view ?? view;
    const listFocus = focusedEntry && target?.matches(".npe-lv__button") ||
      entries.length === 0 && target?.matches(".npe-lv__tree");
    if (!historyView.isDestroyed && historyView.editable && listFocus && (event.ctrlKey || event.metaKey) && !event.altKey &&
        (event.code === "KeyZ" || event.code === "KeyY" && !event.shiftKey)) {
      const forward = event.shiftKey || event.code === "KeyY";
      const before = historyView.state;
      if ((forward ? redo : undo)(before, historyView.dispatch)) {
        event.preventDefault();
        event.stopPropagation();
        if (historyView.state !== before) {
          restoreListFocus(blockSpan(historyView.state)?.from ?? 0, focusedEntry);
          props.announce?.(forward ? __("Header.Redone") : __("Header.Undone"));
        }
      }
      return;
    }
    const index = focusedEntry ? entries.indexOf(focusedEntry) : cursor;
    const entry = entries[index];
    const mode = entry ? blockEditingMode(entry.store.state, entry.row.pos) : "default";
    const partContent = mode === "contentOnly" && !!entry && isTemplatePartContentOnly(entry.store.state);
    if ((event.ctrlKey || event.metaKey) && event.altKey && !event.shiftKey &&
        (event.code === "KeyT" || event.code === "KeyY")) {
      if (entry && !entry.row.dynamicPage && (mode === "default" || partContent)) {
        const row = isActive(entry) ? rows[entry.local]! : entry.row;
        if (addAdjacent(row, event.code === "KeyT" ? "before" : "after", entry)) {
          event.preventDefault();
          event.stopPropagation();
        }
      }
      return;
    }
    const navigationKey = ["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End", "Escape", "Tab", "Enter"].includes(event.key);
    const partNavigation = mode === "contentOnly" && isTemplatePartContentOnly(state) && (navigationKey || event.key === " ");
    if (mode !== "default" && !partNavigation && (!navigationKey || event.shiftKey || grabbed) && !((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.code === "KeyC")) return;
    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.code === "KeyG") {
      const range = blockRange(view.state);
      if (!isActive(entry) || !view.editable || scoped || !range || range.count < 2) return;
      for (let pos = range.from; pos < range.to;) {
        if (finiteBlocked(view.state, pos, true)) return;
        pos += view.state.doc.nodeAt(pos)!.nodeSize;
      }
      if (wrapBlocks(store.canvas.codec, "core/group")(view.state, tr => view.dispatch(closeHistory(tr)))) { event.preventDefault(); event.stopPropagation(); }
      return;
    }
    if (event.altKey && !event.ctrlKey && !event.metaKey && !event.shiftKey && event.code === "KeyL") {
      if (collapseOthers()) { event.preventDefault(); event.stopPropagation(); }
      return;
    }
    const row = entry?.row;
    if (
      row?.dynamicPage &&
      !["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End", "Escape"].includes(
        event.key,
      )
    ) {
      event.preventDefault();
      event.stopPropagation();
      if (event.key === "Enter" || event.key === " ") editDynamicPage(row);
      return;
    }
    if (
      (event.ctrlKey || event.metaKey) &&
      event.altKey &&
      !event.shiftKey &&
      event.code === "KeyV"
    ) {
      if (!row || !isActive(entry)) return;
      event.preventDefault();
      event.stopPropagation();
      void pasteStyles(store, styleRows(row), notifyStyle);
      return;
    }
    if (
      (event.ctrlKey || event.metaKey) &&
      !event.altKey &&
      event.shiftKey &&
      event.code === "KeyH"
    ) {
      if (!row || !isActive(entry) || !props.onVisibilityBlock) return;
      const targets = visibilityRows(row);
      if (targets.length === 0) return;
      event.preventDefault();
      event.stopPropagation();
      if (!scoped && (selection?.rows.length ?? 0) <= 1) run(selectBlockAt(row.pos));
      props.onVisibilityBlock(targets.map((item) => item.id!));
      return;
    }
    if (
      (event.ctrlKey || event.metaKey) &&
      event.altKey &&
      !event.shiftKey &&
      event.code === "KeyR"
    ) {
      if (
        !isActive(entry) || !row?.id ||
        !props.onRenameBlock ||
        !canRenameBlock(store.canvas.codec, row.node) ||
        (selection?.rows.length ?? 0) > 1
      )
        return;
      event.preventDefault();
      event.stopPropagation();
      if (!scoped) run(selectBlockAt(row.pos));
      props.onRenameBlock(row.id);
      return;
    }
    switch (event.key) {
      case "ArrowDown":
        if (grabbed) nudge(1);
        else if (event.shiftKey) select(Math.min(index + 1, entries.length - 1), event, index);
        else go(index + 1);
        break;
      case "ArrowUp":
        if (grabbed) nudge(-1);
        else if (event.shiftKey) select(Math.max(index - 1, 0), event, index);
        else go(index - 1);
        break;
      case "Home":
        if (event.shiftKey) select(0, event, index);
        else go(0);
        break;
      case "End":
        if (event.shiftKey) select(entries.length - 1, event, index);
        else go(entries.length - 1);
        break;
      case "ArrowRight":
        if (!entry || !row) break;
        if (row.expandable && !row.expanded) setOpen(entry, true);
        else if (row.expandable) go(index + 1);
        break;
      case "ArrowLeft":
        if (!entry || !row) break;
        if (row.expandable && row.expanded) setOpen(entry, false);
        else if (row.parent >= 0) go(row.parent);
        break;
      case "Enter":
        if (grabbed) {
          setGrabbed(false);
          props.announce?.(__("Create.Dropped"));
        } else if (entry) selectEntry(entry, true);
        break;
      case " ":
        if (entry && !isActive(entry)) select(index, event);
        else grab();
        break;
      case "Escape":
        if (!props.onClose) return;
        props.onClose();
        break;
      default:
        return;
    }
    event.preventDefault();
  };

  /** 行菜单（照 WP 的区块选项，只留我们支持的那些）。 */
  const styleRows = (row: TreeRow): StyleTarget[] => {
    const selected = selection?.rows.some((index) => rows[index]?.key === row.key)
      ? selection.rows.map((index) => rows[index]!)
      : [row];
    return selected
      .filter((item) => !!item.id)
      .map((item) => ({ node: item.node, pos: item.pos, id: item.id! }));
  };

  const menu = (row: TreeRow): readonly MenuGroup[] => {
    const state = view.state;
    if (blockEditingMode(state, row.pos) === "disabled") return [];
    const lock = lockAt(state, row.pos);
    const definition = definitionOf(store.canvas.codec, row.node.type);
    const canInsert = canInsertChildren(state, row.parentPos);
    const canInsertBefore = view.editable && can(row, adjacent("before"));
    const canInsertAfter = view.editable && can(row, adjacent("after"));
    const createPatternSpan = () => rowPosition(row) === null ? null : patternCreationSpan(store.canvas.codec, stateAt(row));
    const single = !inRange(row);
    const replacePart = !scoped && app?.store === store && single
      ? templatePartReplaceOption(app, row.node, row.pos) : null;
    const groups: readonly MenuGroup[] = [
      {
        items: [
          {
            id: "copy",
            label: __("PublishPanel.Copy"),
            shortcut: "Ctrl+C",
            onSelect: () => {
              if (rowPosition(row) === null) return;
              const span = blockSpan(stateAt(row));
              if (span) void copyBlocks(view, span);
            },
          },
          ...(view.editable && can(row, removeBlocks)
            ? [
                {
                  id: "cut",
                  label: __("BlockTools.Cut"),
                  shortcut: "Ctrl+X",
                  onSelect: () => {
                    void (async () => {
                      const before = view.state;
                      if (rowPosition(row) === null) return;
                      const current = stateAt(row);
                      const span = blockSpan(current);
                      if (!span || !removeBlocks(current) || !(await copyBlocks(view, span)))
                        return;
                      if (
                        view.isDestroyed ||
                        view.state.doc !== before.doc ||
                        !view.state.selection.eq(before.selection) ||
                        !view.editable
                      )
                        return;
                      cutToClipboard(stateAt(row), span);
                    })();
                  },
                },
              ]
            : []),
          {
            id: "duplicate",
            label: __("ListView.Duplicate"),
            disabled: !canInsert || !can(row, duplicateBlocks),
            shortcut: "Ctrl+Shift+D",
            onSelect: () => changeListBlocks(row, "duplicate"),
          },
        ],
      },
      {
        items: [
          ...(scoped || canInsertBefore ? [{
            id: "before",
            label: __("ListView.AddBefore"),
            shortcut: "Ctrl+Alt+T",
            disabled: !canInsertBefore,
            onSelect: () => { addAdjacent(row, "before"); },
          }] : []),
          ...(scoped || canInsertAfter ? [{
            id: "after",
            label: __("ListView.AddAfter"),
            shortcut: "Ctrl+Alt+Y",
            disabled: !canInsertAfter,
            onSelect: () => { addAdjacent(row, "after"); },
          }] : []),
          ...(canMoveBlock(state, row.pos)
            ? [
                {
                  id: "up",
                  label: __("ListView.MoveUp"),
                  disabled: !can(row, moveBlocks(-1)),
                  onSelect: () => act(row, moveBlocks(-1), __("Create.MovedUp")),
                },
                {
                  id: "down",
                  label: __("ListView.MoveDown"),
                  disabled: !can(row, moveBlocks(1)),
                  onSelect: () => act(row, moveBlocks(1), __("Create.MovedDown")),
                },
              ]
            : []),
        ],
      },
      ...(app && app.store === store && !scoped && single && canCreateNote(app, stateAt(row))
        ? [{ items: [{
            id: "add-note",
            label: __("Notes.Add"),
            shortcut: "Ctrl+Alt+M",
            onSelect: () => {
              if (rowPosition(row) === null) return;
              selectForAction(row);
              requestNote(app);
            },
          }] }]
        : []),
      styleMenu(store, styleRows(row), notifyStyle),
      {
        items: [
          ...(replacePart ? [{
            ...replacePart,
            onSelect: () => {
              scroller.current?.querySelector<HTMLElement>(`[data-row="${toVisual(rows.indexOf(row))}"] .npe-lv__menu-cell button`)?.focus();
              replacePart.onSelect?.();
            },
          }] : []),
          ...(can(row, wrapBlocks(store.canvas.codec, "core/group"))
            ? [{
                id: "group",
                label: __("BlockToolbar.Group"),
                shortcut: definition?.name === "core/group" || !single ? "Ctrl+G" : undefined,
                onSelect: () => changeListBlocks(row, "group"),
              }]
            : []),
          ...(definition?.name === "core/group" && can(row, ungroupBlocks)
            ? [
                {
                  id: "ungroup",
                  label: __("BlockToolbar.Ungroup"),
                  onSelect: () => act(row, ungroupBlocks, __("BlockTools.Ungrouped")),
                },
              ]
            : []),
          ...(props.onLockBlock &&
          row.id &&
          definition &&
          definition.supports?.lock !== false &&
          single
            ? [
                {
                  id: "lock",
                  label: lock.move || lock.remove ? __("ListView.Unlock") : _x("锁定", "ListView.Lock"),
                  icon: lock.move || lock.remove ? "unlock" : "lock-outline",
                  onSelect: () => props.onLockBlock?.(row.id!),
                },
              ]
            : []),
          ...(props.onRenameBlock &&
          row.id &&
          canRenameBlock(store.canvas.codec, row.node) &&
          single
            ? [
                {
                  id: "rename",
                  label: __("ListView.Rename"),
                  shortcut: "Ctrl+Alt+R",
                  closeOnSelect: false,
                  onSelect: () => props.onRenameBlock?.(row.id!),
                },
              ]
            : []),
          ...(props.onEditBlockHtml &&
          row.id &&
          (htmlDraft(store.state, row.id) ||
            editableHtmlTag(store.canvas.codec, row.node) !== null) &&
          single
            ? [
                {
                  id: "edit-html",
                  label: htmlDraft(store.state, row.id)
                    ? __("BlockHtml.Visual")
                    : __("BlockHtml.Edit"),
                  onSelect: () => props.onEditBlockHtml?.(row.id!),
                },
              ]
            : []),
          ...(props.onVisibilityBlock && visibilityRows(row).length > 0
            ? [
                {
                  id: "visibility",
                  label: visibilityRows(row).every((item) =>
                    isBlockHidden(store.canvas.codec, item.node, currentViewport(state)),
                  )
                    ? __("QueryPanel.Show")
                    : __("ListView.Hide"),
                  shortcut: "Ctrl+Shift+H",
                  closeOnSelect: false,
                  onSelect: () =>
                    props.onVisibilityBlock?.(visibilityRows(row).map((item) => item.id!)),
                },
              ]
            : []),
          ...(props.onCreatePattern && view.editable && store.canvas.patterns.canCreate && createPatternSpan()
            ? [
                {
                  id: "create-pattern",
                  label: __("ListView.CreatePattern"),
                  hasPopup: "dialog" as const,
                  closeOnSelect: false,
                  onSelect: (opener?: HTMLElement, closeMenu?: () => void) => {
                    const span = createPatternSpan();
                    if (!span) return;
                    props.onCreatePattern?.({ from: span.from, to: span.to, opener, closeMenu });
                  },
                },
              ]
            : []),
        ],
      },
      { items: single ? patternActions.items(row.node, row.pos) : [] },
      ...(view.editable && can(row, removeBlocks)
        ? [
            {
              items: [
                {
                  id: "remove",
                  label: __("Common.Delete"),
                  shortcut: "Shift+Alt+Z",
                  destructive: true,
                  onSelect: () => changeListBlocks(row, "remove"),
                },
              ],
            },
          ]
        : []),
    ];
    if (blockEditingMode(state, row.pos) === "default") return groups;
    const contentCommands = isTemplatePartContentOnly(state)
      ? ["copy", "cut", "duplicate", "before", "after", "up", "down", "remove"] : ["copy", "html", "add-note"];
    return groups.map(group => ({
      ...group, items: group.items.filter(item => contentCommands.includes(item.id ?? "") && !item.disabled),
    })).filter(group => group.items.length > 0);
  };

  const dragStart = (index: number, event: DragEvent): void => {
    const row = rows[index];
    if (row?.dynamicPage) {
      event.preventDefault();
      event.stopPropagation();
      setCursor(toVisual(index));
      editDynamicPage(row);
      return;
    }
    const picked = dragSource(rows, index, selection?.rows ?? []);
    if (!canDrag(index) || !canChangeBlocks(view.state, picked.from, picked.to, "move")) {
      event.preventDefault();
      return;
    }
    // 浏览器建立原生拖动后再隐藏源行，否则 dragstart 内的重画会取消拖动。
    const doc = view.state.doc;
    dragTimer.current = window.setTimeout(() => setDrag({ source: picked, doc, store, instance }), 0);
    setDrop(null);
    setDocumentDrop(null);
    event.dataTransfer?.setData("text/plain", rows[index]?.label ?? "");
    event.dataTransfer?.setDragImage(dragGhost(), 0, 0);
    if (event.dataTransfer) event.dataTransfer.effectAllowed = "move";
  };

  const dragEnd = (): void => {
    window.clearTimeout(dragTimer.current);
    setDrag(null);
    setDrop(null);
    setDocumentDrop(null);
    setChip(null);
  };

  const draggedReferences = new Set<string>();
  if (source && instance === null)
    for (const index of source.rows) draggedReferences.add(rows[index]!.key);
  const visualSource = source && {
    ...source,
    rows: new Set(entries.flatMap((entry, index) =>
      (isActive(entry) && source.rows.has(entry.local)) ||
      (entry.reference && draggedReferences.has(entry.reference.key)) ? [index] : [])),
  };
  const depthOffset = instance === null ? 0 : (entries.find(isActive)?.reference?.depth ?? -1) + 1;
  const visualDrop = documentDrop?.visual ?? (drop && {
    ...drop,
    gapBefore: toVisual(drop.gapBefore) >= 0 ? toVisual(drop.gapBefore) :
      instance === null ? entries.length : toVisual(rows.length - 1) + 1,
    nestIn: toVisual(drop.nestIn),
    depth: drop.depth + depthOffset,
  });
  const onDragOver = (event: DragEvent): void => {
    if (event.target instanceof Element && event.target.closest("[data-page-id]")) {
      setDrop(null);
      setDocumentDrop(null);
      return;
    }
    if (!source || !visualSource) return;
    event.preventDefault();
    if (event.dataTransfer) event.dataTransfer.dropEffect = "move";
    setChip({ x: event.clientX, y: event.clientY });
    const stage = scroller.current?.querySelector<HTMLElement>(".npe-lv__stage");
    if (!stage) return;
    const box = stage.getBoundingClientRect();
    let y = event.clientY - box.top;
    if (documents) {
      const slot = Math.max(0, Math.floor(y / ROW_HEIGHT));
      const gap = visualDrop ? gapSlot(visualSource, visualDrop) : -1;
      if (slot === gap) return;
      const target = entries.filter((_, index) => !visualSource.rows.has(index))[gap >= 0 && slot > gap ? slot - 1 : slot];
      const point = { y: y - slot * ROW_HEIGHT, x: event.clientX - box.left };
      const nestsPart = target?.name && point.y >= ROW_HEIGHT / 2 &&
        (target.row.expanded || point.x > (target.row.depth + 2) * INDENT);
      if (target && (nestsPart || target.reference && !isActive(target))) {
        const cross = partDropTarget(documents, entries, target, store, source, point);
        setDocumentDrop(cross);
        setDrop(null);
        if (!cross && event.dataTransfer) event.dataTransfer.dropEffect = "none";
        return;
      }
      if (instance !== null && !isActive(target)) {
        const cross = rootDropTarget(documents.root, rootRows, entries, target, store, source, point);
        setDocumentDrop(cross);
        setDrop(null);
        if (!cross && event.dataTransfer) event.dataTransfer.dropEffect = "none";
        return;
      }
      setDocumentDrop(null);
      const localGap = drop ? gapSlot(source, drop) : -1;
      const at = target?.local ?? rows.length;
      let visible = at;
      for (const hidden of source.rows) if (hidden < at) visible--;
      if (localGap >= 0 && visible >= localGap) visible++;
      y = visible * ROW_HEIGHT + y - slot * ROW_HEIGHT;
    }
    const next = dropTarget(view.state, rows, source,
      { y, x: event.clientX - box.left - depthOffset * INDENT }, drop);
    if (next) setDrop(next);
  };

  const onDrop = (event: DragEvent): void => {
    if (!source || drag?.doc !== view.state.doc) { dragEnd(); return; }
    if (documentDrop && documents) {
      event.preventDefault();
      if (documents.transfer(store, source, documentDrop))
        props.announce?.(sprintf(__("ListView.Moved"), rows[source.first]?.title ?? __("InserterLibrary.Blocks")));
      dragEnd();
      return;
    }
    if (!drop) return;
    event.preventDefault();
    if (
      scoped &&
      (!root ||
        drop.parentPos === null ||
        drop.parentPos < root.pos ||
        drop.parentPos >= root.pos + root.node.nodeSize - 1 ||
        source.from <= root.pos ||
        source.to >= root.pos + root.node.nodeSize)
    ) {
      dragEnd();
      return;
    }
    const tr = moveTransaction(view.state, source, drop);
    if (tr) {
      if (scoped) scopedDispatch(tr);
      else view.dispatch(tr);
      props.announce?.(
        sprintf(__("ListView.Moved"), rows[source.first]?.title ?? __("InserterLibrary.Blocks")),
      );
    }
    dragEnd();
  };

  // 选中与分支（选中的区块的祖先与子孙，淡主题色底）
  const picked = new Set(selection?.rows.map(toVisual).filter(index => index >= 0) ?? []);
  const branch = new Set<number>();
  for (const index of picked) {
    let parent = entries[index]?.row.parent ?? -1;
    while (parent >= 0) {
      branch.add(parent);
      parent = entries[parent]!.row.parent;
    }
    for (let i = index + 1; i < entries.length && entries[i]!.row.depth > entries[index]!.row.depth; i++) branch.add(i);
  }

  // 很长的文档：只渲染看得见的那一段，前后各垫一行撑高
  let first = 0;
  let last = entries.length;
  if (entries.length > LONG) {
    const height = scroller.current?.clientHeight || VIEWPORT;
    first = Math.max(0, Math.floor(scrollTop / ROW_HEIGHT) - OVERSCAN);
    last = Math.min(entries.length, first + Math.ceil(height / ROW_HEIGHT) + OVERSCAN * 2);
    first = Math.min(first, cursor);
    last = Math.max(last, cursor + 1);
  }

  const slot = visualSource && visualDrop ? gapSlot(visualSource, visualDrop) : -1;

  return (
    <div
      class="npe-lv"
      ref={scroller}
      onMouseDown={event => {
        if (event.button === 2 && event.target instanceof Element &&
            event.target.closest(".npe-lv__button") && canvasPreferences(view.state).allowRightClickOverrides) {
          event.preventDefault();
        }
      }}
      onContextMenu={event => {
        if (!view.editable || !view.dom.ownerDocument.hasFocus() || !canvasPreferences(view.state).allowRightClickOverrides || !(event.target instanceof Element)) return;
        const target = event.target.closest<HTMLElement>(".npe-lv__button");
        const element = target?.closest<HTMLElement>(".npe-lv__leaf[data-row]");
        const entry = element ? entries[Number(element.dataset.row)] : null;
        if (!target || !entry || entry.row.dynamicPage || !definitionOf(entry.store.canvas.codec, entry.row.node.type)) return;
        if (isActive(entry)) {
          const row = rows[entry.local]!;
          if (rowPosition(row) === null || !menu(row).some(group => group.items.some(item => !item.disabled && (item.onSelect || item.href)))) return;
        } else if (!selectEntry(entry)) return;
        const active = target.ownerDocument.activeElement;
        const returnFocus = active instanceof HTMLElement && active !== target.ownerDocument.body &&
          !active.closest(".npe-c-popover, [inert], [hidden]") ? active : target;
        setContext({ request: { left: event.clientX, top: event.clientY, returnFocus }, key: entry.row.key });
        event.preventDefault();
      }}
      onScroll={(event) => setScrollTop(event.currentTarget.scrollTop)}
      onDragOver={onDragOver}
      onDrop={onDrop}
    >
      {context && (() => {
        const entry = entries.find(item => item.row.key === context.key);
        const row = entry && isActive(entry) ? rows[entry.local] : null;
        return row && !row.dynamicPage && rowPosition(row) !== null ? <ContextMenu request={context.request} groups={menu(row)} label={__("MoreMenu.Options")} onClose={() => setContext(null)} /> : null;
      })()}
      <div class="npe-lv__stage">
        <table
          class={`npe-lv__tree ${source ? "is-dragging" : ""}`}
          role="treegrid"
          aria-label={__("ListView.BlockNavigationStructure")}
          tabIndex={-1}
          onKeyDown={onKeyDown}
        >
          <tbody>
            {first > 0 && (
              <tr aria-hidden="true" style={`height: ${first * ROW_HEIGHT}px`}>
                <td colSpan={2} />
              </tr>
            )}
            {entries.slice(first, last).map((entry, offset) => {
              const index = first + offset;
              const { row, store: owner, local } = entry;
              const current = isActive(entry);
              const ownerState = owner.state;
              const lock = lockAt(ownerState, row.pos);
              const explicitLock = row.node.attrs.lock?.move === true || row.node.attrs.lock?.remove === true ||
                templateLockFor(ownerState, row.parentPos) !== false;
              return (
                <Row
                  key={row.key}
                  row={row}
                  activateOnMenuOpen={!scoped && !current}
                  index={index}
                  flags={{
                    editingDisabled: blockEditingMode(ownerState, row.pos) === "disabled",
                    selected: picked.has(index),
                    branch: branch.has(index),
                    first: picked.has(index) && !picked.has(index - 1),
                    last: picked.has(index) && !picked.has(index + 1),
                    dragging: visualSource?.rows.has(index) ?? false,
                    nesting: visualDrop?.nestIn === index,
                    displace: visualSource ? displacement(visualSource, visualDrop, index) : 0,
                    focused: index === cursor,
                    locked: row.dynamicPage ? !current || !canDrag(local) :
                      isTemplatePartContentOnly(ownerState) ? explicitLock : lock.move || lock.remove,
                    hidden: isBlockHidden(owner.canvas.codec, row.node, currentViewport(ownerState)),
                    draggable: current && canDrag(local),
                  }}
                  actions={{
                    select,
                    toggle: () => setOpen(entry, !row.expanded),
                    menu: () => current ? menu(rows[local]!) : [],
                    hover: (pos) => {
                      if (current) highlightBlock(view, pos);
                      else highlightBlock(documentStore.canvas.view, pos === null ? null : entry.reference?.pos ?? pos);
                    },
                    dragStart: (_, event) => { if (current) dragStart(local, event); },
                    dragEnd,
                  }}
                />
              );
            })}
            {last < entries.length && (
              <tr aria-hidden="true" style={`height: ${(entries.length - last) * ROW_HEIGHT}px`}>
                <td colSpan={2} />
              </tr>
            )}
          </tbody>
        </table>
        {scoped
          ? (root?.node.type.name === "core_list" || accordion) && (
              <div class="npe-lv__appender">
                <button
                  type="button"
                  class="npe-lv__append"
                  aria-label={accordion ? __("Finite.ItemAdd") : __("ListView.AddListItem")}
                  disabled={!appendItem(state)}
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => {
                    if (appendItem(view.state, scopedDispatch))
                      props.announce?.(sprintf(__("InserterLibrary.Inserted"), accordion ? __("Finite.AccordionItem") : __("Main.ListItem")));
                  }}
                >
                  <WpIcon name="plus" size={24} />
                </button>
              </div>
            )
          : props.onBrowseAll && canInsertChildren(state, null) && (
              <div class="npe-lv__appender">
                <button
                  ref={appender}
                  type="button"
                  class="npe-lv__append"
                  aria-label={__("ListView.AddBlock")}
                  aria-haspopup="dialog"
                  aria-expanded={quickOpen}
                  onMouseDown={(event) => event.preventDefault()}
                  onClick={() => setQuickOpen((open) => !open)}
                >
                  <WpIcon name="plus" size={24} />
                </button>
                {quickOpen && (
                  <QuickInserter
                    store={store}
                    at={state.doc.content.size}
                    anchor={appender.current}
                    onClose={() => setQuickOpen(false)}
                    onBrowseAll={() => {
                      setQuickOpen(false);
                      props.onBrowseAll?.(view.state.doc.content.size);
                    }}
                    announce={(text) => props.announce?.(text)}
                  />
                )}
              </div>
            )}
        {slot >= 0 && visualDrop && (
          <div
            class={`npe-lv__drop ${visualDrop.nestIn >= 0 ? "is-preview" : ""}`}
            aria-hidden="true"
            style={`top: ${slot * ROW_HEIGHT - (visualDrop.nestIn >= 0 ? 0 : 2)}px; left: ${
              visualDrop.depth * INDENT
            }px; right: 0`}
          />
        )}
      </div>
      {chip && source && (
        <div
          class="npe-lv__chip"
          aria-hidden="true"
          style={`top: ${chip.y + 12}px; left: ${chip.x + 12}px`}
        >
          <WpIcon name={rows[source.first]?.icon ?? "block-default"} />
          {rows[source.first]?.label ?? ""}
        </div>
      )}
      {pageEdit && (
        <PageListConvertModal store={store} node={pageEdit.node} onClose={closePageEdit} />
      )}
      {patternActions.dialog}
      {rows.length === 0 && <p class="npe-lv__empty">{__("ListView.NoBlocksYet")}</p>}
    </div>
  );
}
