/**
 * 斜杠菜单（E2）：在段落里输入 `/` 开始筛选，↑↓ 选、回车插入、Esc 关掉并留下输入的字。
 * 插件只管状态与按键；菜单的画法在 SlashMenu.tsx。
 */
import { Plugin, PluginKey, type EditorState, type Transaction } from "prosemirror-state";
import type { EditorView } from "prosemirror-view";
import { canInsert, insertionPoint, insertBlockIn } from "../canvas/blocks";
import { nodeName } from "../schema/schema";
import type { Codec } from "../serialize/json";
import type { CatalogItem } from "./catalog";

/** 斜杠菜单的状态。 */
export interface SlashState {
  readonly active: boolean;
  /** `/` 的位置。 */
  readonly from: number;
  /** 光标位置（查询词的末尾）。 */
  readonly to: number;
  readonly query: string;
  /** 当前高亮的序号。 */
  readonly index: number;
  /** 按过 Esc 的那个 `/` 位置：文字没变之前不再弹。 */
  readonly dismissed: number | null;
}

export const slashKey = new PluginKey<SlashState>("npe-slash");

/** 菜单最多列几项（同 WordPress 的 SHOWN_BLOCK_TYPES）。 */
export const SLASH_LIMIT = 9;

/** 插件参数。 */
export interface SlashOptions {
  readonly codec: Codec;
  /** 按查询词找区块与变体（插入器的目录搜索）。 */
  readonly search: (query: string) => readonly CatalogItem[];
  /** 插入成功之后（记最近使用），给的是目录项的键。 */
  readonly onInsert?: (key: string) => void;
}

const INACTIVE: SlashState = {
  active: false,
  from: 0,
  to: 0,
  query: "",
  index: 0,
  dismissed: null,
};

interface Meta {
  readonly index?: number;
  readonly dismiss?: boolean;
}

/** 看选区：光标在段落里、从段落开头到光标的文字是 `/词`（没有空格）就是在用斜杠菜单。 */
function detect(state: EditorState): { from: number; to: number; query: string } | null {
  const { $from, empty } = state.selection;
  if (!empty || $from.depth === 0) return null;
  const parent = $from.parent;
  if (parent.type.name !== nodeName("core/paragraph")) return null;
  const before = parent.textBetween(0, $from.parentOffset, undefined, "￼");
  const match = /^\/(\S*)$/.exec(before);
  if (!match) return null;
  return { from: $from.start(), to: $from.pos, query: match[1] ?? "" };
}

function apply(tr: Transaction, old: SlashState, state: EditorState): SlashState {
  const meta = tr.getMeta(slashKey) as Meta | undefined;
  const found = detect(state);
  if (!found) return old.active ? INACTIVE : old;
  let dismissed = old.dismissed;
  if (tr.docChanged) dismissed = null;
  if (meta?.dismiss) dismissed = found.from;
  if (dismissed === found.from) return { ...INACTIVE, dismissed };
  const index =
    meta?.index !== undefined
      ? meta.index
      : old.active && old.query === found.query
        ? old.index
        : 0;
  return { active: true, ...found, index, dismissed: null };
}

/** 当前能插的候选（最多 SLASH_LIMIT 项）与总数。 */
export function slashItems(
  options: Pick<SlashOptions, "search">,
  state: EditorState,
): { items: readonly CatalogItem[]; total: number } {
  const slash = slashKey.getState(state);
  if (!slash?.active) return { items: [], total: 0 };
  const point = insertionPoint(state);
  const all = options.search(slash.query).filter((item) => {
    const type = state.schema.nodes[nodeName(item.definition.name)];
    return type && canInsert(point, type);
  });
  return { items: all.slice(0, SLASH_LIMIT), total: all.length };
}

/** 用选中的候选替换 `/词` 并插入区块（回车或点菜单项）。 */
export function insertFromSlash(
  view: EditorView,
  options: SlashOptions,
  item: CatalogItem,
): boolean {
  const slash = slashKey.getState(view.state);
  if (!slash?.active) return false;
  const tr = view.state.tr.delete(slash.from, slash.to);
  if (!insertBlockIn(tr, view.state, options.codec, item.definition, undefined, item.variation?.attributes))
    return false;
  view.dispatch(tr);
  options.onInsert?.(item.key);
  return true;
}

/** 斜杠菜单插件。 */
export function slashPlugin(options: SlashOptions): Plugin<SlashState> {
  return new Plugin<SlashState>({
    key: slashKey,
    state: {
      init: () => INACTIVE,
      apply: (tr, old, _oldState, newState) => apply(tr, old, newState),
    },
    props: {
      handleKeyDown(view, event) {
        const slash = slashKey.getState(view.state);
        if (!slash?.active) return false;
        const { items } = slashItems(options, view.state);
        switch (event.key) {
          case "ArrowDown":
          case "ArrowUp": {
            if (items.length === 0) return false;
            const delta = event.key === "ArrowDown" ? 1 : -1;
            const index = (slash.index + delta + items.length) % items.length;
            view.dispatch(view.state.tr.setMeta(slashKey, { index } satisfies Meta));
            return true;
          }
          case "Enter": {
            const chosen = items[Math.min(slash.index, items.length - 1)];
            if (!chosen) return false;
            return insertFromSlash(view, options, chosen);
          }
          case "Escape":
            view.dispatch(view.state.tr.setMeta(slashKey, { dismiss: true } satisfies Meta));
            return true;
          default:
            return false;
        }
      },
    },
  });
}
