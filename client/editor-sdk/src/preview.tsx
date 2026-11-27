/**
 * 服务端预览（38 决定 7）：没有编辑模块的区块在画布里就是 POST /api/v1/blocks/render 的单块渲染结果；
 * 有编辑模块的也能用 `props.preview()` 把它嵌进自己的界面。
 * - 防抖 300 ms（第一次立刻渲染，之后改属性才等）；
 * - 按「类型 + 属性 + 子区块 + 绑定」缓存已完成的结果，文章上下文变动时清空；
 * - 属性又变了就取消上一次（AbortController）。
 */
import type { ComponentChildren } from "preact";
import { useCallback, useLayoutEffect, useRef, useState } from "preact/hooks";
import type { Block, BlockTree } from "./blocks.js";
import { __, sprintf } from "./i18n.js";
import { Icon } from "./ui/icon.js";

/** 一次渲染的结果。 */
export interface PreviewResult {
  readonly html: string;
  /** 与预览 HTML 配套的动态布局样式。 */
  readonly styles?: readonly string[];
  /** 这次渲染收集到的缓存失效标签。 */
  readonly cacheTags: readonly string[];
  /** 服务端只返回显式且允许绑定的字段，用于多编辑区的局部只读显示。 */
  readonly bindingValues?: readonly {
    readonly blockId: string | null;
    readonly contentId: number | null;
    readonly termId: number | null;
    readonly values: Readonly<Record<string, unknown>>;
  }[];
}

/** 预览样式跟随当前视图挂载和移除，不写入正文或全局常驻缓存。 */
export function PreviewStyles({ styles }: { readonly styles?: readonly string[] | undefined }) {
  return styles?.length ? <style data-np-preview-styles>{styles.join("\n")}</style> : null;
}

/** 预览对当前编辑文章草稿的依赖级别：
 * - "none"：不依赖当前编辑中的文章草稿，不发 draft，仅在显式 invalidate()、区块属性或版本变化时刷新；
 * - "meta"：依赖当前文章元属性（标题、摘要、日期、作者、父级、特色图、分类、字段），省略 draft.body；
 * - "full"（默认）：依赖完整草稿含正文（兼容未声明依赖的第三方插件）。
 */
export type PreviewDependency = "none" | "meta" | "full";

/** 预览客户端：编辑器挂载时按宿主上下文建一个，节点视图与编辑模块共用。 */
export interface PreviewClient {
  render(
    block: Block,
    signal?: AbortSignal,
    safeHtml?: boolean,
    templatePart?: PreviewTemplatePart,
    dependency?: PreviewDependency,
  ): Promise<PreviewResult>;
  /** 外壳更新文章草稿后，清除受影响档位的旧预览并通知对应订阅者。 */
  setContext?(context: PreviewContext): void;
  getContext?(): PreviewContext;
  /** 媒体等服务端派生数据改变后，清空结果并刷新当前预览。 */
  invalidate?(): void;
  subscribe?(listener: () => void, dependency?: PreviewDependency): () => void;
}

/** 部件的画布快照；revision 区分同一引用在草稿、发布和重新加载后的输出。 */
export interface PreviewTemplatePart {
  readonly slug: string;
  readonly revision: number;
  readonly body?: BlockTree | undefined;
}

/** 服务端预览的文章上下文；draft 只参与渲染，不保存。 */
export interface PreviewContext {
  /** 模板或部件中的无文章预览，仅用来选择占位内容。 */
  readonly templateSlug?: string | undefined;
  readonly contentId?: number | null | undefined;
  readonly contentType?: string | null | undefined;
  /** 已保存文章的版本；改变时刷新关联等服务端派生预览，不作为服务端读取条件。 */
  readonly contentVersion?: number | undefined;
  readonly draft?:
    | {
        readonly title: string;
        readonly excerpt: string | null;
        readonly fields: Readonly<Record<string, unknown>>;
        readonly body?: BlockTree | undefined;
        readonly publishedAt?: string | null | undefined;
        /** 当前作者；省略或 null 与保存接口一致，沿用原作者（新文章为本人）。 */
        readonly authorId?: number | null | undefined;
        /** 未保存的父级；省略沿用存储值，null 清除。 */
        readonly parentId?: number | null | undefined;
        /** 未保存的特色图；省略沿用存储值，null 清除。 */
        readonly featuredMediaId?: number | null | undefined;
        /** 未保存的外部特色图地址；省略沿用存储值，null 清除。 */
        readonly featuredImageUrl?: string | null | undefined;
        /** 未保存的外部特色图替代文本；省略沿用存储值，null 清除。 */
        readonly featuredImageAlt?: string | null | undefined;
        /** 当前分类关联；省略沿用存储值，空对象清除。 */
        readonly terms?: Readonly<Record<string, readonly number[]>> | undefined;
      }
    | undefined;
}

