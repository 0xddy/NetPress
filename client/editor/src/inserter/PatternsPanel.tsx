/**
 * 插入器的「区块样板」（WordPress 插入器的 Patterns）：第一次用到时取 GET /patterns（一次编辑会话一次）。
 * - 页签里是分类列表：「全部」、「我的样板」（有用户样板时）、再是有样板的各分类；
 * - 点一个分类，右边滑出分类面板（PatternCategoryPanel）：分类名 + 筛选（来源 / 类型）、一句说明、一列缩略预览（231 宽、
 *   圆角 4，平时 10% 黑的细边、悬停 30%），底下「N 项」；同步样板在预览下面带紫色的同步图标与名字；
 * - 有搜索词时不列分类，直接列搜到的样板（两列，带名字）。
 * 缩略预览：滚到看得见才发整树渲染（按 1200 宽排版再缩放），取不到就列出顶层区块的名字。
 * 点一下（或回车）插到插入点，怎么插由插入器定（同步样板插引用块，别的插副本）。
 */
import { useEffect, useId, useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Button } from "../app/components/Button";
import type {
  PatternInfo,
  PatternList,
  PatternService,
} from "../patterns/service";
import type { Codec } from "../serialize/json";
import { PreviewFrame } from "./PreviewFrame";
import type { CategoryTab } from "./CategoryTabs";

/** 「全部」与「我的样板」两个虚拟分类的键。 */
export const ALL_PATTERNS = "";
export const MY_PATTERNS = "#user";
const STARTER_PATTERNS = "#starter";
const UNCATEGORIZED_PATTERNS = "uncategorized";

/** 样板按 1200 宽排版（WP 的样板预览视口）。 */
const PATTERN_VIEWPORT = 1200;
/** 分类面板里的预览宽（280 - 左边线 1 - 左右 24）。 */
const PANEL_PREVIEW_WIDTH = 231;
/** 搜索结果两列时一列的宽（318 - 8 的间隔，一半）。 */
const GRID_PREVIEW_WIDTH = 155;
/** 全屏三列时一列的预览宽。 */
const EXPLORER_PREVIEW_WIDTH = 322;

function categoryKey(name: string): string {
  return name === "query" ? "posts" : name;
}

function isStarter(pattern: PatternInfo): boolean {
  return pattern.blockTypes?.includes("core/post-content") === true;
}

function isUncategorized(pattern: PatternInfo, known: ReadonlySet<string>): boolean {
  return pattern.categories.includes(UNCATEGORIZED_PATTERNS) ||
    !pattern.categories.some((name) => known.has(categoryKey(name)));
}

/** 仅用于浏览目录，保留原分类标识供样板保存使用。 */
export function patternTabs(list: PatternList): CategoryTab[] {
  if (list.items.length === 0) return [];
  const tabs: CategoryTab[] = [{ key: ALL_PATTERNS, label: __("PatternsPanel.All") }];
  if (list.items.some((item) => item.source === "user"))
    tabs.push({ key: MY_PATTERNS, label: __("PatternsPanel.MyPatterns") });
  if (list.items.some(isStarter))
    tabs.push({ key: STARTER_PATTERNS, label: __("PatternsPanel.StarterContent") });
  const known = new Map<string, string>();
  for (const category of list.categories) {
    const key = categoryKey(category.name);
    if (!known.has(key) || key === category.name) known.set(key, category.label);
  }
  const used = new Set(list.items.flatMap((item) => item.categories.map(categoryKey)));
  tabs.push(...[...known].filter(([key]) => key !== UNCATEGORIZED_PATTERNS && used.has(key))
    .map(([key, label]) => ({ key, label })).sort((a, b) => a.label.localeCompare(b.label)));
  const knownKeys = new Set(known.keys());
  if (list.items.some((item) => isUncategorized(item, knownKeys)))
    tabs.push({ key: UNCATEGORIZED_PATTERNS, label: known.get(UNCATEGORIZED_PATTERNS) ?? __("PatternWorkspace.Uncategorized") });
  return tabs;
}

export function patternsInCategory(list: PatternList, category: string): readonly PatternInfo[] {
  if (category === ALL_PATTERNS) return list.items;
  if (category === MY_PATTERNS) return list.items.filter((pattern) => pattern.source === "user");
  if (category === STARTER_PATTERNS) return list.items.filter(isStarter);
  if (category === UNCATEGORIZED_PATTERNS) {
    const known = new Set(list.categories.map(({ name }) => categoryKey(name)));
    return list.items.filter((pattern) => isUncategorized(pattern, known));
  }
  return list.items.filter((pattern) => pattern.categories.some((name) => categoryKey(name) === category));
}

