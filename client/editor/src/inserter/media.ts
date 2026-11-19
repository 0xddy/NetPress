/**
 * 插入器「媒体」页签的数据（WordPress 的 inserter media categories）：附加的图片（这篇内容上传的）、图片、视频、音频，
 * 都从媒体库查（GET {apiBase}/media，按 MIME 前缀、搜索词、上传至筛）。媒体服务（media/service.ts）只有按 ID 查，
 * 列表在这里直接调接口。分类只列有东西的（同 WP：先各查一条看总数），附加的图片在内容已经存过（有 ID）时才列。
 */
import { __, apiFetch } from "@netpress/editor-sdk";
import type { MountContext } from "../context";
import { imageAttrsFrom, type MediaInfo, type MediaVariant } from "../media/service";

/** 媒体分类。 */
export interface MediaCategory {
  readonly key: string;
  /** 分类名（列表与面板标题）。 */
  readonly label: string;
  /** 面板里搜索框的名字。 */
  readonly searchLabel: string;
  /** MIME 前缀。 */
  readonly mime: string;
  /** 点一项插的区块。 */
  readonly block: string;
  /** 只列挂在当前内容上的。 */
  readonly attached?: boolean | undefined;
}

/** 全部媒体分类（按 WP 的顺序）；没有对应区块的分类不列。 */
export const MEDIA_CATEGORIES: readonly MediaCategory[] = [
  {
    key: "attached",
    get label() {
      return __("Media.AttachedImages");
    },
    get searchLabel() {
      return __("Media.SearchAttachments");
    },
    mime: "image/",
    block: "core/image",
    attached: true,
  },
  {
    key: "image",
    get label() {
      return __("Image.Image");
    },
    get searchLabel() {
      return __("Media.SearchImages");
    },
    mime: "image/",
    block: "core/image",
  },
  {
    key: "video",
    get label() {
      return __("Video.Video");
    },
    get searchLabel() {
      return __("Media.SearchVideos");
    },
    mime: "video/",
    block: "core/video",
  },
  {
    key: "audio",
    get label() {
      return __("Media.Audio");
    },
    get searchLabel() {
      return __("Media.SearchAudio");
    },
    mime: "audio/",
    block: "core/audio",
  },
  {
    key: "openverse",
    label: "Openverse",
    get searchLabel() {
      return __("Openverse.SearchImages");
    },
    mime: "image/",
    block: "core/image",
  },
];

/** 查询。 */
export interface MediaQuery {
  readonly mime: string;
  readonly search?: string | undefined;
  readonly attachedTo?: number | null | undefined;
  readonly pageSize?: number | undefined;
  readonly page?: number | undefined;
}

/** `GET /media` 的一项（只取用得到的字段）。 */
interface MediaResponse {
  readonly id: number;
  readonly url: string;
  readonly mimeType: string;
  readonly title: string;
  readonly alt: string;
  readonly fileName: string;
  readonly width: number | null;
  readonly height: number | null;
  readonly caption?: string | null;
  readonly variants?: Readonly<Record<string, MediaVariant>>;
}

/** 一页结果。 */
export interface MediaPage {
  readonly items: readonly MediaInfo[];
  readonly total: number;
}

/** 列表请求的地址。 */
export function mediaUrl(apiBase: string, query: MediaQuery): string {
  const params = new URLSearchParams();
  params.set("mime", query.mime);
  if (query.search && query.search.trim() !== "") params.set("search", query.search.trim());
  if (query.attachedTo !== null && query.attachedTo !== undefined && query.attachedTo > 0)
    params.set("attachedTo", String(query.attachedTo));
  params.set("pageSize", String(query.pageSize ?? 30));
  if (query.page && query.page > 1) params.set("page", String(query.page));
  return `${apiBase}/media?${params.toString()}`;
}

/** 更新真实附件关系；服务端以 PATCH 校验媒体编辑权限和目标内容。 */
export async function attachMedia(
  context: Pick<MountContext, "apiBase" | "csrf">,
  id: number,
  attachedTo: number,
): Promise<void> {
  await apiFetch(context, `${context.apiBase}/media/${id}`, {
    method: "PATCH",
    body: { attachedTo },
  });
}

/** 查媒体库。 */
export async function listMedia(
  context: Pick<MountContext, "apiBase" | "csrf">,
  query: MediaQuery,
  fetcher?: typeof fetch,
): Promise<MediaPage> {
  const body = await apiFetch<{ items: readonly MediaResponse[]; total: number }>(
    context,
    mediaUrl(context.apiBase, query),
    fetcher ? { fetcher } : {},
  );
  return {
    total: body.total,
    items: body.items.map((item) => ({
      id: item.id,
      url: item.url,
      mimeType: item.mimeType,
      title: item.title,
      alt: item.alt,
      fileName: item.fileName,
      caption: item.caption ?? undefined,
      width: item.width ?? undefined,
      height: item.height ?? undefined,
      variants: item.variants,
    })),
  };
}

/** 网格里的缩略图地址：中等档、缩略图档，都没有就原件。 */
export function thumbnailOf(media: MediaInfo): string {
  return media.variants?.medium?.url ?? media.variants?.thumbnail?.url ?? media.url;
}

/** 插这一项要写进区块的属性（图片：媒体 ID、地址、宽高、替代文本；视频 / 音频：媒体 ID 与地址）。 */
export function mediaAttrs(block: string, media: MediaInfo): Record<string, unknown> {
  if (block === "core/image") {
    const attrs = imageAttrsFrom({
      id: media.id,
      url: media.url,
      width: media.width,
      height: media.height,
      variants: media.variants,
    });
    if (media.alt) attrs.alt = media.alt;
    return attrs;
  }
  return {
    media: media.id,
    src: media.url,
    ...(block === "core/video" ? { playsInline: false } : {}),
  };
}

/** 按 MIME 找该插的分类（「打开媒体库」选回来的）。 */
export function categoryForMime(mimeType: string): MediaCategory | undefined {
  return MEDIA_CATEGORIES.find(
    (c) => !c.attached && c.key !== "openverse" && mimeType.startsWith(c.mime),
  );
}
