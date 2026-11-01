/**
 * 检查器里的显示名：枚举值、supports 的对齐 / 间距选项。服务端的定义只给值不给文案，这里补核心区块认得的那些。
 */
import { __ } from "@netpress/editor-sdk";
import type { SelectOption } from "./controls/types";

const ALIGN: Readonly<Record<string, string>> = {
  get none() {
    return __("ColorControl.None");
  },
  get left() {
    return __("Labels.Left");
  },
  get center() {
    return __("Labels.Middle");
  },
  get right() {
    return __("Labels.Right");
  },
  get wide() {
    return __("Labels.Width");
  },
  get full() {
    return __("Labels.FullWidth");
  },
};

const VERTICAL: Readonly<Record<string, string>> = {
  get top() {
    return __("Labels.Top");
  },
  get center() {
    return __("Labels.Middle");
  },
  get bottom() {
    return __("Labels.Bottom");
  },
};

/** 「附件显示设置」的尺寸档（WordPress 的 image_size_names_choose）。 */
const SIZE: Readonly<Record<string, string>> = {
  get thumbnail() {
    return __("Labels.Thumbnail");
  },
  get medium() {
    return __("Sizes.Medium");
  },
  get large() {
    return __("Labels.Large");
  },
  get full() {
    return __("Labels.FullSize");
  },
};

/** 枚举值 → 显示名（不认识的原样）。 */
export function enumLabel(attribute: string, value: string): string {
  switch (attribute) {
    case "align":
      return ALIGN[value] ?? value;
    case "verticalAlign":
      return VERTICAL[value] ?? value;
    case "size":
      return SIZE[value] ?? value;
    default:
      return value;
  }
}

/** 枚举属性的选项。 */
export function enumOptions(attribute: string, values: readonly string[]): SelectOption[] {
  return values.map((value) => ({ value, label: enumLabel(attribute, value) }));
}

/** 对齐的显示名。 */
export function alignLabel(value: string): string {
  return ALIGN[value] ?? value;
}
