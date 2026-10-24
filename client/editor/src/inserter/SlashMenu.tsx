/**
 * 斜杠菜单的画法（E2）：列表框浮在当前行下方，最多 8 项，当前项带 ↵；页脚是键位提示；超过 8 项提示继续输入。
 * 状态与按键在 slash.ts 的插件里。
 */
import { useEditorState, type EditorStore } from "../ui/store";
import { Icon } from "../ui/icon";
import { clampLeft, px, rangeRect } from "../ui/position";
import { isPluginBlock } from "./catalog";
import { insertFromSlash, slashItems, slashKey, SLASH_LIMIT, type SlashOptions } from "./slash";
import "./inserter.css";

const WIDTH = 300;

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
  const { items, total } = slashItems(options, state);
  const rect = container
    ? rangeRect(view, slash.from, slash.to, container)
    : { top: 0, left: 0, width: 0, height: 0 };
  const top = rect.top + rect.height + 6;
  const left = clampLeft(rect.left - 4, WIDTH, container ? container.clientWidth : WIDTH + 8);
  const pick = (index: number) => {
    const definition = items[index];
    if (definition && insertFromSlash(view, options, definition)) {
      announce(`已插入${definition.title}`);
      view.focus();
    }
  };
  return (
    <div
      class="np-dropdown npe-slash"
      role="listbox"
      aria-label="插入区块"
      style={{ top: px(top), left: px(left), width: px(WIDTH) }}
    >
      {items.length === 0 ? (
        <div class="np-dropdown__hint npe-slash__none">没有叫「{slash.query}」的区块</div>
      ) : (
        items.map((definition, index) => (
          <div
            class={`np-dropdown__item ${index === slash.index ? "is-current" : ""}`}
            role="option"
            aria-selected={index === slash.index}
            key={definition.name}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => pick(index)}
          >
            <Icon name={definition.icon} size={18} />
            <span class="npe-menu__text">{definition.title}</span>
            {isPluginBlock(definition) && <span class="np-badge np-badge--outline">插件</span>}
            {index === slash.index && <kbd class="np-kbd">↵</kbd>}
          </div>
        ))
      )}
      <div class="npe-slash__foot">
        {total > SLASH_LIMIT ? (
          <span>还有 {total - SLASH_LIMIT} 个，继续输入筛选</span>
        ) : (
          <>
            <span>↑↓ 选择</span>
            <span>↵ 插入</span>
            <span>Esc 关闭</span>
          </>
        )}
      </div>
    </div>
  );
}
