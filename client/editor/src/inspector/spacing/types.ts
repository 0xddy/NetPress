import type { Node } from "prosemirror-model";
import type { BlockDefinition } from "../../schema/definitions";
import type { ThemePalette } from "../controls/types";

/** 尺寸面板只提交一次属性补丁；核心负责校验、绑定约束与撤销。 */
export interface DimensionsPanelProps {
  readonly definition: BlockDefinition;
  readonly node: Node;
  readonly palette: ThemePalette;
  readonly prefix: string;
  readonly disabled?: boolean;
  readonly onChange: (patch: Readonly<Record<string, unknown>>, separateHistory?: boolean) => void;
  readonly announce: (text: string) => void;
}
