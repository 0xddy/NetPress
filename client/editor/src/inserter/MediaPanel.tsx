/**
 * 插入器的「媒体」页签（照 WordPress 的 inserter media tab）：左边是分类列表（附加的图片 / 图片 / 视频 / 音频），
 * 底下「打开媒体库」；点一个分类，右边滑出分类面板——顶上搜索框（「搜索图片」这类），下面一列缩略图，
 * 底部「打开媒体库」。点一项按分类插对应的区块（图片 / 视频 / 音频），属性由 media.ts 的 mediaAttrs 给。
 * 查询直接打媒体库接口（GET {apiBase}/media，见 media.ts）；没有宿主（验证页、vitest）时分类列表是空的。
 */
import { useLayoutEffect, useRef, useState } from "preact/hooks";
import { __, sprintf, WpIcon } from "@netpress/editor-sdk";
import { Button } from "../app/components/Button";
import { DropdownMenu } from "../app/components/DropdownMenu";
import { Modal } from "../app/components/Modal";
import type { MountContext } from "../context";
import type { MediaInfo } from "../media/service";
import type { MediaService } from "../media/service";
import type { CategoryTab } from "./CategoryTabs";
import { attachMedia, listMedia, thumbnailOf, MEDIA_CATEGORIES, type MediaCategory } from "./media";
import { SearchControl } from "./SearchControl";
import { gridKeyDown } from "./BlockTypesList";

/** 列表一次取多少（同 WP 的媒体分类面板）。 */
const PAGE_SIZE = 20;

/** 能用的媒体分类（有宿主才有；「附加的图片」要内容已经存过）。 */
export function mediaTabs(
  context: MountContext | null,
  contentId: number | null,
): readonly MediaCategory[] {
  if (!context) return [];
  return MEDIA_CATEGORIES.filter(
    (category) =>
      (!category.attached || (contentId ?? 0) > 0) &&
      (category.key !== "openverse" || (context.openverseMaxBytes ?? 0) > 0),
  );
}

/** 只在媒体页签探测本地来源；空的附加列表仍提供「附加图片」。 */
export function useMediaCategories(
  context: MountContext | null,
  contentId: number | null,
  enabled: boolean,
  registered: ReadonlySet<string>,
  selected: string | null,
  signal: AbortSignal,
): readonly MediaCategory[] {
  const [available, setAvailable] = useState<{
    context: MountContext;
    contentId: number | null;
    keys: ReadonlySet<string>;
  } | null>(null);
  useLayoutEffect(() => {
    if (!enabled) {
      setAvailable(null);
      return;
    }
    if (!context || signal.aborted) return;
    const controller = new AbortController();
    const abort = () => controller.abort();
    signal.addEventListener("abort", abort);
    const local = mediaTabs(context, contentId).filter(
      (item) => item.key !== "openverse" && registered.has(item.block),
    );
    void Promise.all(
      local.map(async (item) => {
        try {
          const result = await listMedia(
            context,
            { mime: item.mime, attachedTo: item.attached ? contentId : null, pageSize: 1 },
            (input, init) => fetch(input, { ...init, signal: controller.signal }),
          );
          return result.items.length > 0 ? item.key : null;
        } catch {
          return null;
        }
      }),
    ).then((keys) => {
      if (!controller.signal.aborted && !signal.aborted)
        setAvailable((previous) => ({
          context,
          contentId,
          // 编辑期间清空来源也保留已显示的入口，避免移走分类按钮的键盘焦点。
          keys: new Set([
            ...(previous?.context === context && previous.contentId === contentId
              ? previous.keys
              : []),
            ...keys.filter((key) => key !== null),
          ]),
        }));
    });
    return () => {
      controller.abort();
      signal.removeEventListener("abort", abort);
    };
  }, [context, contentId, enabled, registered, signal]);
  const current = available?.context === context && available.contentId === contentId;
  return mediaTabs(context, contentId).filter(
    (item) =>
      registered.has(item.block) &&
      (item.attached ||
        item.key === "openverse" ||
        item.key === selected ||
        (current && available.keys.has(item.key))),
  );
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
  readonly total: number;
}

const EMPTY: MediaState = { items: [], loading: true, error: null, total: 0 };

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
  page = 1,
  revision = 0,
  signal?: AbortSignal,
): MediaState {
  const [state, setState] = useState<MediaState>(EMPTY);
  const timer = useRef<number | undefined>(undefined);
  // layout effect：面板一滑出来就发请求（useEffect 在 jsdom 里要等 rAF）
  useLayoutEffect(() => {
    if (!context || signal?.aborted) {
      setState({ items: [], loading: false, error: null, total: 0 });
      return;
    }
    const controller = new AbortController();
    const abort = () => controller.abort();
    signal?.addEventListener("abort", abort);
    let alive = true;
    setState((old) => ({ ...old, loading: true, error: null }));
    const run = () => {
      listMedia(
        context,
        {
          mime: category.mime,
          search: query,
          attachedTo: category.attached ? contentId : null,
          pageSize: PAGE_SIZE,
          page,
        },
        (input, init) => fetch(input, { ...init, signal: controller.signal }),
      ).then(
        (result) => {
          if (alive && !controller.signal.aborted)
            setState({ items: result.items, total: result.total, loading: false, error: null });
        },
        (failure: unknown) => {
          if (alive && !controller.signal.aborted)
            setState({ items: [], total: 0, loading: false, error: errorText(failure) });
        },
      );
    };
    // 输入时防抖，首次立刻查
    if (query === "") run();
    else timer.current = window.setTimeout(run, 250);
    return () => {
      alive = false;
      controller.abort();
      signal?.removeEventListener("abort", abort);
      window.clearTimeout(timer.current);
    };
  }, [context, category, query, contentId, page, revision, signal]);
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
  readonly media: MediaService;
  readonly editable: boolean;
  readonly announce: (message: string) => void;
  readonly signal?: AbortSignal | undefined;
}

