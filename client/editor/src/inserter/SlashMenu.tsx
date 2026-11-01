/**
 * 斜杠菜单的画法（照 WordPress 的 components-autocomplete + block-editor-autocompleters__block）：
 * 当前行下面一个最小 200 宽的小浮层，内边距 8；每项 36 高、图标 + 名称，当前项主题色底白字、圆角 2。
 * 状态与按键（↑↓ 选、回车插入、Esc 关掉）在 slash.ts 的插件里。
 */
import { sprintf, __, WpIcon } from "@netpress/editor-sdk";
import { clampLeft, px, rangeRect } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import { blockIcon } from "./catalog";
import { insertFromSlash, slashItems, slashKey, type SlashOptions } from "./slash";
import "./inserter.css";

/** 浮层最小宽度（WP 的 components-autocomplete__popover）。 */
const WIDTH = 200;

export interface SlashMenuProps {
  readonly store: EditorStore;
  readonly container: HTMLElement | null;
  readonly options: SlashOptions;
  readonly announce: (text: string) => void;
}

/** 斜杠菜单。 */
export function SlashMenu({ store, container, options, announce }: SlashMenuProps) {
  const state = useEditorState(store);
  const slash = slashKey.getState(state);
  if (!slash?.active) return null;
  const { view } = store.canvas;
  const { items } = slashItems(options, state);
  const rect = container
    ? rangeRect(view, slash.from, slash.to, container)
    : { top: 0, left: 0, width: 0, height: 0 };
  const top = rect.top + rect.height + 8;
  const left = clampLeft(rect.left - 8, WIDTH, container ? container.clientWidth : WIDTH + 8);
  const pick = (index: number) => {
    const item = items[index];
    if (item && insertFromSlash(view, options, item)) {
      announce(sprintf(__("InserterLibrary.Inserted"), item.title));
      view.focus();
    }
  };
  return (
    <div
      class="npe-slash"
      role="listbox"
      aria-label={__("SlashMenu.InsertBlock")}
      style={{ top: px(top), left: px(left) }}
    >
      {items.length === 0 ? (
        <div class="npe-slash__none">{sprintf(__("QuickInserter.NoBlockNamed"), slash.query)}</div>
      ) : (
        items.map((item, index) => (
          <div
            class={`npe-slash__item ${index === slash.index ? "is-current" : ""}`}
            role="option"
            aria-selected={index === slash.index}
            key={item.key}
            title={item.description ?? undefined}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => pick(index)}
          >
            <span class="npe-slash__icon" aria-hidden="true">
              <WpIcon name={blockIcon(item.icon)} />
            </span>
            <span class="npe-slash__text">{item.title}</span>
          </div>
        ))
      )}
    </div>
  );
}
