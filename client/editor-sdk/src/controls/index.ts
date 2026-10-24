/**
 * 控件库：按属性类型一种一个受控控件。样式由编辑器的样式表给（npe-sw / npe-pick / npe-ref / npe-json 在
 * client/editor 的 inspector/controls/controls.css 里，别的都是 NP/UI 的现成类），所以在编辑页里直接可用。
 */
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
