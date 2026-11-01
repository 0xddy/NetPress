/**
 * 插入器的「媒体」页签（照 WordPress 的 inserter media tab）：左边是分类列表（附加的图片 / 图片 / 视频 / 音频），
 * 底下「打开媒体库」；点一个分类，右边滑出分类面板——顶上搜索框（「搜索图片」这类），下面一列缩略图，
 * 底部「打开媒体库」。点一项按分类插对应的区块（图片 / 视频 / 音频），属性由 media.ts 的 mediaAttrs 给。
 * 查询直接打媒体库接口（GET {apiBase}/media，见 media.ts）；没有宿主（验证页、vitest）时分类列表是空的。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";
import type { MountContext } from "../context";
import type { MediaInfo } from "../media/service";
import type { CategoryTab } from "./CategoryTabs";
import { listMedia, thumbnailOf, MEDIA_CATEGORIES, type MediaCategory } from "./media";
import { SearchControl } from "./SearchControl";

/** 列表一次取多少（同 WP 的媒体分类面板）。 */
const PAGE_SIZE = 20;

/** 能用的媒体分类（有宿主才有；「附加的图片」要内容已经存过）。 */
export function mediaTabs(
  context: MountContext | null,
  contentId: number | null,
): readonly MediaCategory[] {
  if (!context) return [];
  return MEDIA_CATEGORIES.filter((category) => !category.attached || (contentId ?? 0) > 0);
}

/** 分类列表用的页签。 */
export function mediaCategoryTabs(categories: readonly MediaCategory[]): CategoryTab[] {
  return categories.map((category) => ({ key: category.key, label: category.label }));
}

/** 一次查询的状态。 */
interface MediaState {
  readonly items: readonly MediaInfo[];
  readonly loading: boolean;
  readonly error: string | null;
}

const EMPTY: MediaState = { items: [], loading: true, error: null };

function errorText(error: unknown): string {
  return error instanceof Error && error.message !== ""
    ? error.message
    : __("MediaPanel.RequestFailed");
}

/** 查这个分类的媒体（搜索词变了重查；取消掉过期的回应）。 */
export function useMediaList(
  context: MountContext | null,
  category: MediaCategory,
  query: string,
  contentId: number | null,
): MediaState {
  const [state, setState] = useState<MediaState>(EMPTY);
  const timer = useRef<number | undefined>(undefined);
  // layout effect：面板一滑出来就发请求（useEffect 在 jsdom 里要等 rAF）
  useLayoutEffect(() => {
    if (!context) {
      setState({ items: [], loading: false, error: null });
      return;
    }
    let alive = true;
    setState((old) => ({ ...old, loading: true, error: null }));
    const run = () => {
      listMedia(context, {
        mime: category.mime,
        search: query,
        attachedTo: category.attached ? contentId : null,
        pageSize: PAGE_SIZE,
      }).then(
        (page) => {
          if (alive) setState({ items: page.items, loading: false, error: null });
        },
        (failure: unknown) => {
          if (alive) setState({ items: [], loading: false, error: errorText(failure) });
        },
      );
    };
    // 输入时防抖，首次立刻查
    if (query === "") run();
    else timer.current = window.setTimeout(run, 250);
    return () => {
      alive = false;
      window.clearTimeout(timer.current);
    };
  }, [context, category, query, contentId]);
  return state;
}

export interface MediaCategoryPanelProps {
  readonly context: MountContext | null;
  readonly category: MediaCategory;
  /** 当前内容的 ID（「附加的图片」按它筛）。 */
  readonly contentId: number | null;
  readonly onInsert: (category: MediaCategory, media: MediaInfo) => void;
  /** 「打开媒体库」：开宿主的媒体选择器。 */
  readonly onLibrary?: (() => void) | undefined;
}

/** 媒体分类面板：搜索 + 一列缩略图 + 「打开媒体库」。 */
export function MediaCategoryPanel({
  context,
  category,
  contentId,
  onInsert,
  onLibrary,
}: MediaCategoryPanelProps) {
  const [query, setQuery] = useState("");
  const state = useMediaList(context, category, query, contentId);
  return (
    <div class="npe-ins-panel__inner">
      <div class="npe-ins-panel__search">
        <SearchControl value={query} onChange={setQuery} label={category.searchLabel} />
      </div>
      {state.error !== null ? (
        <div class="npe-ins-empty" role="alert">
          <p class="npe-ins-empty__title">{__("MediaPanel.CouldNotLoadMedia")}</p>
          <p>{state.error}</p>
        </div>
      ) : state.loading ? (
        <div class="npe-ins-empty" role="status">
          <p>{__("MediaPanel.LoadingMedia")}</p>
        </div>
      ) : state.items.length === 0 ? (
        <div class="npe-ins-empty">
          <p>
            {query === ""
              ? sprintf(__("Taxonomies.NoYet"), category.label)
              : sprintf(__("MediaPanel.NoMatch"), query, category.label)}
          </p>
        </div>
      ) : (
        <div class="npe-ins-media" role="listbox" aria-label={category.label} data-ins-list="">
          {state.items.map((media, index) => (
            <button
              type="button"
              key={media.id}
              role="option"
              aria-selected={false}
              class="npe-ins-media__item"
              data-ins-item=""
              tabIndex={index === 0 ? 0 : -1}
              onClick={() => onInsert(category, media)}
            >
              {category.mime === "image/" ? (
                <img
                  class="npe-ins-media__thumb"
                  src={thumbnailOf(media)}
                  alt={media.alt || media.title || media.fileName}
                  loading="lazy"
                />
              ) : (
                <span class="npe-ins-media__blank">
                  <WpIcon name={category.mime === "video/" ? "video" : "audio"} />
                  {media.title || media.fileName}
                </span>
              )}
            </button>
          ))}
        </div>
      )}
      {onLibrary && (
        <div class="npe-ins-panel__foot">
          <Button variant="secondary" onClick={onLibrary}>
            {__("InserterLibrary.OpenMediaLibrary")}
          </Button>
        </div>
      )}
    </div>
  );
}