export interface PreviewClientOptions {
  readonly apiBase: string;
  readonly csrf: { readonly header: string; readonly token: string };
  /** 这块所在的内容（下传给区块的 contentId / contentType）。 */
  readonly contentId?: number | null | undefined;
  readonly contentType?: string | null | undefined;
  /** 测试里换掉。 */
  readonly fetcher?: typeof fetch | undefined;
}

/** 缓存键：普通块复用相同输出，绑定块保留 ID，以便解析值准确对应原区块。 */
export function previewKey(block: Block): string {
  return JSON.stringify({
    ...(block.bindings && Object.keys(block.bindings).length ? { id: block.id ?? null } : {}),
    type: block.type,
    attrs: block.attrs ?? null,
    children: block.children ?? null,
    bindings: block.bindings ?? null,
    ignoredHookedBlocks: block.ignoredHookedBlocks ?? null,
  });
}

/** 没有宿主时的空客户端：什么都渲染成空。 */
export const nullPreviewClient: PreviewClient = {
  render: () => Promise.resolve({ html: "", cacheTags: [] }),
};

function stripDraftBody(draft: PreviewContext["draft"]): PreviewContext["draft"] {
  if (!draft) return undefined;
  return {
    title: draft.title,
    excerpt: draft.excerpt,
    fields: draft.fields,
    publishedAt: draft.publishedAt,
    authorId: draft.authorId,
    parentId: draft.parentId,
    featuredMediaId: draft.featuredMediaId,
    featuredImageUrl: draft.featuredImageUrl,
    featuredImageAlt: draft.featuredImageAlt,
    terms: draft.terms,
  };
}

function contextKeys(context: PreviewContext): Readonly<Record<PreviewDependency, string>> {
  return {
    none: JSON.stringify({
      templateSlug: context.templateSlug ?? null,
      contentVersion: context.contentVersion ?? null,
    }),
    meta: JSON.stringify({
      templateSlug: context.templateSlug ?? null,
      contentId: context.contentId ?? null,
      contentType: context.contentType ?? null,
      contentVersion: context.contentVersion ?? null,
      draft: stripDraftBody(context.draft),
    }),
    full: JSON.stringify(context),
  };
}

