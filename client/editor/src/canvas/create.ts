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
import { EditorState, NodeSelection, Plugin, type Transaction } from "prosemirror-state";
import { Decoration, DecorationSet, EditorView } from "prosemirror-view";
import { indexDefinitions, type BlockDefinition } from "../schema/definitions";
import { buildSchema, nodeName } from "../schema/schema";
import { newId } from "../serialize/ids";
import { createCodec, docToTree, treeToDoc, type Codec } from "../serialize/json";
import { splitHeadingToParagraph, toggleTopLevelBlockSelection } from "./commands";
import { decorationsPlugin } from "./decorations";
import { createPastePlugin } from "../paste";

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
}

/** 画布句柄。 */
export interface Canvas {
  readonly view: EditorView;
  readonly schema: Schema;
  readonly codec: Codec;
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
function idsPlugin(): Plugin {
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

function buildKeymap(schema: Schema) {
  const paragraph = schema.nodes[nodeName("core/paragraph")]!;
  const heading = schema.nodes[nodeName("core/heading")];
  const listItem = schema.nodes[nodeName("core/list-item")];
  const bindings: Record<
    string,
    (state: EditorState, dispatch?: (tr: Transaction) => void, view?: EditorView) => boolean
  > = {
    "Mod-z": undo,
    "Shift-Mod-z": redo,
    "Mod-y": redo,
    "Mod-b": toggleMark(schema.marks.strong!),
    "Mod-i": toggleMark(schema.marks.em!),
    "Mod-u": toggleMark(schema.marks.underline!),
    "Mod-e": toggleMark(schema.marks.code!),
    "Shift-Mod-0": setBlockType(paragraph),
    Backspace: chainCommands(joinBackward, selectNodeBackward),
  };
  bindings.Escape = toggleTopLevelBlockSelection();
  bindings.Enter = splitHeadingToParagraph(schema);
  if (listItem) {
    bindings.Enter = chainCommands(splitListItem(listItem), splitHeadingToParagraph(schema));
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
  const plugins = () => [
    buildInputRules(schema),
    buildKeymap(schema),
    keymap(baseKeymap),
    history({ newGroupDelay: 500 }),
    dropCursor({ class: "npe-dropcursor", width: 2 }),
    gapCursor(),
    handlesPlugin(),
    idsPlugin(),
    decorationsPlugin(),
    createPastePlugin(codec),
  ];
  const state = EditorState.create({ doc: treeToDoc(codec, options.tree), plugins: plugins() });
  element.classList.add("npe-canvas");
  const view = new EditorView(element, {
    state,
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
