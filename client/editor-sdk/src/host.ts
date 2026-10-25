/**
 * 宿主（后台页面）挂在 window 上给编辑器与插件模块用的东西：NP/UI 的媒体选择器。
 * 声明只写这一份；编辑器与控件都从这里拿。
 */

/** 选择器交回来的一项（npui 的 MediaChoice，只声明用得到的字段）。 */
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

/** 选择器的选项。 */
export interface PickOptions {
  /** MIME 前缀（`image/`、`video/`）。 */
  readonly mime?: string | undefined;
  readonly multiple?: boolean | undefined;
  /** 窗口标题（缺省「选择或上传媒体」，WordPress 的「添加媒体」「特色图片」由调用方给）。 */
  readonly title?: string | undefined;
  /** 主按钮文字（缺省「选择」，如「插入至文章」）。 */
  readonly button?: string | undefined;
}

/** 媒体选择器：取消或 Esc 给 null。 */
export type MediaPicker = (options?: PickOptions) => Promise<readonly MediaChoice[] | null>;

declare global {
  interface Window {
    /** 后台的 NP/UI 行为层；编辑器只用媒体选择器。 */
    npui?: { readonly pickMedia?: MediaPicker } | undefined;
  }
}

/** 宿主的媒体选择器；没有宿主（验证页、测试）给 undefined。 */
export function mediaPicker(): MediaPicker | undefined {
  return typeof window === "undefined" ? undefined : window.npui?.pickMedia;
}
