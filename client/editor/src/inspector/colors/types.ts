import type { ThemePreset } from "../controls/types";

/** 颜色面板一次提交互斥的预设与自定义值；清除时均为 null。 */
export interface ColorRowProps {
  /** 嵌入边框弹层的调色板内核，不再生成一级颜色弹层。 */
  readonly inline?: boolean;
  readonly hideClear?: boolean;
  readonly id: string;
  readonly label?: string;
  readonly preset: string | null;
  readonly custom: string | null;
  readonly palette: readonly ThemePreset[];
  readonly disabled: boolean;
  readonly onChange: (preset: string | null, custom: string | null) => void;
}

/** 取色器统一输出小写 Hex；首次打开只显示默认白色，不提交属性。 */
export interface ColorPickerProps {
  readonly value: string | undefined;
  readonly onChange: (value: string) => void;
  readonly onPointerInteraction?: (active: boolean) => void;
}
