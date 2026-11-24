/**
 * 样板服务（WordPress 的区块样板与同步样板 wp_block）：插入器的「样板」页签、同步样板的节点视图与工具栏对服务端的依赖都在这里。
 * - `GET {apiBase}/patterns`：主题 / 插件登记的样板、用户样板（同步与否）与分类；主题启用时另取 WordPress.org 目录；
 * - `POST {apiBase}/blocks/render` 带 `tree`：整棵树的服务端预览（插入器里样板的缩略图），同样的树只渲染一次；
 * - `GET {apiBase}/content/pattern/{id}`：读原样板（「脱离同步」）；
 * - `POST {apiBase}/content/pattern`：创建样板；分类通过既有术语接口创建或复用，失败时保留表单供重试。
 * 没有宿主（验证页、vitest）时用 nullPatternService：列表是空的，预览、读、建都失败，界面据此退化。测试里换成 testing.ts 的假服务。
 */
import { __, ApiError, apiFetch, type Block, type BlockTree } from "@netpress/editor-sdk";
import type { MountContext } from "../context";

/** 样板从哪来。 */
export type PatternSource = "theme" | "plugin" | "user" | "pattern-directory/core" | "pattern-directory/featured";

/** 列表里的一个样板（`GET /patterns` 的 items）。 */
export interface PatternInfo {
  /** 服务端针对当前用户和原样板对象确认的编辑权限；旧宿主缺省不开放入口。 */
  readonly canEdit?: boolean;
  /** 唯一名：`主题/名字`、`user/{id}`。 */
  readonly name: string;
  readonly title: string;
  readonly description: string | null;
  /** 分类名（slug）。 */
  readonly categories: readonly string[];
  readonly keywords: readonly string[];
  /** 注册样板适配的区块或模板区域；旧版宿主可能省略。 */
  readonly blockTypes?: readonly string[];
  /** 缩略预览的排版宽度（CSS 像素）；旧版宿主可能省略。 */
  readonly viewportWidth?: number | undefined;
  readonly source: PatternSource;
  /** 同步样板（只有用户样板可能是）：插进来的是一个 core/pattern-ref，不是区块副本。 */
  readonly synced: boolean;
  /** 用户样板的内容 ID；主题 / 插件的没有。 */
  readonly id: number | null;
  readonly content: BlockTree;
}

/** 样板分类。 */
export interface PatternCategory {
  readonly name: string;
  readonly label: string;
  /** pattern-category 分类法里同 slug 的术语；还没有为 null（创建样板时先建）。 */
  readonly termId: number | null;
}

/** `GET /patterns` 的回应。 */
export interface PatternList {
  readonly items: readonly PatternInfo[];
  readonly categories: readonly PatternCategory[];
}

/** 既有引用可能指向插入器列表之外的原件。 */
export type PatternReferenceInfo = Pick<PatternInfo, "title" | "canEdit">;

/** 要创建的样板。 */
export interface NewPattern {
  readonly title: string;
  readonly synced: boolean;
  readonly blocks: readonly Block[];
  /** 已有分类名（slug）或新输入的分类显示名称。 */
  readonly categories: readonly string[];
}

/** 样板服务。 */
export interface PatternService {
  /** 有没有能读取样板的宿主。 */
  readonly available: boolean;
  /** 宿主是否授权创建用户样板。 */
  readonly canCreate: boolean;
  /** 取列表：第一次真发请求，之后给同一份；失败不缓存，下次再试。 */
  list(): Promise<PatternList>;
  /** 已经取回来的列表；还没取过（或正在取）给 null。 */
  loaded(): PatternList | null;
  /** 列表变了，或一个已保存的原样板需要更新；返回退订函数。 */
  subscribe(listener: (changedId?: number) => void): () => void;
  /** 清理旧预览和授权结果，更新已使用的列表及引用。 */
  refresh(id: number): void;
  /** 整棵树的服务端预览 HTML；按树与投影类型复用。 */
  preview(tree: BlockTree, patternThumbnail?: boolean): Promise<string>;
  /** 读原样板的区块树。引用内编辑要求原件已公开，与服务端预览一致。 */
  read(id: number, publishedOnly?: boolean): Promise<BlockTree>;
  reference(id: number): Promise<PatternReferenceInfo>;
  readForDetach(id: number): Promise<BlockTree>;
  /** 创建样板，新的一项进内存里的列表；失败抛 Error，message 能给用户看。 */
  create(pattern: NewPattern): Promise<PatternInfo>;
}

