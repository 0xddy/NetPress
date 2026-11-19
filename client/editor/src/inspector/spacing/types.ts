import type { EditorStore } from "../../ui/store";
import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../../schema/definitions";
import type { ThemePalette } from "../controls/types";

/** 尺寸面板只提交一次属性补丁；核心负责校验、绑定约束与撤销。 */
export interface DimensionsPanelProps {
  readonly store?: EditorStore | undefined;
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly disabled?: boolean;
  readonly responsive?: boolean | undefined;
  /** 仅实际直接父分组为网格时传入；最大跨度来自画布计算轨道。 */
  readonly flex?: { readonly vertical: boolean } | undefined;
  readonly grid?: { readonly columns?: number | undefined } | undefined;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
  readonly announce: (text: string) => void;
}
