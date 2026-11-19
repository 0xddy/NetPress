/**
 * 快速插入器（照 WordPress 的 QuickInserter）：区块之间的「+」与追加器的「+」点开的小面板——
 * 顶上搜索框、中间最多 6 格常用区块（最近用过的在前，格子同区块库的 106×94），底部黑底的「浏览全部」
 * 打开左侧的完整插入器（插入点不变）。三段各自带 1px #ccc 的线，整体圆角 4、四层很淡的投影。
 * 搜索框里 ↓ 进网格，网格里方向键走格子，回车插入；Esc 由弹出层关掉并把焦点还给「+」。
 */
import { sprintf, __ } from "@netpress/editor-sdk";
import { useMemo, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Popover } from "../app/components/Popover";
import { canInsert, definitionOf, insertionPoint, insertBlockWith } from "../canvas/blocks";
import { startInserterDrag } from "../canvas/inserter-drag";
import { canvasPreferences } from "../canvas/preferences";
import { useEditorState, type EditorStore } from "../ui/store";
import { nodeName } from "../schema/schema";
import { BlockTypesList, gridKeyDown } from "./BlockTypesList";
import {
  buildCatalog,
  catalogItems,
  inInserter,
  loadRecent,
  pushRecent,
  recentItems,
  searchCatalog,
  type CatalogItem,
} from "./catalog";
import { SearchControl } from "./SearchControl";
import "./inserter.css";

export interface QuickInserterProps {
  readonly store: EditorStore;
  /** 插到这个文档位置。 */
  readonly at: number;
  /** 弹出层贴着的元素（那个「+」按钮）。 */
  readonly anchor: HTMLElement | null;
  /** 关闭时告知调用方是否已在指定位置插入区块。 */
  readonly onClose: (inserted: boolean) => void;
  /** 「浏览全部」：打开左侧插入器（插入点仍是 at）。 */
  readonly onBrowseAll: () => void;
  readonly announce: (text: string) => void;
}

/** 最多列几格（同 WP 的 SHOWN_BLOCK_TYPES）。 */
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
  const state = useEditorState(store);
  const [query, setQuery] = useState("");
  const results = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const preferences = canvasPreferences(state);
  const globalCatalog = useMemo(() => buildCatalog([...codec.definitions.values()], preferences.hiddenBlockTypes), [codec, preferences.hiddenBlockTypes]);
  const point = insertionPoint(state, at);
  const restricted = definitionOf(codec, point.parent.type)?.content.allowed ??
    (point.parent.type.spec.topLevelBlocks as readonly string[] | undefined) ?? [];
  const catalog =
    restricted.length > 0
      ? restricted.flatMap((name) => {
          const definition = codec.definitions.get(name);
          return definition && inInserter(definition) && !preferences.hiddenBlockTypes.includes(definition.name) ? catalogItems(definition) : [];
        })
      : globalCatalog;

  const trimmed = query.trim();
  const matching = searchCatalog(catalog, trimmed);
  const candidates: CatalogItem[] = trimmed
    ? matching
    : [...recentItems(matching, loadRecent(undefined, preferences.scope)), ...matching].filter(
        (item, index, all) => all.findIndex((i) => i.key === item.key) === index,
      );
  const items = candidates
    .filter((item) => {
      const type = codec.schema.nodes[nodeName(item.definition.name)];
      return type && canInsert(point, type);
    })
    .slice(0, SHOWN);

  const insert = (item: CatalogItem) => {
    if (
      !insertBlockWith(
        codec,
        item.definition,
        item.variation?.attributes,
        at,
      )(view.state, view.dispatch)
    ) {
      announce(sprintf(__("InserterLibrary.CannotBeInsertedHere"), item.title));
      return;
    }
    pushRecent(item.key, undefined, preferences.scope);
    announce(sprintf(__("InserterLibrary.Inserted"), item.title));
    onClose(true);
    view.focus();
  };

  const startDrag = (item: CatalogItem, event: DragEvent) => {
    if (!startInserterDrag(view, codec, item.definition, item.variation?.attributes, event, () => pushRecent(item.key, undefined, preferences.scope))) {
      event.preventDefault();
      return;
    }
  };

  return (
    <Popover
      anchor={anchor}
      placement="bottom-start"
      minHeightBelow={120}
      onClose={() => onClose(false)}
      label={__("QuickInserter.QuickBlockInserter")}
      class="npe-quick"
    >
      <div
        class="npe-quick__inner"
        onKeyDown={(event) => gridKeyDown(event, results.current, search.current)}
      >
        <div class="npe-quick__search">
          <SearchControl
            value={query}
            onChange={setQuery}
            label={__("Common.Search")}
            inputRef={search}
          />
        </div>
        <div class="npe-quick__results" ref={results}>
          {items.length === 0 ? (
            <p class="npe-quick__none">{sprintf(__("QuickInserter.NoBlockNamed"), trimmed)}</p>
          ) : (
            <BlockTypesList
              items={items}
              label={__("InserterLibrary.Blocks")}
              onSelect={insert}
              onDragStart={startDrag}
              onDragEnd={() => {
                view.dragging = null;
              }}
            />
          )}
        </div>
        <Button class="npe-quick__browse" onClick={onBrowseAll}>
          {__("QuickInserter.BrowseAll")}
        </Button>
      </div>
    </Popover>
  );
}