/** 媒体分类面板：搜索 + 一列缩略图 + 「打开媒体库」。 */
export function MediaCategoryPanel({
  context,
  category,
  contentId,
  onInsert,
  onLibrary,
  media: service,
  editable,
  announce,
  signal,
}: MediaCategoryPanelProps) {
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [busy, setBusy] = useState(false);
  const working = useRef(false);
  const alive = useRef(true);
  const permitted = useRef(editable);
  permitted.current = editable;
  const root = useRef<HTMLDivElement>(null);
  const attach = useRef<HTMLButtonElement>(null);
  const focusAfterLoad = useRef<number | null>(null);
  const [notice, setNotice] = useState<{ message: string; error: boolean } | null>(null);
  const [pending, setPending] = useState<{ media: MediaInfo; index: number } | null>(null);
  const state = useMediaList(context, category, query, contentId, page, revision, signal);
  const attached =
    !!category.attached && category.mime === "image/" && !!context && (contentId ?? 0) > 0;
  const pages = Math.max(1, Math.ceil(state.total / PAGE_SIZE));
  useLayoutEffect(() => {
    alive.current = !signal?.aborted;
    const abort = () => {
      alive.current = false;
    };
    signal?.addEventListener("abort", abort);
    return () => {
      alive.current = false;
      signal?.removeEventListener("abort", abort);
    };
  }, [signal]);
  useLayoutEffect(() => {
    if (!state.loading && state.error === null && page > pages) setPage(pages);
  }, [state.loading, state.error, page, pages]);
  useLayoutEffect(() => {
    if (state.loading || focusAfterLoad.current === null) return;
    const index = focusAfterLoad.current;
    focusAfterLoad.current = null;
    if (document.activeElement !== document.body && !root.current?.contains(document.activeElement))
      return;
    const items = [...root.current!.querySelectorAll<HTMLButtonElement>("[data-ins-item]")];
    (
      items[Math.min(index, items.length - 1)] ??
      attach.current ??
      root.current?.querySelector<HTMLInputElement>("input")
    )?.focus();
  }, [state.loading, state.items]);
  const refresh = () => setRevision((value) => value + 1);
  const report = (message: string, error = false) => {
    setNotice({ message, error });
    announce(message);
  };
  const attachImages = async () => {
    if (
      !attached ||
      !context ||
      !contentId ||
      !service.canPick ||
      !alive.current ||
      !permitted.current ||
      working.current
    )
      return;
    working.current = true;
    setBusy(true);
    setNotice(null);
    try {
      const selected = await service.pick({ mime: "image/", multiple: true });
      if (!alive.current || !permitted.current || !selected) return;
      const ids = [
        ...new Set(
          selected
            .filter(
              (item) =>
                item.mimeType.startsWith("image/") && Number.isSafeInteger(item.id) && item.id > 0,
            )
            .map((item) => item.id),
        ),
      ];
      if (!ids.length) {
        report(__("MediaPanel.NoImagesAttached"));
        return;
      }
      const results = await Promise.allSettled(
        ids.map((id) => attachMedia(context, id, contentId)),
      );
      if (!alive.current) return;
      const failed = results.filter((result) => result.status === "rejected");
      refresh();
      if (failed.length)
        report(
          `${sprintf(__("MediaPanel.AttachPartialFailure"), results.length - failed.length, failed.length)} ${errorText((failed[0] as PromiseRejectedResult).reason)}`,
          true,
        );
      else report(sprintf(__("MediaPanel.ImagesAttached"), ids.length));
    } catch (error) {
      if (alive.current) {
        refresh();
        report(errorText(error), true);
      }
    } finally {
      if (alive.current) {
        working.current = false;
        setBusy(false);
        if (
          document.activeElement === document.body ||
          root.current?.contains(document.activeElement)
        )
          attach.current?.focus();
      }
    }
  };
  const closeDetach = () => {
    const id = pending?.media.id;
    setPending(null);
    queueMicrotask(() =>
      root.current
        ?.querySelector<HTMLButtonElement>(`[data-media-id="${id}"] .npe-c-dropdown button`)
        ?.focus(),
    );
  };
  const detachImage = async () => {
    if (
      !pending ||
      !attached ||
      !context ||
      !alive.current ||
      !permitted.current ||
      working.current
    )
      return;
    const target = pending;
    closeDetach();
    working.current = true;
    setBusy(true);
    setNotice(null);
    try {
      await attachMedia(context, target.media.id, 0);
      if (alive.current) report(__("MediaPanel.ImageDetached"));
    } catch (error) {
      if (alive.current) report(sprintf(__("MediaPanel.DetachFailed"), errorText(error)), true);
    } finally {
      if (alive.current) {
        working.current = false;
        setBusy(false);
        focusAfterLoad.current = target.index;
        refresh();
      }
    }
  };
  return (
    <div
      class="npe-ins-panel__inner"
      ref={root}
      onKeyDown={(event) => {
        if (
          gridKeyDown(
            event,
            root.current,
            root.current?.querySelector<HTMLInputElement>("input") ?? null,
          )
        )
          event.stopPropagation();
      }}
    >
      <div class="npe-ins-panel__search">
        <SearchControl
          value={query}
          onChange={(value) => {
            setQuery(value);
            setPage(1);
          }}
          label={category.searchLabel}
        />
      </div>
      {notice && (
        <div class="npe-ins-media__notice" role={notice.error ? "alert" : "status"}>
          {notice.message}
        </div>
      )}
      {state.error !== null ? (
        <div class="npe-ins-empty" role="alert">
          <p class="npe-ins-empty__title">{__("MediaPanel.CouldNotLoadMedia")}</p>
          <p>{state.error}</p>
          <Button variant="secondary" onClick={refresh}>
            {__("Preview.Retry")}
          </Button>
        </div>
      ) : state.loading && !state.items.length ? (
        <div class="npe-ins-empty" role="status">
          <p>{__("MediaPanel.LoadingMedia")}</p>
        </div>
      ) : state.items.length === 0 ? (
        <div class="npe-ins-empty">
          <p>
            {query === ""
              ? attached
                ? __("MediaPanel.NoAttachedImages")
                : sprintf(__("Taxonomies.NoYet"), category.label)
              : sprintf(__("MediaPanel.NoMatch"), query, category.label)}
          </p>
        </div>
      ) : (
        <div
          class="npe-ins-media"
          role={attached ? "list" : "listbox"}
          aria-label={category.label}
          aria-busy={state.loading}
          data-ins-list=""
        >
          {state.items.map((media, index) => (
            <div
              key={media.id}
              class="npe-ins-media__card"
              data-media-id={media.id}
              role={attached ? "listitem" : "presentation"}
            >
              <button
                type="button"
                key={media.id}
                role={attached ? undefined : "option"}
                aria-selected={attached ? undefined : false}
                class="npe-ins-media__item"
                data-ins-item=""
                tabIndex={index === 0 ? 0 : -1}
                onClick={() => {
                  if (alive.current && permitted.current) onInsert(category, media);
                }}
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
              {attached && (
                <DropdownMenu
                  icon="more-vertical"
                  label={__("MoreMenu.Options")}
                  class="npe-ins-media__options"
                  toggleProps={{ disabled: busy || !editable }}
                  groups={[
                    {
                      items: [
                        {
                          id: "detach",
                          label: __("MediaPanel.DetachImage"),
                          onSelect: () => setPending({ media, index }),
                        },
                      ],
                    },
                  ]}
                />
              )}
            </div>
          ))}
        </div>
      )}
      {(onLibrary || attached || pages > 1) && (
        <div class="npe-ins-panel__foot">
          {pages > 1 && (
            <nav class="npe-ins-media__pager" aria-label={category.label}>
              <Button
                icon="chevron-left"
                label={__("Querypagination.PreviousPage")}
                disabled={state.loading || page <= 1}
                onClick={() => setPage(page - 1)}
              />
              <span aria-live="polite">
                {page} / {pages}
              </span>
              <Button
                icon="chevron-right"
                label={__("Querypagination.NextPage")}
                disabled={state.loading || page >= pages}
                onClick={() => setPage(page + 1)}
              />
            </nav>
          )}
          {attached && service.canPick ? (
            <Button
              ref={attach}
              variant="secondary"
              disabled={busy || !editable}
              onClick={(event) => {
                event.currentTarget.focus();
                void attachImages();
              }}
            >
              {__("MediaPanel.AttachImages")}
            </Button>
          ) : (
            onLibrary && (
              <Button variant="secondary" onClick={onLibrary}>
                {__("InserterLibrary.OpenMediaLibrary")}
              </Button>
            )
          )}
        </div>
      )}
      {pending && (
        <Modal title={__("MediaPanel.DetachImage")} onClose={closeDetach} size="small">
          <p>{__("MediaPanel.DetachConfirm")}</p>
          <div class="npe-ins-media__detach-actions">
            <Button variant="tertiary" onClick={closeDetach}>
              {__("Common.Cancel")}
            </Button>
            <Button
              variant="primary"
              disabled={busy || !editable}
              onClick={() => void detachImage()}
            >
              {__("MediaPanel.Detach")}
            </Button>
          </div>
        </Modal>
      )}
    </div>
  );
}
