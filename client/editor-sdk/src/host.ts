/**
 * 宿主（后台页面）挂在 window 上给编辑器与插件模块用的东西：NP/UI 的媒体选择器。
 * 声明只写这一份；编辑器与控件都从这里拿。
 */

import type { ClassicShortcodeApi } from "./classic.js";

/** 一档派生尺寸（npui 的 MediaVariant）。 */
export interface MediaVariant {
  readonly url: string;
  readonly width: number;
  readonly height: number;
}

/** 媒体窗口「附件显示设置」里选的四项（npui 的 AttachmentDisplay）。 */
export interface MediaDisplay {
  /** 对齐：`left` / `center` / `right` / `none`。 */
  readonly align: string;
  /** 链接到：`none` / `file` / `post`（附件页）/ `custom`。 */
  readonly link: string;
  /** 链接到 `custom` 时是填的地址，`post` 时是附件页的地址。 */
  readonly linkUrl: string;
  /** 尺寸档名：`thumbnail` / `medium` / `large` / `full`。 */
  readonly size: string;
}

/** 音频封面对应的独立图片附件。 */
export interface MediaArtwork {
  readonly id: number;
  readonly url: string;
  readonly alt: string;
  readonly width?: number | null | undefined;
  readonly height?: number | null | undefined;
}

/** 选择器交回来的一项（npui 的 MediaChoice，只声明用得到的字段）。 */
export interface MediaChoice {
  /** 附件页的站点固定链接，与本次选择的链接目标分开。 */
  readonly attachmentUrl?: string | undefined;
  readonly id: number;
  readonly url?: string | undefined;
  readonly thumbUrl?: string | undefined;
  readonly title?: string | undefined;
  readonly fileName?: string | undefined;
  readonly alt?: string | undefined;
  readonly caption?: string | undefined;
  readonly artist?: string | undefined;
  readonly album?: string | undefined;
  readonly year?: number | undefined;
  readonly trackNumber?: string | undefined;
  readonly genre?: string | undefined;
  readonly durationSeconds?: number | undefined;
  readonly artwork?: MediaArtwork | undefined;
  readonly mimeType?: string | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
  /** 真生成了的派生档，按档名索引；非图片是空的。 */
  readonly variants?: Readonly<Record<string, MediaVariant>> | undefined;
  readonly align?: string | undefined;
  readonly link?: string | undefined;
  readonly linkUrl?: string | undefined;
  readonly size?: string | undefined;
}

/** 选择器的选项。 */
export interface PickOptions {
  /** MIME 前缀（`image/`、`video/`）。 */
  readonly mime?: string | undefined;
  /** 允许的 MIME 前缀列表，选择器按任一前缀查询和上传，如封面的图片与视频。 */
  readonly mimePrefixes?: readonly string[] | undefined;
  readonly multiple?: boolean | undefined;
  /** 窗口标题（缺省「选择或上传媒体」，WordPress 的「添加媒体」「特色图片」由调用方给）。 */
  readonly title?: string | undefined;
  /** 主按钮文字（缺省「选择」，如「插入至文章」）。 */
  readonly button?: string | undefined;
  /** 窗口里上传的文件挂到哪篇内容（WordPress 的「上传至」）；新建还没有 ID 就不给。 */
  readonly attachedTo?: number | undefined;
}

/** 媒体选择器：取消或 Esc 给 null。 */
export type MediaPicker = (options?: PickOptions) => Promise<readonly MediaChoice[] | null>;

declare global {
  interface Window {
    /** 后台的 NP/UI 行为层；编辑器只用媒体选择器。 */
    npui?: { readonly pickMedia?: MediaPicker; readonly classic?: ClassicShortcodeApi } | undefined;
  }
}

/** 宿主的媒体选择器；没有宿主（验证页、测试）给 undefined。 */
export function mediaPicker(): MediaPicker | undefined {
  return typeof window === "undefined" ? undefined : window.npui?.pickMedia;
}
