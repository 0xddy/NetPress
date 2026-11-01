/**
 * 检查器里改完属性说什么（第 10 周的无障碍收尾）。
 * 只播画布上看不出变化的那几类——对齐、样式变体、间距、开关、枚举；
 * 文字、数字、颜色、媒体、锚点这些眼睛看得见，不播（不然每敲一个字都吵）。
 */
import { __, sprintf } from "@netpress/editor-sdk";
import type { BlockDefinition } from "../schema/definitions";
import type { ThemePalette } from "./controls/types";
import { enumLabel } from "./labels";

/** supports 那几组的属性：定义的 attributes 里没有它们，名字是固定的。 */
const SUPPORTS_TITLES: Readonly<Record<string, string>> = {
  get align() {
    return __("对齐");
  },
  get style() {
    return __("样式");
  },
  get padding() {
    return __("内边距");
  },
  get marginTop() {
    return __("上外边距");
  },
  get marginBottom() {
    return __("下外边距");
  },
};

const SPACING = ["padding", "marginTop", "marginBottom"];

/** 间距槽名 → 预设名（取不到就原样）。 */
function spacingLabel(palette: ThemePalette, value: string): string {
  return palette.spacing.find((preset) => preset.slug === value)?.name ?? value;
}

/**
 * 改了一个属性之后的播报文字；不该播的给 null。
 * @param definition 区块定义（属性的标题、样式变体的显示名）。
 * @param palette 当前主题的预设（间距）。
 * @param name 属性名。
 * @param value 新值。
 * @returns 一句话，或 null。
 */
export function attributeSaid(
  definition: BlockDefinition,
  palette: ThemePalette,
  name: string,
  value: unknown,
): string | null {
  const schema = definition.attributes[name];
  const title = SUPPORTS_TITLES[name] ?? schema?.title;
  if (title === undefined) return null;
  if (name === "style")
    return sprintf(
      __("样式：{0}"),
      definition.styles?.find((style) => style.name === value)?.label ?? __("缺省"),
    );
  if (SPACING.includes(name))
    return sprintf(__("{0}：{1}"), title, value ? spacingLabel(palette, String(value)) : __("无"));
  if (name === "align")
    return sprintf(__("对齐：{0}"), enumLabel("align", String(value ?? "none")));
  if (typeof value === "boolean" || schema?.type === "boolean")
    return sprintf(__("{0}：{1}"), title, value === true ? __("开") : __("关"));
  if (schema?.type === "enum")
    return sprintf(__("{0}：{1}"), title, enumLabel(name, String(value ?? "")));
  return null;
}