/** 同步样板引用块的类型名（服务端的核心区块，本地镜像里没有）。 */
export const PATTERN_REF = "core/pattern-ref";

/** 用户样板分类的分类法。 */
export const PATTERN_TAXONOMY = "pattern-category";

/** 样板在后台的编辑页（「编辑原样板」）。 */
export function patternEditUrl(id: number): string {
  return `/admin/content/pattern/${id}?editor=block`;
}

/** 列表里按内容 ID 找用户样板。 */
export function findPattern(list: PatternList | null, id: number): PatternInfo | undefined {
  return list?.items.find((item) => item.id === id);
}

const EMPTY_TREE: BlockTree = { v: 1, blocks: [] };
const EMPTY_LIST: PatternList = { items: [], categories: [] };

/** 没有宿主时的空服务。 */
export const nullPatternService: PatternService = {
  available: false,
  canCreate: false,
  list: () => Promise.resolve(EMPTY_LIST),
  loaded: () => null,
  subscribe: () => () => {},
  refresh: () => {},
  preview: () => Promise.reject(new Error(__("Service.PreviewIsNotAvailableHere"))),
  read: () => Promise.reject(new Error(__("Service.PatternsCannotBeLoadedHere"))),
  reference: () => Promise.reject(new Error(__("Service.PatternsCannotBeLoadedHere"))),
  readForDetach: () => Promise.reject(new Error(__("Service.PatternsCannotBeLoadedHere"))),
  create: () => Promise.reject(new Error(__("Service.PatternsCannotBeCreatedHere"))),
};

function strings(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((x): x is string => typeof x === "string") : [];
}

/** 回应里的区块树；不像树的给空树。 */
export function readTree(value: unknown): BlockTree {
  const blocks = (value as { blocks?: unknown } | null | undefined)?.blocks;
  return Array.isArray(blocks) ? { v: 1, blocks: blocks as Block[] } : EMPTY_TREE;
}

function readSource(value: unknown): PatternSource {
  return value === "user" || value === "plugin" || value === "pattern-directory/core" || value === "pattern-directory/featured" ? value : "theme";
}

/** `GET /patterns` 的回应 → 列表（缺的字段补上；同步只认有 ID 的用户样板）。 */
export function readList(body: unknown): PatternList {
  const raw = (body ?? {}) as { items?: unknown; categories?: unknown };
  const items: PatternInfo[] = [];
  for (const entry of Array.isArray(raw.items) ? raw.items : []) {
    const item = entry as Record<string, unknown>;
    if (typeof item.name !== "string") continue;
    const source = readSource(item.source);
    const id = typeof item.id === "number" ? item.id : null;
    items.push({
      name: item.name,
      title: typeof item.title === "string" && item.title !== "" ? item.title : item.name,
      description: typeof item.description === "string" ? item.description : null,
      categories: strings(item.categories),
      keywords: strings(item.keywords),
      blockTypes: strings(item.blockTypes),
      viewportWidth: typeof item.viewportWidth === "number" && Number.isInteger(item.viewportWidth) && item.viewportWidth > 0
        ? item.viewportWidth : undefined,
      source,
      canEdit: source === "user" && id !== null && item.canEdit === true,
      synced: item.synced === true && source === "user" && id !== null,
      id,
      content: readTree(item.content),
    });
  }
  const categories: PatternCategory[] = [];
  for (const entry of Array.isArray(raw.categories) ? raw.categories : []) {
    const category = entry as Record<string, unknown>;
    if (typeof category.name !== "string") continue;
    categories.push({
      name: category.name,
      label: typeof category.label === "string" ? category.label : category.name,
      termId: typeof category.termId === "number" ? category.termId : null,
    });
  }
  return { items, categories };
}

