/**
 * 编辑器外壳：工具条 + 画布 + 浮层（区块工具栏、行内格式工具栏、插入器、斜杠菜单、区块间插入点、列表视图）。
 * 画布本身是 ProseMirror 的 DOM，这里只把它挂进来；浮层都定位在 .npe-body 里。
 */
import { createPortal } from "preact";
import { useEffect, useRef, useState } from "preact/hooks";
import { Inspector } from "../inspector/Inspector";
import { GapInserter } from "../inserter/GapInserter";
import { Inserter } from "../inserter/Inserter";
import { SlashMenu } from "../inserter/SlashMenu";
import { ListView } from "../list-view/ListView";
import { CreatePatternDialog } from "../patterns/CreatePatternDialog";
import { BlockToolbar } from "../toolbar/BlockToolbar";
import { InlineToolbar } from "../toolbar/InlineToolbar";
import { Bar } from "./Bar";
import { px } from "./position";
import type { EditorStore } from "./store";
import { isTypingTransaction } from "./typing";
import "./shell.css";

export interface EditorShellProps {
  readonly store: EditorStore;
  /** 画布所在的元素（createCanvas 已经在里面起了视图）。 */
  readonly canvasHost: HTMLElement;
  /** 编辑器根元素（焦点在不在里面决定浮层显不显示）。 */
  readonly root: HTMLElement;
  readonly announce: (text: string) => void;
  /** 检查器放哪（宿主页面右栏的元素）；没有就不画。 */
  readonly inspectorHost?: HTMLElement | null | undefined;
}

/** 检查器开关记在 localStorage。 */
const INSPECTOR_KEY = "npe.inspector.open";

function readInspectorOpen(): boolean {
  try {
    return localStorage.getItem(INSPECTOR_KEY) !== "0";
  } catch {
    return true;
  }
}

interface InserterRequest {
  readonly at?: number;
  readonly anchor: { readonly top: number; readonly left: number };
}

/** 列表视图面板宽（E4）+ 间距：左边放得下就浮在画布左侧，否则盖在画布左上。 */
const LIST_VIEW_WIDTH = 340;

/** 外壳。 */
export function EditorShell({
  store,
  canvasHost,
  root,
  announce,
  inspectorHost,
}: EditorShellProps) {
  const body = useRef<HTMLDivElement>(null);
  const [bodyEl, setBodyEl] = useState<HTMLDivElement | null>(null);
  const [inserter, setInserter] = useState<InserterRequest | null>(null);
  const [listView, setListView] = useState(false);
  const [inspectorOpen, setInspectorOpen] = useState(readInspectorOpen);
  const [active, setActive] = useState(false);
  const [typing, setTyping] = useState(false);
  const [linkRequest, setLinkRequest] = useState(0);
  // 「创建样板」对话框挂在外壳上：区块工具栏随焦点进出会卸掉（点对话框里的按钮那一下焦点短暂离开编辑器），挂在它里面会被一起卸掉
  const [creating, setCreating] = useState<{ readonly from: number; readonly to: number } | null>(
    null,
  );
  const { view } = store.canvas;

  // 画布 DOM 挂进 body
  useEffect(() => {
    const el = body.current;
    if (!el) return;
    if (!el.contains(canvasHost)) el.insertBefore(canvasHost, el.firstChild);
    setBodyEl(el);
  }, [canvasHost]);

  // 焦点在编辑器里才显示浮层；正在打字时收起区块工具栏，鼠标动一下或移光标再出来
  useEffect(() => {
    const update = () => setActive(root.contains(document.activeElement));
    const onFocusOut = () => queueMicrotask(update);
    root.addEventListener("focusin", update);
    root.addEventListener("focusout", onFocusOut);
    const onMove = () => setTyping(false);
    root.addEventListener("mousemove", onMove);
    const unsubscribe = store.subscribe((transaction) => {
      if (!transaction) return;
      if (isTypingTransaction(transaction)) setTyping(true);
      else if (transaction.docChanged || transaction.selectionSet) setTyping(false);
    });
    update();
    return () => {
      root.removeEventListener("focusin", update);
      root.removeEventListener("focusout", onFocusOut);
      root.removeEventListener("mousemove", onMove);
      unsubscribe();
    };
  }, [root, store]);

  // 外壳层的快捷键：列表视图 Shift Alt O、链接 Ctrl K
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const mod = event.ctrlKey || event.metaKey;
      if (event.shiftKey && event.altKey && !mod) {
        if (event.code === "KeyO") {
          event.preventDefault();
          setListView((open) => !open);
          return;
        }
      }
      if (mod && !event.shiftKey && !event.altKey && event.key.toLowerCase() === "k") {
        // 画布里的 Ctrl K 是链接，不让后台的命令面板也打开
        if (view.dom.contains(document.activeElement)) {
          event.preventDefault();
          event.stopPropagation();
          setLinkRequest((n) => n + 1);
        }
        return;
      }
      if (event.key === "Escape") setTyping(false);
    };
    root.addEventListener("keydown", onKey, true);
    return () => root.removeEventListener("keydown", onKey, true);
  }, [root, view]);

  const openInserterFromBar = (button: HTMLElement) => {
    if (inserter) {
      setInserter(null);
      return;
    }
    const base = body.current?.getBoundingClientRect();
    const rect = button.getBoundingClientRect();
    setInserter({ anchor: { top: 4, left: base ? rect.left - base.left : 0 } });
  };
  const closeInserter = () => setInserter(null);
  const toggleListView = () => setListView((open) => !open);
  const toggleInspector = () => {
    setInspectorOpen((open) => {
      try {
        localStorage.setItem(INSPECTOR_KEY, open ? "0" : "1");
      } catch {
        // 记不住就算了
      }
      return !open;
    });
  };
  const closeListView = () => {
    setListView(false);
    view.focus();
  };

  let listViewLeft = 8;
  if (listView && body.current && body.current.getBoundingClientRect().left >= LIST_VIEW_WIDTH + 20)
    listViewLeft = -(LIST_VIEW_WIDTH + 12);

  return (
    <>
      <Bar
        store={store}
        inserterOpen={inserter !== null}
        onInsert={openInserterFromBar}
        listViewOpen={listView}
        onToggleListView={toggleListView}
        inspectorOpen={inspectorHost ? inspectorOpen : undefined}
        onToggleInspector={inspectorHost ? toggleInspector : undefined}
        announce={announce}
      />
      <div class="npe-body" ref={body}>
        {active && !typing && (
          <BlockToolbar
            store={store}
            container={bodyEl}
            announce={announce}
            onCreatePattern={setCreating}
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
        {active && (
          <InlineToolbar
            store={store}
            container={bodyEl}
            linkRequest={linkRequest}
            announce={announce}
          />
        )}
        <GapInserter
          store={store}
          container={bodyEl}
          onOpen={(at, anchor) => setInserter({ at, anchor })}
        />
        <SlashMenu
          store={store}
          container={bodyEl}
          options={store.canvas.slash}
          announce={announce}
        />
        {inserter && (
          <Inserter
            store={store}
            at={inserter.at}
            anchor={inserter.anchor}
            container={bodyEl}
            onClose={closeInserter}
            announce={announce}
          />
        )}
        {listView && (
          <div class="npe-lv-host" style={{ left: px(listViewLeft) }}>
            <ListView store={store} onClose={closeListView} announce={announce} />
          </div>
        )}
      </div>
      {inspectorHost &&
        inspectorOpen &&
        createPortal(<Inspector store={store} announce={announce} />, inspectorHost)}
    </>
  );
}
