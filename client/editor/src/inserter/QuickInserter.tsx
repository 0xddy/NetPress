/**
 * 快速插入器（照 WordPress 的 QuickInserter）：区块之间的「+」与追加器的「+」点开的小弹出层——顶上搜索框，
 * 下面最多 6 个常用区块（最近用过的在前），底部「浏览全部」打开左侧的完整插入器。
 * （外壳阶段先是可用的简版；样子与交互照 WP 补齐。）
 */
import { useMemo, useState } from "preact/hooks";
import { WpIcon } from "@netpress/editor-sdk";
import { insertBlockWith } from "../canvas/blocks";
import type { EditorStore } from "../ui/store";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import {
  buildCatalog,
  loadRecent,
  pushRecent,
  recentItems,
  searchCatalog,
  type CatalogItem,
} from "./catalog";

export interface QuickInserterProps {
  readonly store: EditorStore;
  /** 插到这个文档位置。 */
  readonly at: number;
  /** 弹出层贴着的元素（那个「+」按钮）。 */
  readonly anchor: HTMLElement | null;
  readonly onClose: () => void;
  /** 「浏览全部」：打开左侧插入器（插入点仍是 at）。 */
  readonly onBrowseAll: () => void;
  readonly announce: (text: string) => void;
}

const SHOWN = 6;

/** 快速插入器。 */
export function QuickInserter({
  store,
  at,
  anchor,
  onClose,
  onBrowseAll,
  announce,
}: QuickInserterProps) {
  const { view, codec } = store.canvas;
  const [query, setQuery] = useState("");
  const catalog = useMemo(() => buildCatalog([...codec.definitions.values()]), [codec]);
  const items: CatalogItem[] = query.trim()
    ? searchCatalog(catalog, query).slice(0, SHOWN)
    : [...recentItems(catalog, loadRecent()), ...catalog]
        .filter((item, index, all) => all.findIndex((i) => i.key === item.key) === index)
        .slice(0, SHOWN);
  const insert = (item: CatalogItem) => {
    if (
      !insertBlockWith(
        codec,
        item.definition,
        item.variation?.attributes,
        at,
      )(view.state, view.dispatch)
    )
      return;
    pushRecent(item.key);
    announce(`已插入${item.title}`);
    onClose();
    view.focus();
  };
  return (
    <Popover
      anchor={anchor}
      placement="bottom"
      onClose={onClose}
      label="快速插入区块"
      class="npe-quick-inserter"
    >
      <div class="npe-quick-inserter__search">
        <input
          type="search"
          placeholder="搜索"
          aria-label="搜索"
          value={query}
          onInput={(event) => setQuery((event.target as HTMLInputElement).value)}
        />
      </div>
      <div class="npe-quick-inserter__results" role="listbox" aria-label="区块">
        {items.map((item) => (
          <button
            type="button"
            key={item.key}
            role="option"
            aria-selected={false}
            class="npe-quick-inserter__item"
            onClick={() => insert(item)}
          >
            <WpIcon name={item.icon} />
            <span>{item.title}</span>
          </button>
        ))}
      </div>
      <Button variant="primary" class="npe-quick-inserter__browse" onClick={onBrowseAll}>
        浏览全部
      </Button>
    </Popover>
  );
}
