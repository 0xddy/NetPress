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
    return __("Announce.Alignment");
  },
  get style() {
    return __("Announce.Style");
  },
  get padding() {
    return __("Announce.Padding");
  },
  get marginTop() {
    return __("Announce.TopMargin");
  },
  get marginBottom() {
    return __("Announce.BottomMargin");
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
      __("Editor.StyleAnnouncement"),
      definition.styles?.find((style) => style.name === value)?.label ?? __("Announce.Default"),
    );
  if (SPACING.includes(name))
    return sprintf(
      __("Announce.Label"),
      title,
      value ? spacingLabel(palette, String(value)) : __("ColorControl.None"),
    );
  if (name === "align")
    return sprintf(__("Editor.AlignmentAnnouncement"), enumLabel("align", String(value ?? "none")));
  if (typeof value === "boolean" || schema?.type === "boolean")
    return sprintf(
      __("Announce.Label"),
      title,
      value === true ? __("Announce.On") : __("Announce.Off"),
    );
  if (schema?.type === "enum")
    return sprintf(__("Announce.Label"), title, enumLabel(name, String(value ?? "")));
  return null;
}