export interface PatternServiceOptions {
  /** 正在编辑的内容（样板筛选与默认整树预览上下文）。 */
  readonly contentId?: number | null | undefined;
  readonly contentType?: string | null | undefined;
  /** 独立区域有样板筛选类型，但没有关联的内容记录。 */
  readonly previewContext?: { readonly templateSlug: string } | undefined;
  /** 测试里换掉。 */
  readonly fetcher?: typeof fetch | undefined;
}

/** 建宿主上的样板服务。 */
export function createPatternService(
  context: MountContext,
  options: PatternServiceOptions = {},
): PatternService {
  const listeners = new Set<(changedId?: number) => void>();
  const previews = new Map<string, Promise<string>>();
  const references = new Map<number, Promise<PatternReferenceInfo>>();
  let current: PatternList | null = null;
  let pending: Promise<PatternList> | null = null;
  let directory: Promise<PatternList> | null = null;
  let generation = 0;
  const notify = (changedId?: number) => {
    for (const listener of listeners) listener(changedId);
  };
  // 带 cookie 与防伪头；网络不通（不是服务端回的错）换成一句能给用户看的话
  const request = async <T>(path: string, init: { method?: string; body?: unknown } = {}) => {
    try {
      return await apiFetch<T>(context, `${context.apiBase}${path}`, {
        ...init,
        fetcher: options.fetcher,
      });
    } catch (error) {
      if (error instanceof ApiError) throw error;
      throw new Error(__("Service.NetworkUnavailablePleaseTryAgainLater"));
    }
  };

  const loadDirectory = (requested: number) => {
    directory ??= request<unknown>("/patterns/directory").then(readList).catch(() => {
      directory = null;
      return EMPTY_LIST;
    });
    void directory.then((remote) => {
      if (requested !== generation || !current || !remote.items.length) return;
      const local = current.items;
      const names = new Set(local.map((item) => item.name));
      current = { ...current, items: [
        ...local.filter((item) => item.source !== "user"),
        ...remote.items.filter((item) => !names.has(item.name)),
        ...local.filter((item) => item.source === "user"),
      ] };
      notify();
    });
  };

  const list = (): Promise<PatternList> => {
    if (current) return Promise.resolve(current);
    // 带上正在编辑的类型：服务端去掉只给别的类型用的样板（WordPress 的 postTypes）
    const query = options.contentType ? `?type=${encodeURIComponent(options.contentType)}` : "";
    const requested = generation;
    pending ??= request<unknown>(`/patterns${query}`).then(
      (body) => {
        if (requested !== generation) return list();
        const next = readList(body);
        current = next;
        pending = null;
        notify();
        if ((body as { directoryAvailable?: boolean } | null)?.directoryAvailable === true) loadDirectory(requested);
        return next;
      },
      (error: unknown) => {
        if (requested === generation) pending = null;
        throw error;
      },
    );
    return pending;
  };

  return {
    available: true,
    canCreate: context.user.canCreatePatterns === true,
    list,
    loaded: () => current,
    subscribe(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    refresh(id) {
      const usedList = current !== null || pending !== null;
      generation++;
      current = null;
      pending = null;
      previews.clear();
      references.delete(id);
      notify(id);
      if (usedList) void list().catch(() => {});
    },
    preview(tree, patternThumbnail = false) {
      const key = JSON.stringify([patternThumbnail, tree]);
      let found = previews.get(key);
      if (!found) {
        const rendering = request<{ html?: string; styles?: string[] }>("/blocks/render", {
          method: "POST",
          body: {
            tree,
            ...(patternThumbnail && { patternThumbnail }),
            context: options.previewContext ?? {
              contentId: options.contentId ?? null,
              contentType: options.contentType ?? null,
            },
          },
        }).then((body) => {
          const styles = body.styles?.length
            ? `<style>${body.styles.join("\n").replace(/<\/style/gi, "<\\/style")}</style>`
            : "";
          return styles + (body.html ?? "");
        });
        // 失败不留在缓存里，下次再发
        rendering.catch(() => {
          if (previews.get(key) === rendering) previews.delete(key);
        });
        if (previews.size >= 64) {
          const oldest = previews.keys().next().value;
          if (oldest !== undefined) previews.delete(oldest);
        }
        previews.set(key, rendering);
        found = rendering;
      }
      return found;
    },
    async read(id, publishedOnly) {
      const body = await request<{ body?: unknown; status?: string; protected?: boolean }>(`/content/pattern/${id}`);
      if (publishedOnly && (body.status !== "published" || body.protected === true)) return EMPTY_TREE;
      return readTree(body.body);
    },
    reference(id) {
      let info = references.get(id);
      if (!info) {
        info = request<PatternReferenceInfo & { status?: string }>(`/content/pattern/${id}?context=edit`).then(source => ({
          title: source.title,
          canEdit: source.canEdit === true && source.status !== "trashed",
        })).catch(error => {
          if (references.get(id) === info) references.delete(id);
          throw error;
        });
        references.set(id, info);
      }
      return info;
    },
    async readForDetach(id) {
      const body = await request<{ body?: unknown; status?: string; canEdit?: boolean }>(`/content/pattern/${id}?context=edit`);
      if (body.canEdit !== true || body.status === "trashed") throw new Error(__("Segments.CouldNotRetrieveTheOriginalPattern"));
      return readTree(body.body);
    },
    async create(pattern) {
      await list();
      const termIds: number[] = [];
      const kept: string[] = [];
      for (const name of pattern.categories) {
        let category = current?.categories.find((c) => c.name === name || c.label === name);
        if (!category || category.termId === null) {
          const term = await request<{ id: number; slug: string; name: string }>(
            `/terms/${PATTERN_TAXONOMY}`,
            {
              method: "POST",
              body: { name: category?.label ?? name, ...(category ? { slug: category.name } : {}) },
            },
          );
          const previous = category;
          category = { name: term.slug, label: term.name, termId: term.id };
          if (current) {
            const saved = category;
            current = {
              ...current,
              categories: previous
                ? current.categories.map((c) => (c === previous ? saved : c))
                : [...current.categories, saved],
            };
          }
        }
        if (category.termId !== null && !termIds.includes(category.termId)) {
          termIds.push(category.termId);
          kept.push(category.name);
        }
      }
      const created = await request<{ id?: unknown; title?: unknown; body?: unknown }>(
        "/content/pattern",
        {
          method: "POST",
          body: {
            title: pattern.title,
            status: "published",
            body: { v: 1, blocks: pattern.blocks },
            fields: { sync_status: pattern.synced ? "synced" : "unsynced" },
            ...(termIds.length > 0 ? { terms: { [PATTERN_TAXONOMY]: termIds } } : {}),
          },
        },
      );
      if (typeof created.id !== "number")
        throw new Error(__("Service.CouldNotCreateThePatternTheServerDidNotReturn"));
      const tree = readTree(created.body);
      const info: PatternInfo = {
        name: `user/${created.id}`,
        title:
          typeof created.title === "string" && created.title !== "" ? created.title : pattern.title,
        description: null,
        categories: kept,
        keywords: [],
        source: "user",
        synced: pattern.synced,
        id: created.id,
        content: tree.blocks.length > 0 ? tree : { v: 1, blocks: pattern.blocks },
      };
      // 创建成功不等于有原文编辑权；对象授权以列表的独立结果为准，失败不重复创建。
      try {
        const query = options.contentType ? `?type=${encodeURIComponent(options.contentType)}` : "";
        const verified = readList(await request<unknown>(`/patterns${query}`));
        const own = findPattern(verified, created.id);
        if (own) Object.assign(info, { canEdit: own.canEdit === true });
      } catch { /* 创建已经成功；权限无法确认时保持隐藏。 */ }
      if (current) current = { ...current, items: [...current.items, info] };
      notify();
      return info;
    },
  };
}
