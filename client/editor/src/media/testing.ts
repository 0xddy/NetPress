/**
 * 测试用的假媒体服务：按表回答查询 / 解析 / 选择，上传按给定的函数回答；记录每次调用。
 */
import type { EmbedInfo, MediaInfo, MediaService, PickOptions } from "./service";

export interface FakeMediaOptions {
  /** 媒体库里有的项（按 ID）。 */
  readonly items?: Readonly<Record<number, MediaInfo>> | undefined;
  /** 地址 → 嵌入；没列的地址给 null。 */
  readonly embeds?: Readonly<Record<string, EmbedInfo | null>> | undefined;
  /** 每次 pick 依次返回的结果（用完给 null = 取消）。 */
  readonly picks?: readonly (readonly MediaInfo[] | null)[] | undefined;
  readonly canUpload?: boolean | undefined;
  readonly canPick?: boolean | undefined;
  /** 上传怎么回答；缺省造一个新项。 */
  readonly upload?: ((file: File) => Promise<MediaInfo>) | undefined;
}

export interface FakeMediaService extends MediaService {
  /** 调用记录：`get:5`、`upload:a.png`、`embed:https://…`、`pick:image/`。 */
  readonly calls: string[];
}

/** 造一个媒体项。 */
export function mediaInfo(id: number, partial: Partial<MediaInfo> = {}): MediaInfo {
  return {
    id,
    url: `/media/${id}.png`,
    mimeType: "image/png",
    title: `图 ${id}`,
    alt: "",
    fileName: `${id}.png`,
    width: 800,
    height: 600,
    ...partial,
  };
}

/** 建假服务。 */
export function fakeMediaService(options: FakeMediaOptions = {}): FakeMediaService {
  const calls: string[] = [];
  const picks = [...(options.picks ?? [])];
  let nextId = 1000;
  return {
    calls,
    canUpload: options.canUpload ?? true,
    canPick: options.canPick ?? true,
    get(id) {
      calls.push(`get:${id}`);
      return Promise.resolve(options.items?.[id] ?? null);
    },
    upload(file, onProgress) {
      calls.push(`upload:${file.name}`);
      onProgress?.(0);
      if (options.upload) return options.upload(file);
      nextId += 1;
      return Promise.resolve(
        mediaInfo(nextId, {
          url: `/media/${file.name}`,
          fileName: file.name,
          mimeType: file.type,
        }),
      );
    },
    resolveEmbed(url) {
      calls.push(`embed:${url}`);
      return Promise.resolve(options.embeds?.[url] ?? null);
    },
    pick(pickOptions?: PickOptions) {
      calls.push(`pick:${pickOptions?.mime ?? ""}${pickOptions?.multiple ? "+" : ""}`);
      return Promise.resolve(picks.shift() ?? null);
    },
  };
}
