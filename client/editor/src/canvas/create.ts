/**
 * 画布：在一个元素里起 ProseMirror 视图。第 1 周只有内核——schema、序列化、历史、键盘、输入规则、拖放、块级抓手；
 * 插入器 / 列表视图 / 工具栏 / 检查器第 5、6 周加。
 */
import type { BlockTree } from "@netpress/editor-sdk";
import {
  baseKeymap,
  chainCommands,
  exitCode,
  joinBackward,
  selectNodeBackward,
  setBlockType,
  toggleMark,
} from "prosemirror-commands";
import { dropCursor } from "prosemirror-dropcursor";
import { gapCursor } from "prosemirror-gapcursor";
import { history, redo, undo } from "prosemirror-history";
import {
  type InputRule,
  inputRules,
  textblockTypeInputRule,
  wrappingInputRule,
} from "prosemirror-inputrules";
import { keymap } from "prosemirror-keymap";
import type { Schema } from "prosemirror-model";
import { liftListItem, sinkListItem, splitListItem, wrapInList } from "prosemirror-schema-list";
import {
  EditorState,
  NodeSelection,
  Plugin,
  TextSelection,
  type Command,
  type Transaction,
} from "prosemirror-state";
import { Decoration, DecorationSet, EditorView } from "prosemirror-view";
import { nullMediaService, type MediaService } from "../media/service";
import { nullPatternService, type PatternService } from "../patterns/service";
import { indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema, canvasKind, nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import { createCodec, docToTree, treeToDoc, type Codec } from "../serialize/json";
import {
  blockRange,
  duplicateBlocks,
  extendBlockSelection,
  insertParagraph,
  moveBlocks,
} from "./blocks";
import { splitHeadingToParagraph, toggleTopLevelBlockSelection } from "./commands";
import { clearFormats } from "./marks";
import { decorationsPlugin } from "./decorations";
import { filesPlugin } from "./files";
import { tableKeymap } from "./table";
import { createNodeViews, type PluginSupport } from "./views";
import { createPastePlugin } from "../paste";
import { buildCatalog, pushRecent, searchCatalog } from "../inserter/catalog";
import { slashPlugin, type SlashOptions } from "../inserter/slash";
import { iconSvg } from "../ui/icon";

/** 起画布的参数。 */
export interface CanvasOptions {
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
}

/** 画布句柄。 */
export interface Canvas {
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
  destroy(): void;
}

/** 块级抓手：每个顶层区块前放一个可拖的把手，按下即把该区块选成节点选区，浏览器原生拖拽随之移动它。 */
function handlesPlugin(): Plugin {
  return new Plugin({
    props: {
      decorations(state) {
        const decorations: Decoration[] = [];
        state.doc.forEach((node, offset) => {
          // 原子（分隔线、图片、插件区块）没有内容位置可放把手，它们本身就是 draggable，直接拖
          if (node.isLeaf) return;
          decorations.push(
            Decoration.widget(
              offset + 1,
              (view) => {
                const handle = document.createElement("span");
                handle.className = "npe-handle";
                handle.setAttribute("contenteditable", "false");
                handle.setAttribute("draggable", "true");
                handle.setAttribute("aria-hidden", "true");
                handle.title = "拖动";
                handle.appendChild(iconSvg("grip"));
                // 按下把手：把区块选成节点选区；不 preventDefault，否则浏览器不会从把手开始原生拖拽；
                // dragstart 时 ProseMirror 用当前的节点选区作为被拖的内容
                handle.addEventListener("mousedown", () => {
                  const pos = view.posAtDOM(handle, 0) - 1;
                  const selection = NodeSelection.create(view.state.doc, pos);
                  view.dispatch(view.state.tr.setSelection(selection));
                });
                return handle;
              },
              { side: -1, key: `handle-${node.attrs.id ?? offset}`, ignoreSelection: true },
            ),
          );
        });
        return DecorationSet.create(state.doc, decorations);
      },
    },
  });
}

/** 新插入的区块没有 id：每个事务后给缺 id 的节点补上（复制粘贴出来的重复 id 也换掉）。 */
export function idsPlugin(): Plugin {
  return new Plugin({
    appendTransaction(transactions, _old, state) {
      if (!transactions.some((tr) => tr.docChanged)) return null;
      const seen = new Set<string>();
      let tr: Transaction | null = null;
      state.doc.descendants((node, pos) => {
        if (!node.isBlock || node.type.name === "doc" || !("id" in node.attrs)) return true;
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
      return tr;
    },
  });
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
        announce(moved ? "已移动" : "已放下");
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
          if (next > 1) announce(`已选 ${next} 个区块`);
        },
      };
    },
  });
}

