/**
 * 插入器面板（E2）：搜索框自动聚焦；下面两个页签——「区块」与「样板」（WordPress 插入器的 Blocks / Patterns）。
 * 「区块」：最近使用排最前；按分类分组，插件区块带「插件」标；区块的变体（预设属性组合）各占一条，排在它的定义后面；
 * 声明了不进插入器的（同步样板的引用块）不列。
 * 「样板」见 PatternsPanel.tsx：同步样板插一个引用块，别的插内容的副本。
 * 点一下插到插入点（当前区块后面 / 区块之间的「+」/ 替换空段落）。所在容器限定子类型时（多列里只能放栏）只放得下的能点。
 */
import { useId, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import {
  canInsert,
  definitionOf,
  insertBlockWith,
  insertionPoint,
  type InsertionPoint,
} from "../canvas/blocks";
import { insertPattern } from "../patterns/commands";
import type { PatternInfo } from "../patterns/service";
import type { BlockDefinition } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { Icon } from "../ui/icon";
import { clampLeft, px } from "../ui/position";
import { useEditorState, type EditorStore } from "../ui/store";
import {
  buildCatalog,
  catalogItems,
  groupCatalog,
  inInserter,
  loadRecent,
  pushRecent,
  recentItems,
  searchCatalog,
  type CatalogGroup,
  type CatalogItem,
} from "./catalog";
import { PatternsPanel } from "./PatternsPanel";
import "./inserter.css";

/** 面板宽度（E2）。 */
export const INSERTER_WIDTH = 400;

/** 页签。 */
type InserterTab = "blocks" | "patterns";

const TABS: readonly { readonly key: InserterTab; readonly label: string }[] = [
  { key: "blocks", label: "区块" },
  { key: "patterns", label: "样板" },
];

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
  const { view, codec, patterns } = store.canvas;
  const [query, setQuery] = useState("");
  const [tab, setTab] = useState<InserterTab>("blocks");
  const [recent, setRecent] = useState(() => loadRecent());
  const root = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const uid = useId();

  const catalog = useMemo(() => buildCatalog([...codec.definitions.values()]), [codec]);
  const point: InsertionPoint = insertionPoint(state, at);
  const parentDefinition = definitionOf(codec, point.parent.type);
  const restricted = parentDefinition?.content.allowed ?? [];
  const allowedDefinitions: BlockDefinition[] = restricted
    .map((name) => codec.definitions.get(name))
    .filter((d): d is BlockDefinition => d !== undefined && inInserter(d));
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

  const done = (said: string) => {
    announce(said);
    onClose();
    view.focus();
  };

  const insert = (item: CatalogItem) => {
    const attrs = item.variation?.attributes;
    if (!insertBlockWith(codec, item.definition, attrs, at)(view.state, view.dispatch)) return;
    setRecent(pushRecent(item.key));
    done(`已插入${item.title}`);
  };

  const insertFromPatterns = (pattern: PatternInfo) => {
    if (!pattern.synced && pattern.content.blocks.length === 0) {
      announce(`样板「${pattern.title}」是空的`);
      return;
    }
    if (!insertPattern(codec, pattern, at)(view.state, view.dispatch)) {
      announce(`这里放不下样板「${pattern.title}」`);
      return;
    }
    done(pattern.synced ? `已插入同步样板「${pattern.title}」` : `已插入样板「${pattern.title}」`);
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Escape") {
      event.preventDefault();
      onClose();
      view.focus();
      return;
    }
    // 方向键只在搜索框与各项之间走；页签、分类下拉自己处理方向键
    const items = Array.from(
      root.current?.querySelectorAll<HTMLButtonElement>(
        tab === "blocks" ? ".npe-tile:not([disabled])" : ".npe-pattern",
      ) ?? [],
    );
    const index = items.indexOf(document.activeElement as HTMLButtonElement);
    if (items.length === 0 || (index < 0 && event.target !== search.current)) return;
    const columns = tab === "blocks" ? 3 : 1;
    const go = (i: number) => {
      items[Math.max(0, Math.min(items.length - 1, i))]?.focus();
      event.preventDefault();
    };
    switch (event.key) {
      case "ArrowDown":
        go(index < 0 ? 0 : index + columns);
        break;
      case "ArrowUp":
        if (index >= 0 && index < columns) {
          search.current?.focus();
          event.preventDefault();
        } else if (index >= columns) go(index - columns);
        break;
      case "ArrowRight":
        if (index >= 0 && columns > 1) go(index + 1);
        break;
      case "ArrowLeft":
        if (index >= 0 && columns > 1) go(index - 1);
        break;
      default:
        break;
    }
  };

  // ARIA 页签：←→ / Home / End 换页签并聚焦（自动激活）
  const onTabKey = (event: KeyboardEvent) => {
    const current = TABS.findIndex((t) => t.key === tab);
    let next = -1;
    if (event.key === "ArrowRight") next = (current + 1) % TABS.length;
    else if (event.key === "ArrowLeft") next = (current - 1 + TABS.length) % TABS.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = TABS.length - 1;
    if (next < 0) return;
    event.preventDefault();
    event.stopPropagation();
    setTab(TABS[next]!.key);
    root.current?.querySelectorAll<HTMLElement>('[role="tab"]')[next]?.focus();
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
  const searchLabel = tab === "blocks" ? "搜索区块" : "搜索样板";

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
            placeholder={searchLabel}
            aria-label={searchLabel}
            value={query}
            onInput={(event) => setQuery((event.target as HTMLInputElement).value)}
          />
        </div>
      </div>
      <div class="np-tabs npe-ins__tabs" role="tablist" aria-label="插入什么" onKeyDown={onTabKey}>
        {TABS.map((t) => (
          <button
            type="button"
            key={t.key}
            id={`${uid}-tab-${t.key}`}
            class={`np-tabs__item ${tab === t.key ? "is-current" : ""}`}
            role="tab"
            aria-selected={tab === t.key}
            aria-controls={`${uid}-panel`}
            tabIndex={tab === t.key ? 0 : -1}
            onClick={() => setTab(t.key)}
          >
            {t.label}
          </button>
        ))}
      </div>
      <div
        class="npe-ins__body"
        id={`${uid}-panel`}
        role="tabpanel"
        aria-labelledby={`${uid}-tab-${tab}`}
      >
        {tab === "patterns" ? (
          <PatternsPanel
            service={patterns}
            codec={codec}
            query={query}
            onInsert={insertFromPatterns}
          />
        ) : empty ? (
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
      {tab === "blocks" && help === null && (
        <div class="np-popover__foot np-text-sm np-muted npe-ins__foot">也可以在空段落里输入 /</div>
      )}
    </div>
  );
}
