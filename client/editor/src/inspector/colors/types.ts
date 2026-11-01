import type { ThemePreset } from "../controls/types";

/** 颜色面板一次提交互斥的预设与自定义值；清除时均为 null。 */
export interface ColorRowProps {
  readonly id: string;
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
}