function buildKeymap(schema: Schema, announce: (text: string) => void) {
  const paragraph = schema.nodes[nodeName("core/paragraph")]!;
  const heading = schema.nodes[nodeName("core/heading")];
  const listItem = schema.nodes[nodeName("core/list-item")];
  // 命令成了就说一句（键盘走的这条路上没有按钮可看）
  const said =
    (command: Command, text: string): Command =>
    (state, dispatch, view) => {
      if (!command(state, dispatch, view)) return false;
      if (dispatch) announce(text);
      return true;
    };
  const bindings: Record<
    string,
    (state: EditorState, dispatch?: (tr: Transaction) => void, view?: EditorView) => boolean
  > = {
    "Mod-z": said(undo, "已撤销"),
    "Shift-Mod-z": said(redo, "已重做"),
    "Mod-y": said(redo, "已重做"),
    "Mod-b": toggleMark(schema.marks.strong!),
    "Mod-i": toggleMark(schema.marks.em!),
    "Mod-u": toggleMark(schema.marks.underline!),
    "Mod-e": toggleMark(schema.marks.code!),
    "Mod-\\": clearFormats,
    "Shift-Mod-0": setBlockType(paragraph),
    Backspace: chainCommands(joinBackward, selectNodeBackward),
  };
  bindings.Escape = toggleTopLevelBlockSelection();
  bindings.Enter = chainCommands(exitCaption(schema), splitHeadingToParagraph(schema));
  // 区块级（E7）：移动、重复、前后插入、整块多选
  bindings["Ctrl-Alt-ArrowUp"] = said(moveBlocks(-1), "已上移");
  bindings["Ctrl-Alt-ArrowDown"] = said(moveBlocks(1), "已下移");
  bindings["Shift-Mod-d"] = said(duplicateBlocks, "已重复一份");
  bindings["Ctrl-Alt-t"] = said(insertParagraph("before"), "已插入段落");
  bindings["Ctrl-Alt-y"] = said(insertParagraph("after"), "已插入段落");
  bindings["Shift-ArrowUp"] = extendBlockSelection(-1);
  bindings["Shift-ArrowDown"] = extendBlockSelection(1);
  if (listItem) {
    bindings.Enter = chainCommands(
      exitCaption(schema),
      splitListItem(listItem),
      splitHeadingToParagraph(schema),
    );
    bindings.Tab = sinkListItem(listItem);
    bindings["Shift-Tab"] = liftListItem(listItem);
  }
  if (heading) {
    for (let level = 1; level <= 6; level++)
      bindings[`Shift-Mod-${level}`] = setBlockType(heading, { level });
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
    rules.push(
      textblockTypeInputRule(/^(#{1,6})\s$/, heading, (match) => ({ level: match[1]!.length })),
    );
  if (list) {
    rules.push(wrappingInputRule(/^\s*([-*])\s$/, list, { ordered: false }));
    rules.push(
      wrappingInputRule(
        /^(\d+)\.\s$/,
        list,
        (match) => ({ ordered: true, start: Number(match[1]) }),
        (match, node) => node.childCount + (node.attrs.start as number) === Number(match[1]),
      ),
    );
  }
  if (quote) rules.push(wrappingInputRule(/^\s*>\s$/, quote));
  if (code) rules.push(textblockTypeInputRule(/^```$/, code));
  return inputRules({ rules });
}

/** 在元素里起画布。 */
export function createCanvas(element: HTMLElement, options: CanvasOptions): Canvas {
  const schema = buildSchema(options.definitions);
  const codec = createCodec(schema, indexDefinitions(options.definitions));
  const catalog = buildCatalog(options.definitions);
  const slash: SlashOptions = {
    codec,
    search: (query) => searchCatalog(catalog, query),
    onInsert: (key) => void pushRecent(key),
  };
  const media = options.media ?? nullMediaService;
  const patterns = options.patterns ?? nullPatternService;
  const announce = options.announce ?? (() => {});
  const events = new EventTarget();
  const plugins = () => [
    // 斜杠菜单先于键位：开着菜单时回车 / 方向键归它
    slashPlugin(slash),
    buildInputRules(schema),
    // 表格里的 Tab / Enter 先于通用键位
    tableKeymap(),
    buildKeymap(schema, announce),
    keymap(baseKeymap),
    history({ newGroupDelay: 500 }),
    dropCursor({ class: "npe-dropcursor", width: 2 }),
    gapCursor(),
    handlesPlugin(),
    idsPlugin(),
    decorationsPlugin(),
    // 文件先于文本粘贴：剪贴板里有图就上传
    filesPlugin({ media, announce }),
    createPastePlugin(codec, announce),
    announcePlugin(announce),
  ];
  const state = EditorState.create({ doc: treeToDoc(codec, options.tree), plugins: plugins() });
  element.classList.add("npe-canvas");
  const view = new EditorView(element, {
    state,
    nodeViews: createNodeViews(
      { media, announce, events, plugins: options.plugins, patterns },
      codec,
      options.definitions,
    ),
    attributes: {
      class: "npe-doc",
      role: "textbox",
      "aria-multiline": "true",
      "aria-label": "正文",
    },
    dispatchTransaction(transaction) {
      const next = view.state.apply(transaction);
      view.updateState(next);
      options.onTransaction?.(transaction);
      if (transaction.docChanged) emitChange();
    },
  });
  // 输入法合成期间 ProseMirror 把候选文字镜像进文档：这时不往外发，合成结束再发一次
  let changePending = false;
  const emitChange = () => {
    if (!options.onChange) return;
    if (view.composing) {
      changePending = true;
      return;
    }
    changePending = false;
    options.onChange(docToTree(codec, view.state.doc));
  };
  view.dom.addEventListener("compositionend", () => {
    if (changePending) queueMicrotask(emitChange);
  });
  return {
    view,
    schema,
    codec,
    slash,
    media,
    events,
    plugins: options.plugins ?? null,
    patterns,
    getTree: () => docToTree(codec, view.state.doc),
    setTree(tree) {
      view.updateState(EditorState.create({ doc: treeToDoc(codec, tree), plugins: plugins() }));
    },
    destroy() {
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
