/**
 * 区块库（照 WordPress 的 editor-inserter-sidebar）：左侧次栏里的插入器本体——
 * 页签「区块 / 区块样板 / 媒体」+ 关闭 ×，下面搜索框与内容，右边按需滑出分类面板。
 * - 区块：最近使用排最前，再按分类分组（分类名 11px 灰）；变体各占一格；插件区块一起列；
 *   所在容器限定子类型时（多列里只能放栏）放得下的排最前，别的画淡不能点；
 *   悬停一项：插入器右边出预览卡，画布里要插的地方出一条主题色的线。
 * - 区块样板：分类列表，点一个从右边滑出 280 宽的灰底面板（PatternsPanel.tsx）；有搜索词时直接两列列结果。
 * - 媒体：分类列表（附加的图片 / 图片 / 视频 / 音频），面板里搜索 + 缩略图（MediaPanel.tsx）。
 * 点一项插到插入点（`at`，没有就按当前区块算）；插完不关面板（同 WP，可以接着插）。
 * Esc：分类面板开着先收面板，否则交给次栏关掉插入器并把焦点还给画布。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "preact/hooks";
import { Button } from "../app/components/Button";
import { Tabs } from "../app/components/Tabs";
import type { InserterTab } from "../app/ui";
import {
  globalInsertionPoint,
  definitionOf,
  insertGlobalBlockWith,
  insertionPoint,
  type InsertionPoint,
} from "../canvas/blocks";
import { startInserterDrag, startInserterNodesDrag } from "../canvas/inserter-drag";
import type { MountContext } from "../context";
import type { MediaInfo } from "../media/service";
import { insertPattern, patternNodes } from "../patterns/commands";
import type { PatternInfo } from "../patterns/service";
import type { BlockDefinition } from "../schema/definitions";
import { nodeName } from "../schema/schema";
import { useEditorState, type EditorStore } from "../ui/store";
import { canvasPreferences } from "../canvas/preferences";
import { BlockTypesList, gridKeyDown } from "./BlockTypesList";
import {
  buildCatalog,
  catalogItems,
  groupCatalog,
  inInserter,
  mostUsedItems,
  pushRecent,
  searchCatalog,
  type CatalogGroup,
  type CatalogItem,
} from "./catalog";
import { CategoryPanel, CategoryTabs, type CategoryTab } from "./CategoryTabs";
import { InserterPreview } from "./InserterPreview";
import { InsertionIndicator } from "./InsertionIndicator";
import { categoryForMime, mediaAttrs, type MediaCategory } from "./media";
import { MediaCategoryPanel, mediaCategoryTabs, useMediaCategories } from "./MediaPanel";
import { OpenversePanel } from "./OpenversePanel";
import { PatternExplorer } from "./PatternExplorer";
import {
  ALL_PATTERNS,
  PatternCategoryPanel,
  PatternGrid,
  PatternListStatus,
  patternTabs,
  searchPatterns,
  usePatternList,
} from "./PatternsPanel";
import { SearchControl } from "./SearchControl";
import "./inserter.css";

/** 插入器宽度（WP：350）。 */
export const INSERTER_WIDTH = 350;

/** 预览卡离插入器右边与顶上的距离（WP：16）。 */
const PREVIEW_GAP = 16;

const TABS: readonly { readonly id: InserterTab; readonly label: string }[] = [
  {
    id: "blocks",
    get label() {
      return __("InserterLibrary.Blocks");
    },
  },
  {
    id: "patterns",
    get label() {
      return __("QueryStarter.Patterns");
    },
  },
  {
    id: "media",
    get label() {
      return __("InserterLibrary.Media");
    },
  },
];

