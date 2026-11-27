/**
 * 媒体服务：画布与工具栏对媒体库、上传、嵌入解析、宿主选择器的全部依赖都收在这一个对象里。
 * 有宿主上下文时走 `{apiBase}/media`、`{apiBase}/embeds` 与 `window.npui.pickMedia`；
 * 没有（验证页、vitest）时用 `nullMediaService`：查不到、传不了、解析不了、选不了，界面据此退化。
 * 节点视图（图片 / 图集 / 视频 / 嵌入）与文件拖放 / 粘贴插件只认这个接口，测试里换成假的。
 */
import {
  __,
  mediaPicker,
  type MediaChoice,
  type MediaArtwork,
  type MediaDisplay,
  type MediaVariant,
  type PickOptions,
} from "@netpress/editor-sdk";
import type { MountContext } from "../context";
import { Capabilities } from "./capabilities";
import { isPublicationEmbedProvider } from "./publication-embed";

export type { MediaChoice, MediaDisplay, MediaVariant, PickOptions } from "@netpress/editor-sdk";

/** 媒体库里的一项（`GET /media/{id}` 的子集）。 */
export interface MediaInfo {
  readonly attachmentUrl?: string | undefined;
  readonly id: number;
  readonly url: string;
  readonly mimeType: string;
  readonly title: string;
  readonly alt: string;
  readonly fileName: string;
  readonly caption?: string | undefined;
  readonly artist?: string | undefined;
  readonly album?: string | undefined;
  readonly year?: number | undefined;
  readonly trackNumber?: string | undefined;
  readonly genre?: string | undefined;
  readonly durationSeconds?: number | undefined;
  readonly artwork?: MediaArtwork | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
  readonly animatedVideoUrl?: string | undefined;
  readonly animatedVideoPosterUrl?: string | undefined;
  /** 真生成了的派生档，按档名索引（`thumbnail` / `medium` / `large`……）。 */
  readonly variants?: Readonly<Record<string, MediaVariant>> | undefined;
  /** 这一次从媒体窗口选的「附件显示设置」；查媒体库得到的项没有（不缓存）。 */
  readonly display?: MediaDisplay | undefined;
}

export type EmbedAspect = "21-9" | "18-9" | "16-9" | "4-3" | "1-1" | "9-16" | "1-2";

/** 绑定到规范地址的播放器尺寸与类型。 */
export interface EmbedPlayback {
  readonly url: string;
  readonly width: number;
  readonly height: number;
  readonly kind: "video" | "rich";
  readonly aspect?: EmbedAspect | null;
}

/** 这些来源支持在作者提交时读取播放器数据。 */
export function supportsEmbedPlayback(provider: string): boolean {
  return provider === "youtube" || provider === "tiktok" || provider === "vimeo" || provider === "spotify" ||
    provider === "soundcloud" || provider === "mixcloud" || provider === "reverbnation" ||
    provider === "ted" || provider === "videopress" ||
    provider === "wordpress-tv" || provider === "pocket-casts" || provider === "speaker-deck" ||
    isPublicationEmbedProvider(provider);
}

/** 解析好的嵌入（`POST /embeds` 的回应）。 */
export interface EmbedInfo {
  readonly backgroundPlayerUrl?: string | null;
  readonly playback?: EmbedPlayback | null;
  readonly provider: string;
  readonly title: string | null;
  /** 规范化后的地址（存进区块属性的是它）。 */
  readonly url: string;
  /** 服务端按白名单生成的 iframe；画布里原样放进预览框。 */
  readonly html: string;
}

/** 上传进度（0–1）；浏览器 fetch 不报上传进度，所以只有 0 → 1 两档，界面按「上传中」显示。 */
export type UploadProgress = (fraction: number) => void;

