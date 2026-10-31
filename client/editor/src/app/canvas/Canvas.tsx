/**
 * 画布区（照 WordPress 的 editor-visual-editor）：白底、可滚动；设备预览为平板 / 手机时画布收窄居中、四周灰底。
 * 画布根 .npe-canvas（主题样式表的作用域）里先是标题、再是 ProseMirror 文档；浮层（区块工具栏、区块间插入点、
 * 缺省追加器、斜杠菜单、创建样板对话框）定位在 .npe-body 里，随画布一起滚。正在打字时给 .npe-body 挂 is-typing。
 * 代码编辑器模式下画布藏起来（不卸载，撤销历史还在），换成代码编辑器。
 */
import { createPortal } from "preact";
import { useEffect, useLayoutEffect, useMemo, useState } from "preact/hooks";
import { GapInserter } from "../../inserter/GapInserter";
import { SlashMenu } from "../../inserter/SlashMenu";
import { CreatePatternDialog } from "../../patterns/CreatePatternDialog";
import { BlockTools } from "../../toolbar/BlockTools";
import { DefaultAppender } from "../../toolbar/DefaultAppender";
import { isTypingTransaction } from "../../ui/typing";
import { useApp } from "../services";
import { useUi } from "../ui";
import { CodeEditor } from "./CodeEditor";
import { PostTitle } from "./PostTitle";

export interface CanvasProps {
  /** createCanvas 起好视图的那个元素（.npe-canvas）。 */
  readonly canvasHost: HTMLElement;
}

/** 画布区。 */
export function Canvas({ canvasHost }: CanvasProps) {
  const app = useApp();
  const ui = useUi(app.ui);
  const { store, announce } = app;
  const { view } = store.canvas;
  const [body, setBody] = useState<HTMLDivElement | null>(null);
  const [active, setActive] = useState(false);
  const [typing, setTyping] = useState(false);
  const [linkRequest, setLinkRequest] = useState(0);
  const [creating, setCreating] = useState<{ readonly from: number; readonly to: number } | null>(
    null,
  );
  const hasTitle = app.data.type.supports.includes("title");

  // 标题挂在画布根里、文档前面（主题的 h1 样式在 .npe-canvas 作用域里才管得到）
  const titleHost = useMemo(() => {
    const host = document.createElement("div");
    host.className = "npe-app__title";
    return host;
  }, []);
  useLayoutEffect(() => {
    if (!body) return;
    if (!body.contains(canvasHost)) body.insertBefore(canvasHost, body.firstChild);
    if (hasTitle && !canvasHost.contains(titleHost))
      canvasHost.insertBefore(titleHost, canvasHost.firstChild);
    return () => titleHost.remove();
  }, [body, canvasHost, titleHost, hasTitle]);

  // 焦点在画布里才显示浮层；正在打字时收起区块工具栏，鼠标动一下或移光标再出来
  useEffect(() => {
    if (!body) return;
    const update = () => {
      const focused = document.activeElement;
      if (focused === null || titleHost.contains(focused)) {
        setActive(false);
        return;
      }
      // 工具栏自己开的菜单与浮层画在外壳最外层的 .npe-app__popovers 里：焦点进去了也还算在画布上
      const inPopover = focused.closest(".npe-app__popovers") !== null;
      setActive(body.contains(focused) || inPopover);
    };
    const onFocusOut = () => queueMicrotask(update);
    body.addEventListener("focusin", update);
    body.addEventListener("focusout", onFocusOut);
    document.addEventListener("focusin", update);
    const onMove = () => setTyping(false);
    body.addEventListener("mousemove", onMove);
    const unsubscribe = store.subscribe((transaction) => {
      if (!transaction) return;
      if (isTypingTransaction(transaction)) setTyping(true);
      else if (transaction.docChanged || transaction.selectionSet) setTyping(false);
    });
    update();
    return () => {
      body.removeEventListener("focusin", update);
      body.removeEventListener("focusout", onFocusOut);
      document.removeEventListener("focusin", update);
      body.removeEventListener("mousemove", onMove);
      unsubscribe();
    };
  }, [body, store, view, titleHost]);

  // 画布里的 Ctrl K 是链接（不让后台的命令面板也打开）；Esc 收起打字状态
  useEffect(() => {
    if (!body) return;
    const onKey = (event: KeyboardEvent) => {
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
        setLinkRequest((n) => n + 1);
        return;
      }
      if (event.key === "Escape") setTyping(false);
    };
    body.addEventListener("keydown", onKey, true);
    return () => body.removeEventListener("keydown", onKey, true);
  }, [body, view]);

  return (
    <div class={`npe-app__canvas is-device-${ui.device}`} role="region" aria-label="编辑器画布">
      {ui.mode === "code" && <CodeEditor />}
      <div
        class={`npe-app__frame npe-body ${typing ? "is-typing" : ""}`}
        ref={setBody}
        hidden={ui.mode === "code"}
      >
        {hasTitle && createPortal(<PostTitle />, titleHost)}
        {active && !typing && (
          <BlockTools
            store={store}
            container={body}
            announce={announce}
            onCreatePattern={setCreating}
            linkRequest={linkRequest}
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
        <GapInserter
          store={store}
          container={body}
          announce={announce}
          onBrowseAll={(at) => app.ui.set({ secondary: "inserter", insertAt: at })}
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
      </div>
    </div>
  );
}