/** 建预览客户端。 */
export function createPreviewClient(options: PreviewClientOptions): PreviewClient {
  const fetcher = options.fetcher ?? ((input, init) => fetch(input, init));
  const cache = new Map<
    string,
    {
      readonly revision: number | undefined;
      readonly dependency: PreviewDependency;
      readonly result: PreviewResult;
    }
  >();
  let context: PreviewContext = {
    contentId: options.contentId ?? null,
    contentType: options.contentType ?? null,
  };
  let keys = contextKeys(context);
  const generations: Record<PreviewDependency, number> = { none: 0, meta: 0, full: 0 };
  const listeners = new Set<{ readonly fn: () => void; readonly dependency: PreviewDependency }>();
  const invalidate = () => {
    generations.none++;
    generations.meta++;
    generations.full++;
    cache.clear();
    for (const listener of listeners) listener.fn();
  };
  return {
    getContext: () => context,
    invalidate,
    setContext(next) {
      const nextKeys = contextKeys(next);
      const changed: Record<PreviewDependency, boolean> = {
        none: nextKeys.none !== keys.none,
        meta: nextKeys.meta !== keys.meta,
        full: nextKeys.full !== keys.full,
      };
      if (!changed.none && !changed.meta && !changed.full) return;
      context = next;
      keys = nextKeys;
      if (changed.none) generations.none++;
      if (changed.meta) generations.meta++;
      if (changed.full) generations.full++;
      for (const [entryKey, entry] of cache) {
        if (changed[entry.dependency]) cache.delete(entryKey);
      }
      for (const listener of listeners) {
        if (changed[listener.dependency]) listener.fn();
      }
    },
    subscribe(listener, dependency: PreviewDependency = "full") {
      const entry = { fn: listener, dependency };
      listeners.add(entry);
      return () => listeners.delete(entry);
    },
    render(block, signal, safeHtml, templatePart, dependency: PreviewDependency = "full") {
      const key =
        `${dependency}:` +
        (safeHtml ? "safe:" : "") +
        previewKey(block) +
        (templatePart ? `:${templatePart.slug}` : "");
      const cached = cache.get(key);
      const revision = templatePart?.revision;
      if (cached && cached.revision === revision) return Promise.resolve(cached.result);
      const requestedContext = keys[dependency];
      const requestedGeneration = generations[dependency];
      const requestContext =
        dependency === "none"
          ? {
              templateSlug: context.templateSlug,
              ...(templatePart?.body && {
                templatePartDraft: { slug: templatePart.slug, body: templatePart.body },
              }),
            }
          : dependency === "meta"
            ? {
                contentId: context.contentId,
                contentType: context.contentType,
                templateSlug: context.templateSlug,
                draft: stripDraftBody(context.draft),
                ...(templatePart?.body && {
                  templatePartDraft: { slug: templatePart.slug, body: templatePart.body },
                }),
              }
            : {
                contentId: context.contentId,
                contentType: context.contentType,
                templateSlug: context.templateSlug,
                draft: context.draft,
                ...(templatePart?.body && {
                  templatePartDraft: { slug: templatePart.slug, body: templatePart.body },
                }),
              };
      const pending = (async (): Promise<PreviewResult> => {
        const response = await fetcher(`${options.apiBase}/blocks/render`, {
          method: "POST",
          credentials: "same-origin",
          headers: {
            "Content-Type": "application/json",
            Accept: "application/json",
            [options.csrf.header]: options.csrf.token,
          },
          body: JSON.stringify({
            block,
            safeHtml,
            context: requestContext,
          }),
          ...(signal ? { signal } : {}),
        });
        if (!response.ok)
          throw new Error(sprintf(__("Preview.PreviewFailedHTTP"), response.status));
        const body = (await response.json()) as {
          html?: string;
          cacheTags?: string[];
          styles?: string[];
          bindingValues?: PreviewResult["bindingValues"];
        };
        const result = {
          html: body.html ?? "",
          cacheTags: body.cacheTags ?? [],
          ...(body.styles?.length ? { styles: body.styles } : {}),
          ...(body.bindingValues?.length ? { bindingValues: body.bindingValues } : {}),
        };
        if (
          requestedContext === keys[dependency] &&
          requestedGeneration === generations[dependency] &&
          !signal?.aborted
        )
          cache.set(key, { revision, dependency, result });
        return result;
      })();
      // 只缓存完成的结果：两个相同区块各自拥有取消令牌，卸载一个不会取消另一个。
      return pending;
    },
  };
}

/** 预览的状态。 */
export interface ServerPreviewState {
  /** 还没拿到过结果时为 null（第一次加载中）；之后改属性期间保留上一次的 HTML。 */
  readonly html: string | null;
  /** 当前显示的 HTML 对应的动态样式。 */
  readonly styles?: readonly string[];
  readonly loading: boolean;
  readonly error: string | null;
  /** 再试一次（出错后）。 */
  readonly refresh: () => void;
}

/** 预览防抖（毫秒）。 */
export const PREVIEW_DEBOUNCE = 300;

