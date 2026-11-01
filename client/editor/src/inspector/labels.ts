/**
 * 检查器里的显示名：枚举值、supports 的对齐 / 间距选项。服务端的定义只给值不给文案，这里补核心区块认得的那些。
 */
import { __ } from "@netpress/editor-sdk";
import type { SelectOption } from "./controls/types";

const ALIGN: Readonly<Record<string, string>> = {
  get none() {
    return __("无");
  },
  get left() {
    return __("左");
  },
  get center() {
    return __("中");
  },
  get right() {
    return __("右");
  },
  get wide() {
    return __("宽");
  },
  get full() {
    return __("通栏");
  },
};

const VERTICAL: Readonly<Record<string, string>> = {
  get top() {
    return __("顶");
  },
  get center() {
    return __("中");
  },
  get bottom() {
    return __("底");
  },
};

/** 「附件显示设置」的尺寸档（WordPress 的 image_size_names_choose）。 */
const SIZE: Readonly<Record<string, string>> = {
  get thumbnail() {
    return __("缩略图");
  },
  get medium() {
    return __("中等");
  },
  get large() {
    return __("大");
  },
  get full() {
    return __("全尺寸");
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
