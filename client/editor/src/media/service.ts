/**
 * 媒体服务：画布与工具栏对媒体库、上传、嵌入解析、宿主选择器的全部依赖都收在这一个对象里。
 * 有宿主上下文时走 `{apiBase}/media`、`{apiBase}/embeds` 与 `window.npui.pickMedia`；
 * 没有（验证页、vitest）时用 `nullMediaService`：查不到、传不了、解析不了、选不了，界面据此退化。
 * 节点视图（图片 / 图集 / 视频 / 嵌入）与文件拖放 / 粘贴插件只认这个接口，测试里换成假的。
 */
import type { MountContext } from "../context";
import { Capabilities } from "./capabilities";

/** 媒体库里的一项（`GET /media/{id}` 的子集）。 */
export interface MediaInfo {
  readonly id: number;
  readonly url: string;
  readonly mimeType: string;
  readonly title: string;
  readonly alt: string;
  readonly fileName: string;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
}

/** 解析好的嵌入（`POST /embeds` 的回应）。 */
export interface EmbedInfo {
  readonly provider: string;
  readonly title: string | null;
  /** 规范化后的地址（存进区块属性的是它）。 */
  readonly url: string;
  /** 服务端按白名单生成的 iframe；画布里原样放进预览框。 */
  readonly html: string;
}

/** 上传进度（0–1）；浏览器 fetch 不报上传进度，所以只有 0 → 1 两档，界面按「上传中」显示。 */
export type UploadProgress = (fraction: number) => void;

/** 选择器的选项（与 npui 的 PickOptions 一致）。 */
export interface PickOptions {
  /** MIME 前缀（`image/`、`video/`）。 */
  readonly mime?: string | undefined;
  readonly multiple?: boolean | undefined;
}

/** 媒体服务。 */
export interface MediaService {
  /** 能不能上传（有 media:upload 能力且有宿主）。 */
  readonly canUpload: boolean;
  /** 有没有宿主的选择器（window.npui.pickMedia）。 */
  readonly canPick: boolean;
  /** 按 ID 查媒体；查不到（删了、没权限、没宿主）给 null。同一 ID 只查一次。 */
  get(id: number): Promise<MediaInfo | null>;
  /** 上传一个文件；失败抛 Error，message 是能给用户看的一句话。 */
  upload(file: File, onProgress?: UploadProgress): Promise<MediaInfo>;
  /** 把地址解析成嵌入；不支持的地址给 null；网络错误抛 Error。同一地址只解析一次。 */
  resolveEmbed(url: string): Promise<EmbedInfo | null>;
  /** 打开宿主的媒体选择器；取消给 null。 */
  pick(options?: PickOptions): Promise<readonly MediaInfo[] | null>;
}

/** npui 选择器交回来的一项（npui 的 MediaChoice，只声明用得到的字段）。 */
export interface MediaChoice {
  readonly id: number;
  readonly url?: string | undefined;
  readonly thumbUrl?: string | undefined;
  readonly title?: string | undefined;
  readonly fileName?: string | undefined;
  readonly alt?: string | undefined;
  readonly mimeType?: string | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
}

declare global {
  interface Window {
    /** 后台的 NP/UI 行为层；编辑器只用媒体选择器。 */
    npui?:
      | {
          readonly pickMedia?: (options?: PickOptions) => Promise<readonly MediaChoice[] | null>;
        }
      | undefined;
  }
}

function picker(): ((options?: PickOptions) => Promise<readonly MediaChoice[] | null>) | undefined {
  return typeof window === "undefined" ? undefined : window.npui?.pickMedia;
}

/** 没有宿主时的空服务。 */
export const nullMediaService: MediaService = {
  canUpload: false,
  get canPick() {
    return picker() !== undefined;
  },
  get: () => Promise.resolve(null),
  upload: () => Promise.reject(new Error("这里不能上传")),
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
    mimeType: choice.mimeType ?? "",
    title: choice.title ?? "",
    alt: choice.alt ?? "",
    fileName: choice.fileName ?? "",
    width: choice.width,
    height: choice.height,
  };
}

/** `GET /media/{id}` / `POST /media` 的回应。 */
interface MediaResponse {
  readonly id: number;
  readonly url: string;
  readonly mimeType: string;
  readonly title: string;
  readonly alt: string;
  readonly fileName: string;
  readonly width: number | null;
  readonly height: number | null;
}

function fromResponse(body: MediaResponse): MediaInfo {
  return {
    id: body.id,
    url: body.url,
    mimeType: body.mimeType,
    title: body.title,
    alt: body.alt,
    fileName: body.fileName,
    width: body.width ?? undefined,
    height: body.height ?? undefined,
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
): MediaService {
  const items = new Map<number, Promise<MediaInfo | null>>();
  const embeds = new Map<string, Promise<EmbedInfo | null>>();
  const headers = (extra: Record<string, string> = {}) => ({
    Accept: "application/json",
    [context.csrf.header]: context.csrf.token,
    ...extra,
  });
  const canUpload = context.user.capabilities.includes(Capabilities.MediaUpload);

  return {
    canUpload,
    get canPick() {
      return picker() !== undefined;
    },
    get(id) {
      let pending = items.get(id);
      if (!pending) {
        pending = (async () => {
          try {
            const response = await fetcher(`${context.apiBase}/media/${id}`, {
              credentials: "same-origin",
              headers: headers(),
            });
            if (!response.ok) return null;
            return fromResponse((await response.json()) as MediaResponse);
          } catch {
            // 网络错了也当查不到：界面给「找不到」态，用户可以更换
            return null;
          }
        })();
        items.set(id, pending);
      }
      return pending;
    },
    async upload(file, onProgress) {
      if (!canUpload) throw new Error("你没有上传媒体的权限");
      onProgress?.(0);
      const form = new FormData();
      form.append("file", file, file.name);
      form.append("title", file.name.replace(/\.[^.]+$/, ""));
      let response: Response;
      try {
        response = await fetcher(`${context.apiBase}/media`, {
          method: "POST",
          credentials: "same-origin",
          headers: headers(),
          body: form,
        });
      } catch {
        throw new Error("上传失败：网络不通");
      }
      if (!response.ok) throw new Error(await problemText(response, "上传失败"));
      const info = fromResponse((await response.json()) as MediaResponse);
      items.set(info.id, Promise.resolve(info));
      onProgress?.(1);
      return info;
    },
    resolveEmbed(url) {
      const key = url.trim();
      let pending = embeds.get(key);
      if (!pending) {
        pending = (async () => {
          const response = await fetcher(`${context.apiBase}/embeds`, {
            method: "POST",
            credentials: "same-origin",
            headers: headers({ "Content-Type": "application/json" }),
            body: JSON.stringify({ url: key }),
          });
          if (response.status === 422 || response.status === 400) return null;
          if (!response.ok) throw new Error(await problemText(response, "解析不了这个地址"));
          const body = (await response.json()) as {
            provider: string;
            html: string;
            title: string | null;
            url: string;
          };
          return { provider: body.provider, html: body.html, title: body.title, url: body.url };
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
      const chosen = await pick(options);
      if (!chosen) return null;
      const infos = chosen.map(fromChoice);
      for (const info of infos) items.set(info.id, Promise.resolve(info));
      return infos;
    },
  };
}