function normalizeSearch(text: string): string {
  return text.normalize("NFD").replace(/\p{M}/gu, "").trim().toLowerCase();
}

/** 与原版一致优先精确标题和标题前缀，其余结果匹配分散的词。 */
export function searchPatterns(items: readonly PatternInfo[], query: string, titleOnly = false): readonly PatternInfo[] {
  const normalized = normalizeSearch(query);
  const words = titleOnly ? normalized.split(" ") : normalized.match(/[\p{L}\p{N}]+/gu) ?? [];
  if (!normalized || words.length === 0) return items;
  return items.map((pattern) => {
    const title = normalizeSearch(pattern.title);
    if (title === normalized) return { pattern, rank: 3 };
    if (title.startsWith(normalized)) return { pattern, rank: 2 };
    const text = titleOnly ? title : normalizeSearch([pattern.name, pattern.title, pattern.description, ...pattern.keywords].join(" "));
    return { pattern, rank: words.every((word) => text.includes(word)) ? 1 : 0 };
  }).filter(({ rank }) => rank > 0).sort((a, b) => b.rank - a.rank).map(({ pattern }) => pattern);
}

/** 分类面板的筛选（WP 的「源」与「类型」）。 */
export interface PatternFilter {
  readonly source: "all" | "theme" | "user";
  readonly sync: "all" | "synced" | "unsynced";
}

export const NO_FILTER: PatternFilter = { source: "all", sync: "all" };

/** 按筛选留样板。 */
export function filterPatterns(
  items: readonly PatternInfo[],
  filter: PatternFilter,
): PatternInfo[] {
  return items.filter((item) => {
    if (filter.source === "user" && item.source !== "user") return false;
    if (filter.source === "theme" && item.source === "user") return false;
    if (filter.sync === "synced" && !item.synced) return false;
    if (filter.sync === "unsynced" && item.synced) return false;
    return true;
  });
}

/** 预览取不到时的说明：顶层区块的名字。 */
export function outline(codec: Codec, pattern: PatternInfo): string {
  const blocks = pattern.content.blocks;
  if (blocks.length === 0)
    return pattern.synced ? __("PatternsPanel.SyncedPattern") : __("PatternsPanel.EmptyPattern");
  const names = blocks.slice(0, 4).map((b) => codec.definitions.get(b.type)?.title ?? b.type);
  return blocks.length > 4
    ? sprintf(__("PatternsPanel.BlocksIncluding"), names.join(" · "), blocks.length)
    : names.join(" · ");
}

function errorText(error: unknown): string {
  return error instanceof Error && error.message !== ""
    ? error.message
    : __("MediaPanel.RequestFailed");
}

/** 样板列表的状态。 */
export interface PatternListState {
  readonly list: PatternList | null;
  readonly error: string | null;
  readonly retry: () => void;
}

/** 取样板列表（第一次用到时才发请求；服务里新建了样板会通知，跟着更新）。 */
export function usePatternList(service: PatternService, enabled = true): PatternListState {
  const [list, setList] = useState<PatternList | null>(() => service.loaded());
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => service.subscribe(() => setList(service.loaded())), [service]);
  // layout effect：页签一打开就发请求（useEffect 在 jsdom 里要等 rAF）
  useLayoutEffect(() => {
    if (!enabled || list || !service.available) return;
    let alive = true;
    setError(null);
    service.list().then(
      (next) => {
        if (alive) setList(next);
      },
      (failure: unknown) => {
        if (alive) setError(errorText(failure));
      },
    );
    return () => {
      alive = false;
    };
  }, [service, attempt, enabled]);
  return { list, error, retry: () => setAttempt((n) => n + 1) };
}

/** 取不到、正在取、没有样板时的说明；有列表给 null。 */
export function PatternListStatus({
  service,
  state,
}: {
  readonly service: PatternService;
  readonly state: PatternListState;
}) {
  if (!service.available)
    return (
      <div class="npe-ins-empty">
        <p class="npe-ins-empty__title">{__("PatternsPanel.NoPatternsYet")}</p>
        <p>{__("PatternsPanel.OnceConnectedToTheSitePatternsFromYourThemeAnd")}</p>
      </div>
    );
  if (state.error !== null)
    return (
      <div class="npe-ins-empty" role="alert">
        <p class="npe-ins-empty__title">{__("PatternsPanel.CouldNotRetrievePatterns")}</p>
        <p>{state.error}</p>
        <Button variant="secondary" size="compact" onClick={state.retry}>
          {__("Preview.Retry")}
        </Button>
      </div>
    );
  if (!state.list)
    return (
      <div class="npe-ins-empty" role="status">
        <p>{__("PatternsPanel.LoadingPatterns")}</p>
      </div>
    );
  if (state.list.items.length === 0)
    return (
      <div class="npe-ins-empty">
        <p class="npe-ins-empty__title">{__("PatternsPanel.NoPatternsYet")}</p>
        <p>{__("PatternsPanel.SelectABlockThenChooseCreatePatternFromOptionsIn")}</p>
      </div>
    );
  return null;
}

