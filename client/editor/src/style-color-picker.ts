import { h, render } from "preact";
import { ColorPicker } from "./inspector/colors/ColorPicker";
import type { ColorPickerProps } from "./inspector/colors/types";
import "./tokens/wp-shared.css";
import "./app/components/tooltip.css";

/** 在站点样式弹层挂载与区块编辑器相同的纯色取色器。 */
export function mountStyleColorPicker(element: HTMLElement, props: ColorPickerProps): () => void {
  render(h(ColorPicker, props), element);
  return () => render(null, element);
}
