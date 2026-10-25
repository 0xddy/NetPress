/**
 * 检查器里的显示名：枚举值、supports 的对齐 / 间距选项。服务端的定义只给值不给文案，这里补核心区块认得的那些。
 */
import type { SelectOption } from "./controls/types";

const ALIGN: Readonly<Record<string, string>> = {
  none: "无",
  left: "左",
  center: "中",
  right: "右",
  wide: "宽",
  full: "通栏",
};

const VERTICAL: Readonly<Record<string, string>> = { top: "顶", center: "中", bottom: "底" };

/** 「附件显示设置」的尺寸档（WordPress 的 image_size_names_choose）。 */
const SIZE: Readonly<Record<string, string>> = {
  thumbnail: "缩略图",
  medium: "中等",
  large: "大",
  full: "全尺寸",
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