export interface PatternItemProps {
  readonly pattern: PatternInfo;
  readonly service: PatternService;
  readonly fallback: string;
  readonly onInsert: (pattern: PatternInfo) => void;
  readonly drag?: PatternDrag | undefined;
  /** 量不到宽时的预览宽。 */
  readonly width: number;
  /** 预览下面显示名字（搜索结果）；不显示时只有同步样板带名字。 */
  readonly showTitle?: boolean | undefined;
  readonly titleAsTooltip?: boolean | undefined;
  readonly tabbable?: boolean | undefined;
  readonly onFocus?: (() => void) | undefined;
}

interface PatternDrag {
  start(pattern: PatternInfo, event: DragEvent): void;
  end(): void;
}

/** 一个样板：缩略预览（+ 名字）。 */
export function PatternItem({
  pattern,
  service,
  fallback,
  onInsert,
  drag,
  width,
  showTitle,
  titleAsTooltip,
  tabbable,
  onFocus,
}: PatternItemProps) {
  const button = useRef<HTMLButtonElement>(null);
  const [html, setHtml] = useState<string | null>(null);
  const describedBy = useId();
  const directory = pattern.source === "pattern-directory/core" || pattern.source === "pattern-directory/featured";

  // 看得见了才渲染（没有 IntersectionObserver 的环境不发，直接用区块名）
  useLayoutEffect(() => {
    const element = button.current;
    if (!element || typeof IntersectionObserver === "undefined") return;
    let alive = true;
    const observer = new IntersectionObserver(
      (entries) => {
        if (!entries.some((entry) => entry.isIntersecting)) return;
        observer.disconnect();
        service.preview(pattern.content, directory).then(
          (rendered) => {
            if (alive) setHtml(rendered);
          },
          () => {
            // 预览出错就一直用区块名
          },
        );
      },
      { rootMargin: "120px 0px" },
    );
    observer.observe(element);
    return () => {
      alive = false;
      observer.disconnect();
    };
  }, [service, pattern, directory]);

  const rendered = html !== null && html.trim() !== "";
  const draggable = !!drag && (pattern.synced || pattern.content.blocks.length > 0);
  return (
    <div class="npe-ins-pattern-item">
      <button
        ref={button}
        type="button"
        role="option"
        aria-selected={false}
        aria-label={pattern.title}
        title={titleAsTooltip ? pattern.title : undefined}
        aria-describedby={pattern.description ? describedBy : undefined}
        class={`npe-ins-pattern ${pattern.synced ? "is-synced" : ""}`}
        data-ins-item=""
        tabIndex={tabbable ? 0 : -1}
        onFocus={onFocus}
        draggable={draggable}
        onDragStart={draggable && drag ? (event) => drag.start(pattern, event) : undefined}
        onDragEnd={draggable ? drag?.end : undefined}
        onClick={() => onInsert(pattern)}
      >
        <span class="npe-ins-pattern__preview">
          {rendered ? (
            <PreviewFrame html={html} viewport={pattern.viewportWidth ?? PATTERN_VIEWPORT} width={width} class={directory ? "is-directory-preview" : undefined} />
          ) : (
            <span class="npe-ins-pattern__outline" aria-hidden="true">
              {fallback}
            </span>
          )}
        </span>
        {(showTitle || pattern.synced) && (
          <span class="npe-ins-pattern__details">
            {pattern.synced && (
              <span class="npe-ins-pattern__synced" aria-hidden="true">
                <WpIcon name="symbol" />
              </span>
            )}
            <span class="npe-ins-pattern__title">{pattern.title}</span>
          </span>
        )}
        {pattern.description && (
          <span class="npe-ins-hidden" id={describedBy}>
            {pattern.description}
          </span>
        )}
      </button>
    </div>
  );
}

export interface PatternGridProps {
  readonly patterns: readonly PatternInfo[];
  readonly service: PatternService;
  readonly codec: Codec;
  readonly onInsert: (pattern: PatternInfo) => void;
  readonly drag?: PatternDrag | undefined;
  readonly label: string;
  /** 一行几个：分类面板 1、侧栏搜索结果 2、全屏浏览自适应。 */
  readonly columns: 1 | 2 | "auto";
  readonly showTitles?: boolean;
}

