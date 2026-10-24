/**
 * 检查器控件库（第 6 周）：按属性类型一种一个受控控件，第 8 周经 SDK 给插件用。
 * 样式在 controls.css（npe-sw / npe-pick / npe-ref / npe-json），别的都用 NP/UI 的现成类。
 */
import "./controls.css";

export { describedBy, errorId, FieldFrame, helpId } from "./FieldFrame";
export type { FieldFrameProps } from "./FieldFrame";
export { TextControl } from "./TextControl";
export { NumberControl } from "./NumberControl";
export { ToggleControl } from "./ToggleControl";
export { SelectControl } from "./SelectControl";
export { ColorControl } from "./ColorControl";
export { MediaControl } from "./MediaControl";
export { RefControl } from "./RefControl";
export { JsonControl } from "./JsonControl";
export { RichTextControl } from "./RichTextControl";
export { EMPTY_PALETTE } from "./types";
export type {
  AttributeControlContext,
  ColorControlProps,
  ControlProps,
  JsonControlProps,
  MediaControlProps,
  MediaValue,
  NumberControlProps,
  RefControlProps,
  RichTextControlProps,
  SelectControlProps,
  SelectOption,
  TextControlProps,
  ThemePalette,
  ThemePreset,
  ToggleControlProps,
} from "./types";