export interface InserterLibraryProps {
  readonly store: EditorStore;
  /** 插在这个文档位置（区块之间的「+」、追加器）；没有就按当前区块算。 */
  readonly at?: number | undefined;
  readonly tab: InserterTab;
  readonly onTab: (tab: InserterTab) => void;
  readonly onClose: () => void;
  readonly announce: (text: string) => void;
  /** 当前内容的 ID（媒体页签的「附加的图片」按它筛）。 */
  readonly contentId?: number | null | undefined;
  /** 插进去了一个（外壳据此清掉插入点）。 */
  readonly onInserted?: ((origin?: "explorer" | "chooser") => void) | undefined;
  /** 需要先选现有实体的区块；不允许拖出无引用的空区块。 */
  readonly blockChooser?: {
    readonly type: string;
    readonly open: (at: number | undefined, onInserted: () => void) => void;
  } | undefined;
  /** 分类面板挂没挂着（外壳据此收起右侧栏）。 */
  readonly onPanel?: ((mounted: boolean) => void) | undefined;
}

/** 区块库。 */
export function InserterLibrary(props: InserterLibraryProps) {
  const { store, at, tab, onTab, onClose, announce, contentId, onInserted, onPanel, blockChooser } = props;
  const state = useEditorState(store);
  const { view, codec, patterns } = store.canvas;
  const context: MountContext | null = store.context;

  const [query, setQuery] = useState("");
  const [category, setCategory] = useState<string | null>(null);
  const [hovered, setHovered] = useState<CatalogItem | null>(null);
  const [scrolled, setScrolled] = useState(false);
  const [panelOn, setPanelOn] = useState(false);
  const [exploring, setExploring] = useState(false);
  const [origin, setOrigin] = useState<{ top: number; left: number } | null>(null);

  const root = useRef<HTMLDivElement>(null);
  const content = useRef<HTMLDivElement>(null);
  const search = useRef<HTMLInputElement>(null);
  const uid = useId();

  const preferences = canvasPreferences(state);
  const chooserType = blockChooser?.type;
  const catalog = useMemo(() => buildCatalog([...codec.definitions.values()], preferences.hiddenBlockTypes, chooserType), [codec, preferences.hiddenBlockTypes, chooserType]);
  const point: InsertionPoint = insertionPoint(state, at);
  const parentDefinition = definitionOf(codec, point.parent.type);
  const restricted = parentDefinition?.content.allowed ??
    (point.parent.type.spec.topLevelBlocks as readonly string[] | undefined) ?? [];
  const allowedDefinitions: BlockDefinition[] = restricted
    .map((name) => codec.definitions.get(name))
    .filter((d): d is BlockDefinition => d !== undefined &&
      (inInserter(d) || d.name === chooserType) && !preferences.hiddenBlockTypes.includes(d.name));
  const allowedItems: CatalogItem[] = allowedDefinitions.flatMap((d) => catalogItems(d));

  const fits = (definition: BlockDefinition): boolean => {
    const type = codec.schema.nodes[nodeName(definition.name)];
    return type !== undefined && globalInsertionPoint(state, [type], at) !== null;
  };

  // 分类面板在退出动画期间保留旧子树；由插入器同步撤销其异步工作。
  const mediaLifetime = useMemo(() => new AbortController(), [category, tab, contentId]);
  useLayoutEffect(() => () => mediaLifetime.abort(), [mediaLifetime]);
  const mediaBlocks = useMemo(() => new Set(codec.definitions.keys()), [codec]);
  const mediaCategoryList = useMediaCategories(
    context,
    contentId ?? null,
    tab === "media",
    mediaBlocks,
    category,
    mediaLifetime.signal,
  );
  const mediaCats = mediaCategoryTabs(mediaCategoryList);

  // 换页签：清掉搜索词、选中的分类与悬停预览（焦点留在页签上，←→ 才能接着换）
  useLayoutEffect(() => {
    setQuery("");
    setCategory(null);
    setHovered(null);
    setExploring(false);
  }, [tab]);

  // 零宽次栏里的输入框提前聚焦会让 Chromium 的中文输入选区停在开头。
  // 等搜索框完全可见再聚焦；用户已经点到别处时不夺回焦点。
  useLayoutEffect(() => {
    const input = search.current;
    if (!input) return;
    if (typeof IntersectionObserver === "undefined") {
      input.focus();
      return;
    }
    const previousFocus = document.activeElement;
    const observer = new IntersectionObserver(
      (entries) => {
        if (!entries.some((entry) => entry.isIntersecting && entry.intersectionRatio === 1)) return;
        observer.disconnect();
        if (document.activeElement === previousFocus) input.focus({ preventScroll: true });
      },
      { threshold: 1 },
    );
    observer.observe(input);
    return () => observer.disconnect();
  }, []);

  useEffect(() => {
    onPanel?.(panelOn);
  }, [panelOn, onPanel]);

  // 预览卡贴着插入器右边、顶上往下 16（WP 的 preview-container__popover）
  useLayoutEffect(() => {
    if (!hovered) return;
    const box = root.current?.getBoundingClientRect();
    if (box) setOrigin({ top: box.top + PREVIEW_GAP, left: box.right + PREVIEW_GAP });
  }, [hovered]);

  const insert = (item: CatalogItem) => {
    if (blockChooser && item.definition.name === chooserType) {
      setHovered(null);
      blockChooser.open(at, () => {
        pushRecent(item.key, undefined, preferences.scope);
        announce(sprintf(__("InserterLibrary.Inserted"), item.title));
        onInserted?.("chooser");
      });
      return;
    }
    const attrs = item.variation?.attributes;
    if (!insertGlobalBlockWith(codec, item.definition, attrs, at)(view.state, view.dispatch)) {
      announce(sprintf(__("InserterLibrary.CannotBeInsertedHere"), item.title));
      return;
    }
    pushRecent(item.key, undefined, preferences.scope);
    setHovered(null);
    announce(sprintf(__("InserterLibrary.Inserted"), item.title));
    onInserted?.();
  };

  const startDrag = (item: CatalogItem, event: DragEvent) => {
    if (!startInserterDrag(view, codec, item.definition, item.variation?.attributes, event, () => pushRecent(item.key, undefined, preferences.scope))) {
      event.preventDefault();
      return;
    }
    setHovered(null);
  };

  const tryInsertPattern = (pattern: PatternInfo, origin?: "explorer"): string | null => {
    if (!pattern.synced && pattern.content.blocks.length === 0) {
      return sprintf(__("InserterLibrary.PatternIsEmpty"), pattern.title);
    }
    const before = view.state.doc;
    if (!view.editable || !insertPattern(codec, pattern, at, true)(view.state, view.dispatch) || view.state.doc === before) {
      return sprintf(__("InserterLibrary.PatternCannotBeInsertedHere"), pattern.title);
    }
    patternInserted(pattern, origin);
    return null;
  };

  const insertFromPatterns = (pattern: PatternInfo) => {
    const error = tryInsertPattern(pattern);
    if (error) announce(error);
  };

  const insertFromExplorer = (pattern: PatternInfo): string | null => {
    const error = tryInsertPattern(pattern, "explorer");
    if (error) return error;
    setExploring(false);
    // Modal 卸载先把焦点还给入口；成功插入后再交给画布。
    queueMicrotask(() => { if (!view.isDestroyed) view.focus(); });
    return null;
  };

  const patternInserted = (pattern: PatternInfo, origin?: "explorer") => {
    announce(
      pattern.synced
        ? sprintf(__("InserterLibrary.InsertedSyncedPattern"), pattern.title)
        : sprintf(__("InserterLibrary.InsertedPattern"), pattern.title),
    );
    onInserted?.(origin);
  };

  const patternDrag = view.editable
    ? {
        start(pattern: PatternInfo, event: DragEvent) {
          const nodes = patternNodes(codec, pattern);
          if (!startInserterNodesDrag(view, nodes, event, () => patternInserted(pattern)))
            event.preventDefault();
        },
        end() {
          view.dragging = null;
        },
      }
    : undefined;

  const insertMediaAttrs = (
    mediaCategory: MediaCategory,
    attrs: Record<string, unknown>,
    notice?: string,
  ) => {
    const definition = codec.definitions.get(mediaCategory.block);
    if (!definition) {
      announce(
        sprintf(__("InserterLibrary.TheBlockIsNotAvailableOnThisSite"), mediaCategory.label),
      );
      return;
    }
    if (!insertGlobalBlockWith(codec, definition, attrs, at)(view.state, view.dispatch)) {
      announce(sprintf(__("InserterLibrary.CannotBeInsertedHere"), definition.title));
      return;
    }
    announce(notice ?? sprintf(__("InserterLibrary.Inserted"), definition.title));
    onInserted?.();
  };

  const insertMedia = (mediaCategory: MediaCategory, media: MediaInfo) =>
    insertMediaAttrs(mediaCategory, mediaAttrs(mediaCategory.block, media));

  const openLibrary = () => {
    if (!store.media.canPick) return;
    void store.media.pick({ multiple: false }).then((chosen) => {
      const media = chosen?.[0];
      if (!media) return;
      const target = categoryForMime(media.mimeType);
      if (target) insertMedia(target, media);
      else announce(__("InserterLibrary.NoBlockIsAvailableForThisFile"));
    });
  };

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === "Escape") {
      if (category === null) return; // 交给次栏关掉插入器
      event.preventDefault();
      event.stopPropagation();
      const tabs = root.current?.querySelectorAll<HTMLElement>(".npe-ins-cats__tab");
      const current = [...(tabs ?? [])].find((element) => element.dataset.cat === category);
      setCategory(null);
      current?.focus();
      return;
    }
    gridKeyDown(event, content.current, search.current);
  };

  // —— 区块页签 ——
  const trimmed = query.trim();
  let groups: CatalogGroup[] = [];
  let help: string | null = null;
  if (restricted.length > 0 && !parentDefinition) {
    groups = [{ key: "allowed", label: __("InserterLibrary.Blocks"), items: searchCatalog(allowedItems, trimmed) }];
  } else if (restricted.length > 0 && parentDefinition) {
    const rest = catalog.filter((item) => !restricted.includes(item.definition.name));
    groups = [
      {
        key: "allowed",
        label: sprintf(__("InserterLibrary.Inside"), parentDefinition.title),
        items: [...searchCatalog(allowedItems, trimmed), ...searchCatalog(rest, trimmed)],
      },
    ];
    help = sprintf(
      __("InserterLibrary.OnlyCanBePlacedIn"),
      parentDefinition.title,
      allowedDefinitions.map((d) => d.title).join(__("InserterLibrary.Label")),
    );
  } else if (trimmed !== "") {
    groups = [
      {
        key: "results",
        label: __("InserterLibrary.SearchResults"),
        items: searchCatalog(catalog, trimmed),
      },
    ];
  } else {
    const suggested = preferences.mostUsedBlocks && catalog.length > 3 ? mostUsedItems(catalog, undefined, preferences.scope) : [];
    groups = [
      ...(suggested.length > 0
        ? [{ key: "most-used", label: __("InserterLibrary.MostUsed"), items: suggested }]
        : []),
      ...groupCatalog(catalog),
    ];
  }
  const noBlocks = groups.every((group) => group.items.length === 0);

  // —— 样板页签 ——
  const searchBoth = tab === "blocks" && trimmed !== "" && patterns.available;
  const patternState = usePatternList(patterns, tab === "patterns" || searchBoth);
  const patternList = patternState.list;
  const patternCats: CategoryTab[] = patternList ? patternTabs(patternList) : [];
  const patternHits = useMemo(() => {
    if (!patternList || !trimmed) return [];
    const hits = searchPatterns(patternList.items, trimmed, ALL_PATTERNS);
    return searchBoth
      ? hits.filter((pattern) => insertPattern(codec, pattern, at, true)(state))
      : hits;
  }, [patternList, trimmed, searchBoth, codec, at, state]);

  // —— 选中的分类 ——
  const mediaCategory = mediaCategoryList.find((c) => c.key === category);
  const patternCategory = patternCats.find((c) => c.key === category);

  const panelOpen =
    (tab === "patterns" && patternCategory !== undefined) ||
    (tab === "media" && mediaCategory !== undefined);
  const hoveredType = hovered && codec.schema.nodes[nodeName(hovered.definition.name)];
  const hoveredPoint = hoveredType ? globalInsertionPoint(state, [hoveredType], at) : null;

  return (
    <div
      ref={root}
      class={`npe-ins ${panelOn ? "has-panel" : ""}`}
      role="region"
      aria-label={__("CommandPalette.BlockInserter")}
      onKeyDown={onKeyDown}
    >
      <div class="npe-ins__head">
        <Tabs
          tabs={TABS}
          selected={tab}
          onSelect={(id) => onTab(id as InserterTab)}
          label={__("InserterLibrary.WhatToInsert")}
          idPrefix={`${uid}-tab`}
        />
        <Button
          size="compact"
          icon="close-small"
          label={__("InserterLibrary.CloseBlockInserter")}
          onClick={onClose}
        />
      </div>
      <div class="npe-ins__main">
        <div
          ref={content}
          class={`npe-ins__content ${scrolled ? "is-scrolled" : ""}`}
          id={`${uid}-tab-${tab}-panel`}
          role="tabpanel"
          aria-labelledby={`${uid}-tab-${tab}`}
          aria-describedby={tab === "blocks" && help !== null ? `${uid}-help` : undefined}
          onScroll={(event) => setScrolled((event.currentTarget as HTMLElement).scrollTop > 0)}
        >
          {tab !== "media" && (
            <div class="npe-ins__search">
              <SearchControl
                value={query}
                onChange={setQuery}
                label={__("Common.Search")}
                inputRef={search}
                clearOnEscape={false}
              />
            </div>
          )}
          {tab === "blocks" && help !== null && (
            <span class="npe-ins-hidden" id={`${uid}-help`}>
              {help}
            </span>
          )}
          {tab === "blocks" &&
            noBlocks &&
            (!searchBoth || (patternList && patternHits.length === 0)) && (
              <div class="npe-ins-empty is-search">
                <p>{__("CommandPalette.NoResultsFound")}</p>
              </div>
            )}
          {tab === "blocks" &&
            groups.map((group) =>
              group.items.length === 0 ? null : (
                <div class="npe-ins__group" key={group.key}>
                  {group.key !== "results" && (
                    <div class="npe-ins__panel-header">
                      <h2 class="npe-ins__panel-title">{group.label}</h2>
                    </div>
                  )}
                  <BlockTypesList
                    items={group.items}
                    label={group.label}
                    onSelect={insert}
                    onDragStart={startDrag}
                    canDrag={(item) => item.definition.name !== chooserType}
                    onDragEnd={() => {
                      view.dragging = null;
                    }}
                    onHover={setHovered}
                    isDisabled={(item) => !fits(item.definition)}
                  />
                </div>
              ),
            )}
          {searchBoth && !patternList && (
            <PatternListStatus service={patterns} state={patternState} />
          )}
          {searchBoth && patternHits.length > 0 && (
            <div class="npe-ins__group">
              <div class="npe-ins__panel-header">
                <h2 class="npe-ins__panel-title">{__("QueryStarter.Patterns")}</h2>
              </div>
              <PatternGrid
                patterns={patternHits}
                service={patterns}
                codec={codec}
                onInsert={insertFromPatterns}
                drag={patternDrag}
                label={__("InserterLibrary.PatternSearchResults")}
                columns={2}
              />
            </div>
          )}
          {tab === "patterns" &&
            (patternList === null ? (
              <PatternListStatus service={patterns} state={patternState} />
            ) : trimmed !== "" ? (
              patternHits.length === 0 ? (
                <div class="npe-ins-empty">
                  <p>{sprintf(__("InserterLibrary.NoPatternsNamed"), trimmed)}</p>
                </div>
              ) : (
                <PatternGrid
                  patterns={patternHits}
                  service={patterns}
                  codec={codec}
                  onInsert={insertFromPatterns}
                  drag={patternDrag}
                  label={__("InserterLibrary.PatternSearchResults")}
                  columns={2}
                />
              )
            ) : patternCats.length === 0 ? (
              <PatternListStatus service={patterns} state={patternState} />
            ) : (
              <CategoryTabs
                categories={patternCats}
                selected={category}
                onSelect={setCategory}
                label={__("InserterLibrary.BlockPatternCategories")}
                idPrefix={`${uid}-pat`}
              />
            ))}
          {tab === "media" &&
            (mediaCats.length === 0 ? (
              <div class="npe-ins-empty">
                <p>{__("InserterLibrary.TheMediaLibraryCannotBeReachedFromHere")}</p>
              </div>
            ) : (
              <CategoryTabs
                categories={mediaCats}
                selected={category}
                onSelect={setCategory}
                label={__("InserterLibrary.MediaCategories")}
                idPrefix={`${uid}-media`}
              />
            ))}
        </div>
        {tab === "media" && store.media.canPick && (
          <div class="npe-ins__foot">
            <Button variant="secondary" onClick={openLibrary}>
              {__("InserterLibrary.OpenMediaLibrary")}
            </Button>
          </div>
        )}
        {tab === "patterns" && patterns.available && (
          <div class="npe-ins__foot">
            <Button
              variant="secondary"
              aria-haspopup="dialog"
              onClick={(event) => {
                event.currentTarget.focus();
                setExploring(true);
              }}
            >
              {__("InserterLibrary.ExploreAllPatterns")}
            </Button>
          </div>
        )}
      </div>
      {tab === "patterns" && exploring && (
        <PatternExplorer
          service={patterns}
          state={patternState}
          codec={codec}
          onInsert={insertFromExplorer}
          onClose={() => setExploring(false)}
        />
      )}
      <CategoryPanel
        open={panelOpen}
        id={`${uid}-cat-panel`}
        labelledBy={
          category === null
            ? undefined
            : `${uid}-${tab === "media" ? "media" : "pat"}-${category || "all"}`
        }
        onMounted={setPanelOn}
      >
        {patternCategory && tab === "patterns" && (
          <PatternCategoryPanel
            service={patterns}
            codec={codec}
            category={patternCategory}
            onInsert={insertFromPatterns}
            drag={patternDrag}
          />
        )}
        {mediaCategory?.key === "openverse" && tab === "media" && context && (
          <OpenversePanel
            key={`openverse-${contentId ?? 0}`}
            media={store.media}
            maxBytes={context.openverseMaxBytes ?? 0}
            signal={mediaLifetime.signal}
            editable={view.editable}
            onInsert={(attrs, notice) => insertMediaAttrs(mediaCategory, attrs, notice)}
            announce={announce}
          />
        )}
        {mediaCategory && mediaCategory.key !== "openverse" && tab === "media" && (
          <MediaCategoryPanel
            key={`${mediaCategory.key}-${contentId ?? 0}`}
            context={context}
            category={mediaCategory}
            contentId={contentId ?? null}
            onInsert={insertMedia}
            onLibrary={store.media.canPick ? openLibrary : undefined}
            media={store.media}
            editable={view.editable}
            announce={announce}
            signal={mediaLifetime.signal}
          />
        )}
      </CategoryPanel>
      {hovered && origin && hovered.definition.name !== chooserType && (
        <InserterPreview
          item={hovered}
          codec={codec}
          service={patterns}
          top={origin.top}
          left={origin.left}
        />
      )}
      {hoveredPoint && <InsertionIndicator store={store} at={hoveredPoint.from} />}
    </div>
  );
}