/** 样板列表；全屏模式只让当前卡片进入 Tab 顺序。 */
export function PatternGrid({
  patterns,
  service,
  codec,
  onInsert,
  drag,
  label,
  columns,
  showTitles = columns !== 1,
}: PatternGridProps) {
  const [focused, setFocused] = useState<string | null>(null);
  const current = columns === "auto" && patterns.some((pattern) => pattern.name === focused)
    ? focused
    : patterns[0]?.name;
  return (
    <div
      class={`npe-ins-patterns is-columns-${columns}`}
      role="listbox"
      aria-label={label}
      data-ins-list=""
      data-columns={columns}
    >
      {patterns.map((pattern, index) => (
        <PatternItem
          key={pattern.name}
          pattern={pattern}
          service={service}
          fallback={outline(codec, pattern)}
          onInsert={onInsert}
          drag={drag}
          width={columns === 1 ? PANEL_PREVIEW_WIDTH : columns === 2 ? GRID_PREVIEW_WIDTH : EXPLORER_PREVIEW_WIDTH}
          showTitle={showTitles}
          tabbable={columns === "auto" ? pattern.name === current : index === 0}
          onFocus={columns === "auto" ? () => setFocused(pattern.name) : undefined}
        />
      ))}
    </div>
  );
}

export interface PatternCategoryPanelProps {
  readonly service: PatternService;
  readonly codec: Codec;
  readonly category: CategoryTab;
  readonly onInsert: (pattern: PatternInfo) => void;
  readonly drag?: PatternDrag | undefined;
}

/** 分类面板里的样板：标题 + 筛选、说明、一列预览、「N 项」。 */
export function PatternCategoryPanel({
  service,
  codec,
  category,
  onInsert,
  drag,
}: PatternCategoryPanelProps) {
  const state = usePatternList(service);
  const [filter, setFilter] = useState<PatternFilter>(NO_FILTER);
  const list = state.list;
  const shown = list
    ? filterPatterns(patternsInCategory(list, category.key), filter)
    : ([] as PatternInfo[]);
  const sources: { readonly id: PatternFilter["source"]; readonly label: string }[] = [
    { id: "all", label: __("PatternsPanel.All") },
    { id: "theme", label: __("PatternsPanel.ThemesAndPlugins") },
    { id: "user", label: __("PatternsPanel.User") },
  ];
  const syncs: { readonly id: PatternFilter["sync"]; readonly label: string }[] = [
    { id: "all", label: __("PatternsPanel.All") },
    { id: "synced", label: __("PatternsPanel.Synced") },
    { id: "unsynced", label: __("PatternsPanel.NotSynced") },
  ];
  return (
    <div class="npe-ins-panel__inner">
      <div class="npe-ins-panel__header">
        <h2 class="npe-ins-panel__title">{category.label}</h2>
        <DropdownMenu
          icon="funnel"
          label={__("PatternsPanel.FilterBlockPatterns")}
          placement="bottom-start"
          toggleProps={{ pressed: filter.source !== "all" || filter.sync !== "all" }}
          groups={[
            {
              label: __("PatternsPanel.Source"),
              items: sources.map((s) => ({
                id: `source-${s.id}`,
                label: s.label,
                radio: true,
                checked: filter.source === s.id,
                onSelect: () => setFilter({ ...filter, source: s.id }),
              })),
            },
            {
              label: __("PatternsPanel.Type"),
              items: syncs.map((s) => ({
                id: `sync-${s.id}`,
                label: s.label,
                radio: true,
                checked: filter.sync === s.id,
                onSelect: () => setFilter({ ...filter, sync: s.id }),
              })),
            },
          ]}
        />
      </div>
      <p class="npe-ins-panel__help">{drag
        ? __("PatternsPanel.DragOrClickToInsert")
        : __("PatternsPanel.ClickAPatternToInsertItIntoTheCanvas")}</p>
      {list ? (
        shown.length === 0 ? (
          <div class="npe-ins-empty">
            <p>{__("PatternsPanel.NoPatternsInThisCategoryMatchTheFilters")}</p>
          </div>
        ) : (
          <>
            <PatternGrid
              patterns={shown}
              service={service}
              codec={codec}
              onInsert={onInsert}
              drag={drag}
              label={category.label}
              columns={1}
            />
            <div class="npe-ins-panel__count">
              {sprintf(__("PatternsPanel.Items"), shown.length)}
            </div>
          </>
        )
      ) : (
        <PatternListStatus service={service} state={state} />
      )}
    </div>
  );
}