/** 媒体服务。 */
export interface MediaService {
  /** 上传或媒体窗口关闭后通知附件派生预览重新读取。 */
  readonly changes?: EventTarget;
  /** 编辑页从站点媒体设置读取的默认图片尺寸；直接输入网址时使用。 */
  readonly defaultImageSize?: string;
  /** 能不能上传（有 media:upload 能力且有宿主）。 */
  readonly canUpload: boolean;
  /** 有没有宿主的选择器（window.npui.pickMedia）。 */
  readonly canPick: boolean;
  /** 正在编辑的内容 ID（上传 / 媒体窗口的「上传至」）；新建或不知道时 null。 */
  readonly attachedTo?: number | null | undefined;
  /** 按 ID 查媒体；查不到（删了、没权限、没宿主）给 null。同一 ID 只查一次。 */
  get(id: number): Promise<MediaInfo | null>;
  /** 上传一个文件；失败抛 Error，message 是能给用户看的一句话。 */
  upload(
    file: File,
    onProgress?: UploadProgress,
    metadata?: { readonly caption?: string; readonly signal?: AbortSignal; readonly blockId?: string | null },
  ): Promise<MediaInfo>;
  /** 解析嵌入；不支持给 null，网络错误抛 Error。按地址和是否请求作者尺寸分别缓存。 */
  resolveEmbed(url: string, includePlayback?: boolean): Promise<EmbedInfo | null>;
  /** 打开宿主的媒体选择器；取消给 null。 */
  pick(options?: PickOptions): Promise<readonly MediaInfo[] | null>;
}

// window.npui 的类型与取法在 @netpress/editor-sdk（host.ts），控件与这里共用
const picker = mediaPicker;

/** 没有宿主时的空服务。 */
export const nullMediaService: MediaService = {
  canUpload: false,
  get canPick() {
    return picker() !== undefined;
  },
  attachedTo: null,
  get: () => Promise.resolve(null),
  upload: () => Promise.reject(new Error(__("Service.UploadingIsNotAvailableHere"))),
  resolveEmbed: () => Promise.resolve(null),
  async pick(options) {
    const pick = picker();
    return pick ? ((await pick(options)) ?? []).map(fromChoice) : null;
  },
};

function fromChoice(choice: MediaChoice): MediaInfo {
  return {
    id: choice.id,
    url: choice.url ?? "",
    ...(choice.attachmentUrl ? { attachmentUrl: choice.attachmentUrl } : {}),
    mimeType: choice.mimeType ?? "",
    title: choice.title ?? "",
    alt: choice.alt ?? "",
    fileName: choice.fileName ?? "",
    caption: choice.caption,
    ...audioMetadata(choice),
    width: choice.width,
    height: choice.height,
    variants: choice.variants,
    // 「附件显示设置」：宿主给了这一块才有（非图片没有）
    display:
      choice.align !== undefined
        ? {
            align: choice.align,
            link: choice.link ?? "none",
            linkUrl: choice.linkUrl ?? "",
            size: choice.size ?? "full",
          }
        : undefined,
  };
}

/** 缓存里只留媒体本身，不留这一次的「附件显示设置」。 */
function withoutDisplay(info: MediaInfo): MediaInfo {
  if (!info.display) return info;
  const rest: Record<string, unknown> = { ...info };
  delete rest.display;
  return rest as unknown as MediaInfo;
}

/** 从媒体窗口选完的一项里，算属性要用到的那几个字段（MediaInfo 与控件的 MediaValue 都合得上）。 */
export interface PickedMedia {
  readonly id: number;
  readonly url?: string | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
  readonly variants?: Readonly<Record<string, MediaVariant>> | undefined;
  readonly display?: MediaDisplay | undefined;
}

/** 「附件显示设置」选的那一档的地址与宽高；没这一档（没生成、full）就是原件。 */
export function variantOf(
  media: PickedMedia,
  size: string | undefined,
): { url: string; width?: number | undefined; height?: number | undefined } {
  const variant = size !== undefined && size !== "full" ? media.variants?.[size] : undefined;
  if (variant) return { url: variant.url, width: variant.width, height: variant.height };
  return { url: media.url ?? "", width: media.width, height: media.height };
}

/**
 * 从媒体窗口选完图要写进 core/image 的属性：
 * src / width / height 取「尺寸」那一档，align 是「对齐方式」，link 按「链接到」（file 是原件地址，post 是附件页，custom 是填的那个）。
 * 没有「附件显示设置」（非图片、旧宿主）就只有地址与宽高。节点视图与检查器共用。
 */
