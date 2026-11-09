import type { DimensionsPanelProps } from "../spacing/types";

/** 布局与尺寸共用单次补丁、绑定保护和独立重置历史约定。 */
export type LayoutPanelProps = Pick<
  DimensionsPanelProps,
  "definition" | "node" | "prefix" | "onChange" | "announce" | "disabled"
> & {
  /** 设备编辑保留基础布局类型。 */
  readonly responsive?: boolean | undefined;
};