/** 按当前区块取服务端预览：属性变了防抖重渲染，组件卸载或属性再变就取消上一次。 */
export function useServerPreview(
  client: PreviewClient,
  block: Block,
  debounceMs: number = PREVIEW_DEBOUNCE,
  templatePart?: PreviewTemplatePart,
  dependency: PreviewDependency = "full",
): ServerPreviewState {
  const key = previewKey(block);
  const [state, setState] = useState<{
    html: string | null;
    styles?: readonly string[];
    loading: boolean;
    error: string | null;
  }>({ html: null, loading: true, error: null });
  const [attempt, setAttempt] = useState(0);
  const [contextVersion, setContextVersion] = useState(0);
  useLayoutEffect(
    () => client.subscribe?.(() => setContextVersion((n) => n + 1), dependency),
    [client, dependency],
  );
  const first = useRef(true);
  const latest = useRef(block);
  latest.current = block;

  // layout effect：挂上就发第一次请求（useEffect 在 jsdom 里要等 rAF，节点视图里也希望尽快出预览）
  useLayoutEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | null = null;
    const run = () => {
      timer = null;
      setState((s) => ({ ...s, loading: true, error: null }));
      const response = client.render(
        latest.current,
        controller.signal,
        undefined,
        templatePart,
        dependency,
      );
      response.then(
        (result) => {
          if (controller.signal.aborted) return;
          setState({
            html: result.html,
            ...(result.styles?.length ? { styles: result.styles } : {}),
            loading: false,
            error: null,
          });
        },
        (error: unknown) => {
          if (controller.signal.aborted) return;
          setState((s) => ({
            ...s,
            loading: false,
            error: error instanceof Error ? error.message : __("Preview.PreviewFailed"),
          }));
        },
      );
    };
    // 第一次立刻渲染，之后的改动等停下来再发
    if (first.current || debounceMs <= 0) {
      first.current = false;
      run();
    } else {
      timer = setTimeout(run, debounceMs);
    }
    return () => {
      if (timer !== null) clearTimeout(timer);
      controller.abort();
    };
  }, [client, key, attempt, contextVersion, debounceMs, templatePart, dependency]);

  const refresh = useCallback(() => setAttempt((n) => n + 1), []);
  return { ...state, refresh };
}

export interface ServerPreviewProps {
  readonly state: ServerPreviewState;
  /** 区块名（空态与出错提示里用）。 */
  readonly title?: string | undefined;
  /** 渲染结果为空时的提示；缺省「还没有内容：在右侧检查器里设置」。 */
  readonly emptyText?: string | undefined;
}

/** 预览框：加载中 / 出错 / 空 / 正常四态。HTML 是服务端清洗并渲染过的。 */
export function ServerPreview(props: ServerPreviewProps): ComponentChildren {
  const { state } = props;
  const title = props.title ?? __("Preview.ThisBlock");
  if (state.error !== null) {
    return (
      <div class="npe-preview npe-preview--error" role="alert">
        <span class="npe-preview__icon">
          <Icon name="warning" size={16} />
        </span>
        <span>{state.error}</span>
        <button
          type="button"
          class="np-btn np-btn--sm"
          onMouseDown={(event) => event.preventDefault()}
          onClick={state.refresh}
        >
          {__("Preview.Retry")}
        </button>
      </div>
    );
  }
  if (state.html === null) {
    return (
      <div class="npe-preview npe-preview--loading" role="status">
        {__("Preview.RenderingPreview")}
      </div>
    );
  }
  if (state.html.trim() === "") {
    return (
      <div class="npe-preview npe-preview--empty">
        {props.emptyText ??
          sprintf(__("Preview.HasNoContentYetConfigureItInTheSettingsSidebar"), title)}
      </div>
    );
  }
  return (
    <>
      <PreviewStyles styles={state.styles} />
      <div
        class={state.loading ? "npe-preview is-stale" : "npe-preview"}
        // 服务端已按白名单清洗并渲染；画布里只展示，不可交互（样式里 pointer-events: none）
        dangerouslySetInnerHTML={{ __html: state.html }}
      />
    </>
  );
}
