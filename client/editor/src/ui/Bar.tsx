/**
 * 编辑器工具条（E1 顶部那一行）：插入、撤销 / 重做、列表视图、字数与块数、更多（快捷键）。
 * 检查器的开关第 6 周加。按钮 mousedown 不抢画布焦点。
 */
import { redo, redoDepth, undo, undoDepth } from "prosemirror-history";
import { useRef } from "preact/hooks";
import { Icon } from "./icon";
import { DropMenu } from "./menu";
import { useEditorState, type EditorStore } from "./store";
import { countWords } from "./words";

export interface BarProps {
  readonly store: EditorStore;
  readonly inserterOpen: boolean;
  /** 点「插入」：参数是按钮元素（算面板位置用）。 */
  readonly onInsert: (button: HTMLElement) => void;
  readonly listViewOpen: boolean;
  readonly onToggleListView: () => void;
  readonly onShortcuts: () => void;
  /** 没有检查器宿主（验证页）时不画开关。 */
  readonly inspectorOpen?: boolean | undefined;
  readonly onToggleInspector?: (() => void) | undefined;
  readonly announce?: ((text: string) => void) | undefined;
}

/** 工具条。 */
export function Bar(props: BarProps) {
  const state = useEditorState(props.store);
  const { view } = props.store.canvas;
  const insertButton = useRef<HTMLButtonElement>(null);
  const words = countWords(state.doc.textContent);
  const run = (command: typeof undo, said: string) => {
    if (!command(view.state, view.dispatch)) return;
    view.focus();
    props.announce?.(said);
  };
  return (
    <div class="npe-bar" role="toolbar" aria-label="编辑器">
      <button
        ref={insertButton}
        type="button"
        class="np-btn np-btn--sm np-btn--primary"
        aria-haspopup="dialog"
        aria-expanded={props.inserterOpen}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => insertButton.current && props.onInsert(insertButton.current)}
      >
        <Icon name="plus" />
        插入
      </button>
      <span class="npe-bar__sep" />
      <button
        type="button"
        class="np-icon-btn"
        aria-label="撤销"
        title="撤销"
        disabled={undoDepth(state) === 0}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => run(undo, "已撤销")}
      >
        <Icon name="undo" size={18} />
      </button>
      <button
        type="button"
        class="np-icon-btn"
        aria-label="重做"
        title="重做"
        disabled={redoDepth(state) === 0}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => run(redo, "已重做")}
      >
        <Icon name="redo" size={18} />
      </button>
      <span class="npe-bar__sep" />
      <button
        type="button"
        class="np-icon-btn"
        aria-label="列表视图"
        title="列表视图"
        aria-pressed={props.listViewOpen}
        onMouseDown={(event) => event.preventDefault()}
        onClick={props.onToggleListView}
      >
        <Icon name="list" size={18} />
      </button>
      <span class="npe-bar__stats np-text-sm np-muted">
        {words.toLocaleString("zh-CN")} 字 · {state.doc.childCount} 个区块
      </span>
      <span class="npe-bar__sep" />
      {props.onToggleInspector && (
        <button
          type="button"
          class="np-icon-btn"
          aria-label="检查器"
          title="检查器"
          aria-pressed={props.inspectorOpen === true}
          onMouseDown={(event) => event.preventDefault()}
          onClick={props.onToggleInspector}
        >
          <Icon name="panel" size={18} />
        </button>
      )}
      <DropMenu
        label="更多"
        icon="more-v"
        buttonClass="np-icon-btn"
        align="end"
        items={[
          { id: "shortcuts", label: "快捷键", kbd: "Shift Alt H", onSelect: props.onShortcuts },
        ]}
        onClose={() => view.focus()}
      />
    </div>
  );
}
