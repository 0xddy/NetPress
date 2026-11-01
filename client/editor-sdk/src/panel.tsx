/**
 * 检查器里的一组（E5 的折叠组）：编辑模块的 inspector 用它把自己的控件装成与自动生成的那组一样的样子。
 */
import type { ComponentChildren } from "preact";
import { Icon } from "./ui/icon.js";

export interface InspectorPanelProps {
  readonly title: string;
  /** 缺省展开。 */
  readonly open?: boolean | undefined;
  readonly children: ComponentChildren;
}

/** 检查器面板。 */
export function InspectorPanel(props: InspectorPanelProps): ComponentChildren {
  return (
    <details class="np-box np-box--flat npe-insp__box" open={props.open !== false}>
      <summary>
        {props.title}
        <span class="np-spacer" />
        <span class="np-box__chev">
          <Icon name="chevron-down" />
        </span>
      </summary>
      <div class="np-box__body">{props.children}</div>
    </details>
  );
}