export function imageAttrsFrom(media: PickedMedia): Record<string, unknown> {
  const display = media.display;
  const chosen = variantOf(media, display?.size);
  const patch: Record<string, unknown> = {
    media: media.id,
    src: chosen.url,
    width: chosen.width ?? null,
    height: chosen.height ?? null,
  };
  if (!display) return patch;
  patch.size = display.size;
  patch.align = display.align;
  patch.link =
    display.link === "file"
      ? (media.url ?? "")
      : display.link === "custom" || display.link === "post"
        ? display.linkUrl
        : "";
  return patch;
}

/** `GET /media/{id}` / `POST /media` 的回应。 */
interface MediaResponse {
  readonly animatedVideoUrl?: string | null;
  readonly animatedVideoPosterUrl?: string | null;
  readonly artist?: string | null;
  readonly album?: string | null;
  readonly year?: number | null;
  readonly trackNumber?: string | null;
  readonly genre?: string | null;
  readonly durationSeconds?: number | null;
  readonly artwork?: MediaArtwork | null;
  readonly link?: string | null;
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

function fromResponse(body: MediaResponse): MediaInfo {
  return {
    id: body.id,
    url: body.url,
    mimeType: body.mimeType,
    ...(body.link ? { attachmentUrl: body.link } : {}),
    title: body.title,
    alt: body.alt,
    fileName: body.fileName,
    caption: body.caption ?? undefined,
    ...audioMetadata(body),
    width: body.width ?? undefined,
    height: body.height ?? undefined,
    variants: body.variants,
    ...(body.animatedVideoUrl ? { animatedVideoUrl: body.animatedVideoUrl } : {}),
    ...(body.animatedVideoPosterUrl ? { animatedVideoPosterUrl: body.animatedVideoPosterUrl } : {}),
  };
}

/** 音频资料来自外部宿主或 API：逐字段收窄，封面只保留独立图片附件资料。 */
function audioMetadata(value: {
  readonly artist?: unknown;
  readonly album?: unknown;
  readonly year?: unknown;
  readonly trackNumber?: unknown;
  readonly genre?: unknown;
  readonly durationSeconds?: unknown;
  readonly artwork?: unknown;
}): Pick<
  MediaInfo,
  "artist" | "album" | "year" | "trackNumber" | "genre" | "durationSeconds" | "artwork"
> {
  const raw = value.artwork;
  const cover = typeof raw === "object" && raw !== null ? (raw as Record<string, unknown>) : null;
  const dimension = (size: unknown): number | undefined =>
    typeof size === "number" && Number.isFinite(size) && size > 0 ? size : undefined;
  return {
    artist: typeof value.artist === "string" ? value.artist : undefined,
    album: typeof value.album === "string" ? value.album : undefined,
    year:
      typeof value.year === "number" &&
      Number.isFinite(value.year) &&
      Number.isInteger(value.year) &&
      value.year >= 1 &&
      value.year <= 9999
        ? value.year
        : undefined,
    trackNumber: typeof value.trackNumber === "string" ? value.trackNumber : undefined,
    genre: typeof value.genre === "string" ? value.genre : undefined,
    durationSeconds: dimension(value.durationSeconds),
    artwork:
      cover &&
      typeof cover["id"] === "number" &&
      Number.isSafeInteger(cover["id"]) &&
      cover["id"] > 0 &&
      typeof cover["url"] === "string" &&
      cover["url"].length > 0
        ? {
            id: cover["id"],
            url: cover["url"],
            alt: typeof cover["alt"] === "string" ? cover["alt"] : "",
            width: dimension(cover["width"]),
            height: dimension(cover["height"]),
          }
        : undefined,
  };
}

/** Problem Details 里能给用户看的那句。 */
async function problemText(response: Response, fallback: string): Promise<string> {
  try {
    const body = (await response.json()) as { detail?: string; title?: string };
    return body.detail ?? body.title ?? fallback;
  } catch {
    return fallback;
  }
}

/** 建宿主上的媒体服务。 */
export function createMediaService(
  context: MountContext,
  fetcher: typeof fetch = (input, init) => fetch(input, init),
  attachedTo: number | null = null,
  defaultImageSize = "large",
): MediaService {
  const items = new Map<number, Promise<MediaInfo | null>>();
  const embeds = new Map<string, Promise<EmbedInfo | null>>();
  const changes = new EventTarget();
  const headers = (extra: Record<string, string> = {}) => ({
    Accept: "application/json",
    [context.csrf.header]: context.csrf.token,
    ...extra,
  });
  const canUpload = context.user.capabilities.includes(Capabilities.MediaUpload);

  return {
    changes,
    defaultImageSize,
    canUpload,
    get canPick() {
      return picker() !== undefined;
    },
    attachedTo,
    get(id) {
      let pending = items.get(id);
      if (!pending) {
        pending = (async () => {
          const response = await fetcher(`${context.apiBase}/media/${id}`, {
            credentials: "same-origin",
            headers: headers(),
          });
          if ([401, 403, 404].includes(response.status)) return null;
          if (!response.ok) throw new Error(String(response.status));
          return fromResponse((await response.json()) as MediaResponse);
        })().catch(() => {
          // 重试网络错误时重新请求；若期间已选到同 ID 的附件，保留更新后的缓存。
          if (items.get(id) === pending) items.delete(id);
          return null;
        });
        items.set(id, pending);
      }
      return pending;
    },
    async upload(file, onProgress, metadata) {
      if (!canUpload) throw new Error(__("Files.YouDoNotHavePermissionToUploadMedia"));
      onProgress?.(0);
      const form = new FormData();
      form.append("file", file, file.name);
      form.append("title", file.name.replace(/\.[^.]+$/, ""));
      if (metadata?.caption) form.append("caption", metadata.caption);
      // 「上传至」：在内容编辑器里传的文件挂到这篇内容上（WordPress 的 post_parent）
      if (attachedTo !== null && attachedTo > 0) form.append("attachedTo", String(attachedTo));
      let response: Response;
      try {
        response = await fetcher(`${context.apiBase}/media`, {
          method: "POST",
          credentials: "same-origin",
          headers: headers(),
          body: form,
          signal: metadata?.signal ?? null,
        });
      } catch {
        throw new Error(__("Service.UploadFailedNetworkUnavailable"));
      }
      if (!response.ok) throw new Error(await problemText(response, __("Files.UploadFailed")));
      const info = fromResponse((await response.json()) as MediaResponse);
      items.set(info.id, Promise.resolve(withoutDisplay(info)));
      onProgress?.(1);
      changes.dispatchEvent(new Event("change"));
      return info;
    },
    resolveEmbed(url, includePlayback = false) {
      const address = url.trim();
      const key = `${includePlayback}:${address}`;
      let pending = embeds.get(key);
      if (!pending) {
        pending = (async () => {
          const response = await fetcher(`${context.apiBase}/embeds`, {
            method: "POST",
            credentials: "same-origin",
            signal: AbortSignal.timeout(15000),
            headers: headers({ "Content-Type": "application/json" }),
            body: JSON.stringify({ url: address, ...(includePlayback ? { includePlayback } : {}) }),
          });
          if (response.status === 422 || response.status === 400) {
            embeds.delete(key);
            return null;
          }
          if (!response.ok)
            throw new Error(await problemText(response, __("Service.CouldNotResolveThisURL")));
          const body = (await response.json()) as EmbedInfo;
          if (includePlayback && !body.playback && supportsEmbedPlayback(body.provider))
            embeds.delete(key);
          return {
            provider: body.provider,
            html: body.html,
            title: body.title,
            url: body.url,
            ...(body.backgroundPlayerUrl ? { backgroundPlayerUrl: body.backgroundPlayerUrl } : {}),
            ...(includePlayback && body.playback ? { playback: body.playback } : {}),
          };
        })();
        // 失败不缓存：下次再试
        pending.catch(() => embeds.delete(key));
        embeds.set(key, pending);
      }
      return pending;
    },
    async pick(options) {
      const pick = picker();
      if (!pick) return null;
      let chosen;
      try {
        chosen = await pick(
          attachedTo !== null && attachedTo > 0 ? { ...options, attachedTo } : options,
        );
      } finally {
        // 取消选择前也可能已上传、删除或修改附件，下一次读取必须看到实际媒体库。
        items.clear();
        changes.dispatchEvent(new Event("change"));
      }
      if (!chosen) return null;
      const infos = chosen.map(fromChoice);
      // 缓存里不留这一次的「附件显示设置」：它是插入时的选择，不是媒体本身
      for (const info of infos) items.set(info.id, Promise.resolve(withoutDisplay(info)));
      return infos;
    },
  };
}
