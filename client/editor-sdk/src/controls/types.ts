/**
 * 控件的共同契约。每种控件一个组件：受控（value / onChange），自己画 np-field + np-label + np-help，
 * 不知道区块、不碰 ProseMirror；检查器把属性 schema 映射成控件、把 onChange 变成改属性，
 * 插件的编辑模块在 inspector / edit 里也直接用它们。props 形状是公开契约，要稳。
 */
import type { MediaDisplay, MediaVariant } from "../host.js";

/** 主题预设（调色板 / 字号 / 间距），与 GET /blocks/palette 的一项一致。 */
export interface ThemePreset {
  readonly slug: string;
  readonly name: string;
  readonly value: string;
}

/** 主题的双色预设或已解析的全局双色配置。 */
export interface ThemeDuotonePreset {
  readonly slug: string;
  readonly name: string;
  readonly shadow: string;
  readonly highlight: string;
}

/** 当前主题的预设。 */
export interface ThemePalette {
  readonly fluidTypography?: {
    readonly minViewport: number;
    readonly maxViewport: number;
    readonly minFontSize: number;
  };
  readonly duotones?: readonly ThemeDuotonePreset[];
  /** 以区块名或区块名/变体为键；null 显式关闭双色。 */
  readonly blockDuotones?: Readonly<Record<string, ThemeDuotonePreset | null>>;
  readonly supportsCustomDuotone?: boolean;
  readonly gradients?: readonly ThemePreset[];
  /** 主题允许选择的阴影预设。 */
  readonly shadows?: readonly ThemePreset[];
  readonly colors: readonly ThemePreset[];
  readonly fontSizes: readonly ThemePreset[];
  readonly fontFamilies?: readonly ThemePreset[];
  readonly spacing: readonly ThemePreset[];
  /** 主题 settings.spacing.units；缺省与显式空数组保持区别。 */
  readonly spacingUnits?: readonly string[];
  readonly buttonWidths?: readonly ThemePreset[];
  /** 主题的设备断点。对象缺省沿用默认值，对象内缺少设备表示禁用。 */
  readonly viewportBreakpoints?: Readonly<Partial<Record<"mobile" | "tablet", string>>>;
  /** 主题 settings.position.sticky。 */
  readonly supportsStickyPosition?: boolean;
  readonly imageLightboxEnabled?: boolean;
  readonly imageLightboxVariants?: Readonly<Record<string, boolean>>;
  readonly canEditImageLightbox?: boolean;
}

/** 空调色板（没有宿主、取不到时）。 */
export const EMPTY_PALETTE: ThemePalette = {
  colors: [],
  fontSizes: [],
  fontFamilies: [],
  spacing: [],
};

/** 所有控件共有的 props。 */
export interface ControlProps<T> {
  /** 表单元素 id（标签 for 用）；检查器按区块 id + 属性名给。 */
  readonly id: string;
  readonly label: string;
  readonly value: T;
  readonly onChange: (value: T) => void;
  readonly help?: string | undefined;
  readonly disabled?: boolean | undefined;
}

/** 文字：string / url 属性。 */
export interface TextControlProps extends ControlProps<string> {
  readonly type?: "text" | "url" | undefined;
  readonly placeholder?: string | undefined;
  readonly maxLength?: number | undefined;
  /** 须匹配的正则（schema 的 pattern）；不匹配时显示错误、不提交。 */
  readonly pattern?: string | undefined;
  /** 多行（长文本）。 */
  readonly multiline?: boolean | undefined;
}

/** 数字：可空值清空给 null；必填值在提交时按步长及边界规范化。 */
export interface NumberControlProps extends ControlProps<number | null> {
  readonly min?: number | undefined;
  readonly max?: number | undefined;
  readonly step?: number | "any" | undefined;
  readonly required?: boolean | undefined;
  /** 默认允许拖动；范围滑块旁的数字框可单独关闭。 */
  readonly isDragEnabled?: boolean | undefined;
  readonly dragDirection?: "n" | "e" | "s" | "w" | undefined;
  readonly isShiftStepEnabled?: boolean | undefined;
  readonly shiftStep?: number | undefined;
}

/** 开关：boolean。 */
export type ToggleControlProps = ControlProps<boolean>;

/** 选择项。 */
export interface SelectOption {
  readonly value: string;
  readonly label: string;
}

/** 选择：enum 属性。 */
export interface SelectControlProps extends ControlProps<string> {
  readonly options: readonly SelectOption[];
  /** 4 项以内画成分段按钮（np-seg），多了画下拉；给了就按给的来。 */
  readonly segmented?: boolean | undefined;
}

/** 颜色：取主题调色板的槽名；null = 无。 */
export interface ColorControlProps extends ControlProps<string | null> {
  readonly palette: readonly ThemePreset[];
}

/** 选中的媒体（与 npui 的 MediaChoice 一致的子集）。 */
export interface MediaValue {
  readonly id: number;
  readonly url?: string | undefined;
  readonly thumbUrl?: string | undefined;
  readonly name?: string | undefined;
  readonly width?: number | undefined;
  readonly height?: number | undefined;
  /** 真生成了的派生档，按档名索引（「附件显示设置」选的尺寸要用）。 */
  readonly variants?: Readonly<Record<string, MediaVariant>> | undefined;
  /** 媒体窗口「附件显示设置」里选的四项；没有这一块（非图片、旧宿主）就没有。 */
  readonly display?: MediaDisplay | undefined;
}

/** 媒体：media 属性存的是媒体 ID；选完把整个 MediaValue 交出去（检查器顺手填 src / width / height）。 */
export interface MediaControlProps extends ControlProps<number | null> {
  /** 已知的媒体信息（文件名、缩略图），没有就只显示 ID。 */
  readonly media?: MediaValue | undefined;
  /** 只给某类：MIME 前缀（如 image/）。 */
  readonly mime?: string | undefined;
  /** 窗口里上传的文件挂到哪篇内容（WordPress 的「上传至」）。 */
  readonly attachedTo?: number | undefined;
  readonly onPick?: ((media: MediaValue) => void) | undefined;
}

/** 引用：ref 属性，目标 content:{类型} / term:{分类法} / user。 */
export interface RefControlProps extends ControlProps<number | null> {
  /** schema 的 to。 */
  readonly to: string;
  /** API 基址（/api/v1）；没有宿主时控件只能显示 ID。 */
  readonly apiBase?: string | undefined;
  /** 已知的显示名（上次选的）。 */
  readonly title?: string | undefined;
  /** 取列表用的 fetch；不给用全局的（测试里换掉）。 */
  readonly fetcher?: typeof fetch | undefined;
}

/** JSON：array / object 属性，按文本编辑，解析不了就报错不提交。 */
export type JsonControlProps = ControlProps<unknown>;

/** 行内富文本（非内容属性，如图片说明、引用出处）：HTML 字符串，这一期按多行文本编辑。 */
export type RichTextControlProps = ControlProps<string>;
