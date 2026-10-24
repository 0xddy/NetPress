/**
 * 插入器面板（E2）：搜索框自动聚焦；最近使用排最前；按分类分组，插件区块带「插件」标；
 * 区块的变体（预设属性组合）各占一条，排在它的定义后面；
 * 点一下插到插入点（当前区块后面 / 区块之间的「+」/ 替换空段落）。所在容器限定子类型时（多列里只能放栏）只放得下的能点。
 */
import { useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import {
  canInsert,
  definitionOf,
  insertBlockWith,
  insertionPoint,
  type InsertionPoint,
} from "../canvas/blocks";
import type { BlockDefinition } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { Icon } from "../ui/icon";
import { clampLeft, px } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import {
  buildCatalog,
  catalogItems,
  groupCatalog,
  loadRecent,
  pushRecent,
  recentItems,
  searchCatalog,
  type CatalogGroup,
  type CatalogItem,
} from "./catalog";
import "./inserter.css";

/** 面板宽度（E2）。 */
export const INSERTER_WIDTH = 400;

export interface InserterProps {
  readonly store: EditorStore;
  /** 插在这个文档位置（区块之间的「+」）；没有就按当前区块算。 */
  readonly at?: number | undefined;
  /** 面板左上角（相对容器）。 */
  readonly anchor: { readonly top: number; readonly left: number };
  readonly container: HTMLElement | null;
  readonly onClose: () => void;
  readonly announce: (text: string) => void;
}

/** 插入器面板。 */
export function Inserter({ store, at, anchor, container, onClose, announce }: InserterProps) {
  const state = useEditorState(store);
  const { view, codec } = store.canvas;
  const [query, setQuery] = useState("");
  const [recent, setRecent] = useState(() => loadRecent());
  const root = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);

  const catalog = useMemo(() => buildCatalog([...codec.definitions.values()]), [codec]);
  const point: InsertionPoint = insertionPoint(state, at);
  const parentDefinition = definitionOf(codec, point.parent.type);
  const restricted = parentDefinition?.content.allowed ?? [];
  const allowedDefinitions: BlockDefinition[] = restricted
    .map((name) => codec.definitions.get(name))
    .filter((d): d is BlockDefinition => d !== undefined);
  const allowedItems: CatalogItem[] = allowedDefinitions.flatMap((d) => catalogItems(d));

  const enabled = (definition: BlockDefinition): boolean => {
    const type = codec.schema.nodes[nodeName(definition.name)];
    return type !== undefined && canInsert(point, type);
  };

  useLayoutEffect(() => {
    search.current?.focus();
    const onDown = (event: MouseEvent) => {
      if (!root.current?.contains(event.target as Node)) onClose();
    };
    document.addEventListener("mousedown", onDown, true);
    return () => document.removeEventListener("mousedown", onDown, true);
  }, [onClose]);

  const insert = (item: CatalogItem) => {
    const attrs = item.variation?.attributes;
    if (!insertBlockWith(codec, item.definition, attrs, at)(view.state, view.dispatch)) return;
    setRecent(pushRecent(item.key));
    announce(`已插入${item.title}`);
    onClose();
    view.focus();
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Escape") {
      event.preventDefault();
      onClose();
      view.focus();
      return;
    }
    const tiles = Array.from(
      root.current?.querySelectorAll<HTMLButtonElement>(".npe-tile:not([disabled])") ?? [],
    );
    if (tiles.length === 0) return;
    const index = tiles.indexOf(document.activeElement as HTMLButtonElement);
    const go = (i: number) => {
      tiles[Math.max(0, Math.min(tiles.length - 1, i))]?.focus();
      event.preventDefault();
    };
    switch (event.key) {
      case "ArrowDown":
        go(index < 0 ? 0 : index + 3);
        break;
      case "ArrowUp":
        if (index >= 0 && index < 3) {
          search.current?.focus();
          event.preventDefault();
        } else if (index >= 3) go(index - 3);
        break;
      case "ArrowRight":
        if (index >= 0) go(index + 1);
        break;
      case "ArrowLeft":
        if (index >= 0) go(index - 1);
        break;
      default:
        break;
    }
  };

  const trimmed = query.trim();
  let groups: CatalogGroup[];
  let help: string | null = null;
  if (restricted.length > 0 && parentDefinition) {
    const rest = catalog.filter((item) => !restricted.includes(item.definition.name));
    groups = [
      {
        key: "allowed",
        label: `在${parentDefinition.title}里`,
        items: [...searchCatalog(allowedItems, trimmed), ...searchCatalog(rest, trimmed)],
      },
    ];
    help = `${parentDefinition.title}里只能放${allowedDefinitions.map((d) => d.title).join("、")}。`;
  } else if (trimmed !== "") {
    groups = [{ key: "results", label: "", items: searchCatalog(catalog, trimmed) }];
  } else {
    const recents = recentItems(catalog, recent);
    groups = [
      ...(recents.length > 0 ? [{ key: "recent", label: "最近使用", items: recents }] : []),
      ...groupCatalog(catalog),
    ];
  }
  const empty = groups.every((g) => g.items.length === 0);
  const width = container ? container.clientWidth : INSERTER_WIDTH + 8;

  return (
    <div
      ref={root}
      class="np-popover npe-ins"
      role="dialog"
      aria-label="插入区块"
      style={{ top: px(anchor.top), left: px(clampLeft(anchor.left, INSERTER_WIDTH, width)) }}
      onKeyDown={onKeyDown}
    >
      <div class="np-popover__head npe-ins__head">
        <div class="np-input-wrap npe-ins__search">
          <Icon name="search" />
          <input
            ref={search}
            class="np-input np-input--sm"
            placeholder="搜索区块"
            aria-label="搜索区块"
            value={query}
            onInput={(event) => setQuery((event.target as HTMLInputElement).value)}
          />
        </div>
      </div>
      <div class="npe-ins__body">
        {empty ? (
          <div class="np-empty np-empty--compact">
            <div class="np-empty__title">没有叫「{trimmed}」的区块</div>
            <a class="np-btn np-btn--sm" href="/admin/plugins/add">
              找插件
            </a>
          </div>
        ) : (
          groups.map((group) =>
            group.items.length === 0 ? null : (
              <div class="npe-ins__group" key={group.key}>
                {group.label !== "" && <div class="npe-ins__gt">{group.label}</div>}
                <div class={group.key === "recent" ? "npe-recent" : "npe-tiles"}>
                  {group.items.map((item) => (
                    <button
                      type="button"
                      class="npe-tile"
                      key={item.key}
                      disabled={!enabled(item.definition)}
                      title={item.description ?? undefined}
                      onClick={() => insert(item)}
                    >
                      <Icon name={item.icon} size={22} />
                      <span class="npe-tile__title">{item.title}</span>
                      {item.plugin && <span class="np-badge np-badge--outline">插件</span>}
                    </button>
                  ))}
                </div>
                {help !== null && <span class="np-help">{help}</span>}
              </div>
            ),
          )
        )}
      </div>
      {help === null && (
        <div class="np-popover__foot np-text-sm np-muted npe-ins__foot">也可以在空段落里输入 /</div>
      )}
    </div>
  );
}
